---
status: active
updated: 2026-12-26
read-when: "Working on desktop layering, Box or container behavior, box styling/roll transitions, desktop item tracking (shell watcher, rules, snapshot), or the hide-all toggle"
---

# Desktop, Boxes and shell item tracking

## Domain model

- **BoxContainer** owns the geometry and visual state of one desktop window (bounds, lock,
  visibility, transparency, DPI-rescaled position). **Box** owns behavior and content: `Name`,
  `BoxType` (`DesktopItems`, `FolderPortal`, …), `IsDefault`, `Items` (`ObservableCollection<BoxItem>`)
  and the folder-portal settings. One `BoxContainerWindow` hosts a container; a container holds Boxes
  as tabs.
- **BoxItem** is one tracked object: `Id`, `Path` (full filesystem/shell path), `Pidl`
  (base64 absolute PIDL for items with no usable path, e.g. UWP apps), `DisplayName`, `ItemType`,
  `Order`, `RelativeLeft`/`RelativeTop` layout hints. `BoxItem.RefersToSame` is the identity rule:
  match by case-insensitive path when both sides have one, otherwise by PIDL. One identity is enough.
- A Box is **one window/control holding many items**; never create a window or native handle per
  `BoxItem`.

## Container styling and roll transitions

- **Resolution** — `BoxAppearance.Resolve(UserSettings, BoxStyleSettings?, containerTransparency?)`
  returns a `BoxPalette` with resolved brushes, border thickness, title position, blur radius,
  backdrop dim and background image. App defaults live on `UserSettings.DefaultBox*`
  (`DefaultBoxTitlePosition = Center`, `DefaultBoxBlurRadius = 8`,
  `DefaultBoxBackdropDim = 0`, `DefaultBoxBackgroundImage = null`). `App.ApplyBoxAppearance()`
  pushes the default palette to shared `Box*` application resources and repaints every open
  `BoxContainerWindow.ApplyAppearance()`, which pushes per-box values into window-scoped
  `Resources["Box*"]` plus the header elements/icons and border.
- **Per-box overrides** — `DesktopItemContainer.Style` is a nullable `BoxStyleSettings`: every
  field (`TitlePosition`, `Theme`, colors, `BorderThickness`, `TitleBarColorsSameAsBox`,
  `Transparency`, `BlurRadius`, `BackdropDim`, `BackgroundImage`) is null = inherit the app
  default. Backward compatibility: effective transparency is
  `Style.Transparency ?? container.Transparency ?? DefaultBoxTransparencyValue`.
- **Title position** — `BoxTitlePosition` Left/Center/Right; Center keeps the original centered
  layout. `BoxContainerWindow.ApplyTitlePosition()` updates `TitleLayer` alignment/margins, the
  title and rename box text alignment, and reserves width for the visible menu/search and
  undo/lock/roll buttons so the title never collides in either unrolled or rotated rolled
  orientation.
- **Background image, synthetic backdrop, blur + window dim** — inside `RootBorder`,
  `BackgroundLayer` sits behind the `DockPanel`, is `IsHitTestVisible="False"`, is clipped to a
  rounded `RectangleGeometry` matching `RootBorder.CornerRadius - BorderThickness`, and stays
  available for the optional image and dim overlay. The image is optional
  (`Stretch=UniformToFill`); `BoxBackgroundImageCache` loads via `BitmapImage`
  (`CacheOption=OnLoad`, `IgnoreImageCache`, frozen) and caches by full path + last-write +
  length; missing/bad files simply clear the image. When no real image resolves AND resolved
  `BlurRadius > 0`, `Helpers.BoxSyntheticBackdrop` generates a deterministic frozen 96x96
  Bgra32 frosted pattern (soft alternating bokeh blobs + multi-octave value noise blended
  between the resolved fill RGB and white / theme-appropriate dark or fore colors), cached by
  color key with a 16-entry cap (about 36 KB per bitmap) so repaints reuse it with no
  screenshots, no per-frame work and no large allocations; it is never used when a real image
  loads or when `BlurRadius == 0`. Blur is the WPF `BlurEffect` (Gaussian, Performance bias) on
  that image/synthetic layer when `BlurRadius > 0`, with a small negative-margin overscan
  (cropped by the clip) so blur edges do not ring; the synthetic image keeps
  `BackgroundImage.Opacity = palette.Back.Opacity` so layered transparency is preserved and the
  slider visibly softens the generated backdrop. `BackdropDimLayer` is a black overlay whose
  `Opacity` is the resolved `BackdropDim` (window background + image; works with or without an
  image; default `0` collapses it entirely so no dim pixels are contributed; image opacity
  follows the box fill alpha independently). Window-scoped `Resources["BoxBackground"]` is ALWAYS
  `Transparent`: `RootBorder.Background` paints the box fill (`palette.Back`, alpha from
  transparency), `BackgroundLayer` paints the image + dim above it, and content surfaces
  (`BoxControl`, `FolderPortalControl`, rows, scroll views, selected tab fills that consume
  `DynamicResource BoxBackground`) stay transparent so the dim darkens the background/image with
  text/icons readable above it. With blur 0, dim 0 and no image the image source is null, the
  effect/margin are cleared and the dim border is collapsed, so the layered
  (`AllowsTransparency`) box window contributes no opaque pixels and per-pixel desktop
  transparency is preserved. Window-level DWM blur-behind
  (`SetWindowCompositionAttribute` / `ACCENT_ENABLE_BLURBEHIND`) was removed after it made the
  layered desktop-band windows render opaque; no native composition call exists in the app.
- **Layered style inheritance** — each container's `Style` (`BoxStyleSettings`) holds ONLY the
  values that box explicitly overrides; every null (and whitespace-only string) inherits.
  `DesktopItemContainer.SharedStyleWith` points at the direct parent `BoxContainer` id (null =
  no parent → app defaults). `MainViewModel.GetEffectiveStyle` walks the parent chain
  defensively (dangling links/cycles stop the walk), merges root ancestor → leaf via
  `BoxStyleSettings.Merge` (child non-null value wins, null falls through to parent, then app
  defaults) and returns a fresh result (`null` when nothing overrides the app defaults);
  `GetInheritedStyle` returns the parent's effective style for inherited/default labels. Editing
  a child NEVER mutates its parent: `SetStyleFor` writes only `container.Model.Style`,
  `ShareStyleWith` only sets `SharedStyleWith = source.Id` while keeping the target's own
  overrides and rejecting self/cycles (source's ancestor chain containing the target),
  `ClearInheritance` (Default) only clears `SharedStyleWith`, and `CopyStyleFrom` assigns a deep
  clone of the source's effective style with `SharedStyleWith = null`. `RepaintStyleGroup` calls
  `App.ApplyBoxAppearance`, which repaints every box from its merged effective chain.
  `MainViewModel.RemoveContainer` calls `DetachStyleDependents` first: every container whose
  ancestor chain contains the removed box has its merged effective style computed BEFORE any
  mutation, then gets that clone as its own `Style` and loses its parent link (deleting a
  non-parent follower changes nothing for others). `MoveBoxToNewContainer` gives the new
  container an independent clone of the source's effective style before source teardown;
  `MergeContainersWithUndo` recreates the source with the same cloned style. The box menu's
  Title position submenu writes only this container's own style via `SetStyleFor`.
- **Per-box dialog** — the box context menu's **Box settings…** (`BoxSettingsWindow`, an
  `AppFluentWindow`, titled `Box settings — {box title}`) leads with an **Inherited from style**
  section followed by all override sections with per-field reset and Reset all; content has a
  right gutter so group borders never sit under the scrollbar. Its source combo is a display
  wrapper list with localized **Default** first (null parent) then every other `BoxContainer`
  excluding self and descendants (cycle avoidance); initial selection is the current parent id
  when valid else Default, preserved across reloads and language changes. The dialog snapshots
  every `BoxContainer`'s own `Style` (deep clone) and `SharedStyleWith` on open and keeps
  `_ownStyle` as this box's own overrides. Controls display EFFECTIVE (merged) values; each field
  edit (combos, text boxes, sliders) updates only that field of `_ownStyle`, live-previewed
  through one queued dispatcher callback (`SetStyleFor(_vm, _ownStyle.Clone())` +
  `App.ApplyBoxAppearance()`, never `_save()`). Per-field Reset nulls only that field and reloads
  controls from the effective style; **Reset style** and footer Reset all clear `_ownStyle` while
  keeping the parent link. Choosing **Default** clears the parent link (own overrides stay);
  Share sets the parent to the chosen source (own overrides stay, stays in sync); Copy clones
  the source's effective style independently; all three apply immediately as live previews,
  guarded by `_loading`/`_syncingStyleLink` so initial population/re-entrant selection events do
  not auto-apply, and reload fields/status/repaint without saving. Slider readouts append
  `(Inherited)` when the value comes from the parent or `(Default)` when no own/parent value is
  set. Save persists `_ownStyle` only then `_save()`; Cancel, Esc or closing the window restores
  every container's own style + parent link snapshot and repaints, ignoring pending preview
  callbacks. The menu also has a quick Title position submenu.
- **Roll animation** — user-initiated roll toggles (`RollButton_Click`, title double-click which
  calls it, `SetRollDirection`) animate between the current and target `GetDisplayedRect()`,
  driven by a short-lived `CompositionTarget.Rendering` subscription per animation (never a
  Storyboard on Window properties). `RollDirection.Top` (both roll-in and unroll) is height-only
  with the top edge anchored, so it uses **180 ms quadratic ease-out** (`1 − (1−t)²`) for an
  immediate first-frame response while keeping the downward unroll/collapse visibly animated
  (~90% of the height change by ~123 ms); Bottom/Left/Right keep **160 ms cubic ease-out**
  unchanged. During every transition `BodyContent` is pinned to a fixed max
  width/height (`max(from,to)` width, `max(from,to)` height minus the header and the measured
  TabStrip height when the box has tabs, Left/Top aligned) while the window bounds animate, so
  ScrollViewer/scrollbar and item/wrapping layout happen ONCE at animation start instead of
  reflowing per frame; the TabStrip is kept visible for both roll-in and unroll when `ShowTabs`
  is true so it clips/reveals with the window instead of popping in after completion, and the
  window's own bounds clip the body naturally. `ApplyRollFinal` clears the body override and
  applies the final TabStrip visibility (collapsed rolled / UpdateChrome unrolled) before normal
  layout so the final unrolled size and scrollbars are exact. Gating requires loaded, visible,
  `WindowState.Normal`, a valid HWND, `SystemParameters.ClientAreaAnimation && UIEffects`, and no
  drag in progress; otherwise the window snaps. During the transition `ResizeMode=NoResize`,
  `MinWidth/MinHeight=0`, `MaxWidth/MaxHeight=Infinity` prevent coercion, the body stays visible
  and is clipped by the shrinking window, the tab strip stays visible when the box has tabs so it
  clips/reveals with the window (never squeezing with the header), and the header rotates for
  Left/Right rolls. At the end
  the window snaps to `GetDisplayedRect()`, applies the final Min/Max/ResizeMode, body
  visibility/chrome, orientation, roll icon and folder watcher; an in-flight animation is
  finished instantly before a new transition, and cancelled/snapped on Hide/Suspend/Closed.
  Non-user paths (`OnLoaded`, `ApplyGeometry`, lock changes, drag-end) snap directly. `_save()` is
  called once per user action.

## Persistence

- The whole desktop layout is `boxes.snapshot.json` in `%LocalAppData%\Maktaby`, read/written by
  `JsonSnapshotPersistenceService`.
- `BoxJsonConverter` persists each Box's items except for `FolderPortal` boxes (their contents come
  from the folder).
- `DesktopPathJsonConverter` stores current/public-desktop paths as portable tokens
  (`desktop://`, `common-desktop://`, `profile://`, `public://`) so the snapshot survives a
  different user profile or Windows install.
- `DesktopManager.InitializeAsync` loads the snapshot. First run (no snapshot): it enumerates the
  desktop and builds the default "Desktop" Box. Then `ReconcileItemsAsync` runs after the splash and
  `FileRuleCoordinator.Start()` attaches the shell watcher.

## Desktop layering

The desktop is a band of windows owned by Explorer. Maktaby layers itself into it:

- `DesktopSurface` (`Views/DesktopSurface.xaml`) is a **top-level layered WPF window** glued to the
  desktop root **above the icons**. It must stay top-level: a `WS_EX_LAYERED` child would paint
  behind the non-layered Explorer list-view, so never reparent it with `SetParent`.
- Its background is `#01000000` — **non-zero alpha** so the window stays hit-testable while
  visually invisible (`WindowFromPoint` skips fully transparent windows).
- Z-order is pinned from `WM_WINDOWPOSCHANGING` against the root from
  `Win32Apis.GetDesktopRootHandle()` (which must never return `0`).
- `WS_EX_NOACTIVATE` plus `WM_MOUSEACTIVATE` handling must not suppress the activation OLE
  drag/drop needs.
- The layer lifecycle (probe, attach, WinEvent layer watch, re-glue on loss) is owned by
  `Win32APIs/Services/DesktopWidgetLayerHost.cs`, hosted in `DesktopManager`; it is the counterpart
  of the engine's `DesktopWallpaperLayerHost`, which sits **below** the icons.
- Hook hygiene is detach-before-attach (`DetachLayerGlue`, cached `_surfaceHwnd`): `Loaded` refires
  on every Hide→Show cycle and must never stack hooks.

## Desktop input detection (feature flags)

Two implementations detect "double-click on empty desktop" (the trigger for **Temp Hide All
boxes**). `GlobalFeaturesSwitches.UseGlobalMouseHookInsteadOfCustomSurface` (`bool?`) selects the
active one. **It is currently `false`** — the custom surface path is active and stable; the global
mouse hook path is dormant (kept for experiments).

- **Global low-level hook (`true`)** — `DesktopManager` calls `_mouseMonitor.Start()` which spins up
  `MouseMonitor` (`Win32APIs/Services/MouseMonitor.cs`), a `WH_MOUSE_LL` hook on a **dedicated STA
  background thread with its own `Dispatcher` message pump** (so a busy UI thread never delays
  input to other apps). It raises `MouseButtonDown` (the `HWND` under the cursor) and, after its own
  double-click logic, `DesktopDoubleClick`. Confirmation uses `Win32Apis.IsDesktopChild` (descendant
  of `Progman`/`WorkerW`) + `Win32Apis.IsBoxWindow` (our registered boxes, via
  `RegisterBoxWindow`/`UnregisterBoxWindow`) + `Win32Apis.IsDesktopEmptyPoint` (an `LVM_HITTEST`
  that confirms the point is not on an icon). `App.xaml.cs` wires `DesktopDoubleClick` to
  `DesktopManager.ToggleHideAllBoxes()`. This path only observes input; it never captures or
  swallows it, so it does not interfere with other apps or games.
- **Custom surface (`false`)** — the surface forwards mouse input to the Explorer list-view and
  detects the double-click itself (`WM_NCHITTEST` + two `WM_LBUTTONDOWN`s). WPF windows are created
  without `CS_DBLCLKS`, so `WM_LBUTTONDBLCLK` is never delivered; the surface adds the style itself
  in `OnLoaded` and still confirms the double-click manually from two `WM_LBUTTONDOWN`s.

`ToggleHideAllBoxes` toggles `HideAllBoxes`/`ShowAllBoxes`. Hides wrap each window in
`Win32Apis.AllowHide` so `MinimizePreventionHook` does not re-show it, and the surface/tray stay
visible so the toggle is reversible. It is **session-only** (not persisted).

`GlobalFeaturesSwitches.ShowDebugTree` (currently `false`) enables `DesktopTreeDebugOverlay` — a
diagnostic that draws, at the cursor, the hit-test result, z-order and the surface's style/ex-style.
Use it (and `Win32Apis.DesktopSurfaceHandle`) when debugging desktop/surface layering.

## Desktop item tracking

The desktop's contents are the source of truth; Box membership is the app's record of where each
item was placed.

- **Watcher** — `ShellDesktopWatcher` (`Shell/Services`) registers `SHChangeNotifyRegister` on the
  desktop PIDL (`CREATE`, `DELETE`, `RENAMEITEM`, `RENAMEFOLDER`) and watches `$Recycle.Bin` with a
  `FileSystemWatcher` (the bin's icon has to follow its contents). It raises `ItemCreated`,
  `ItemDeleted` and `ItemUpdated` with resolved `BoxItem`s (path, PIDL, display name, type).
  `Pause`/`Resume` suppress events while the app mutates items itself.
- **Rules** — `FileRuleCoordinator` (`Core/Services`) handles the events on the UI dispatcher.
  A created item is matched by `RuleService.MatchTargetBoxId(Path.GetFileName(path))`: the first
  matching non-default rule wins, the default rule (`*.*`) routes to the default Box. Only
  `BoxType.DesktopItems` boxes receive items.
- **Default Box** — the Box with `IsDefault` (first Box of the first container as fallback). It
  cannot be deleted and is fed by the default rule.
- **Deletes** — an item is removed from every `DesktopItems` box it is tracked in. The removed slot
  is remembered briefly, so when an app update replaces a shortcut (delete + re-create at the same
  path, or under the same display name) the item is put back in the same box at the same index
  instead of being routed to the default box. A delete whose path already exists again is treated
  as a replacement and keeps the entry.
- **Startup reconcile** — `DesktopManager.ReconcileItemsAsync` enumerates the live desktop, drops
  persisted items that no longer exist (PIDL-only entries are preserved: they cannot be verified
  against the desktop), and adds untracked desktop items by rule with the default box as fallback.
- **Virtual shell items** — Windows virtual desktop namespace entries (Control Panel, Recycle Bin,
  etc.) have non-filesystem parsing paths such as `::{GUID}` (sometimes two CLSIDs for the same
  display name, e.g. canonical Control Panel `26EE...` folder vs `5399...` file).
  `ShellItemFilter.IsVirtualShellPath/IsVirtualShellItem` classify by Path only (null/empty/not
  fully-qualified filesystem path; a Pidl alone does not mark a real shortcut virtual).
  `DesktopService.GetDesktopItemsAsync` buffers the enumeration and dedupes virtual items by
  trimmed case-insensitive display name, preferring the `Folder` variant, while real filesystem
  items with duplicate names keep both. `FileRuleCoordinator.AlreadyTracked` also treats a
  virtual item as tracked when any box holds a virtual item with the same display name (watcher
  duplicates cannot re-add the twin). In reconcile, the removal pass cleans an old persisted
  duplicate (only the canonical path remains in the deduped current list) and the add pass skips
  untracked virtual items so user-removed virtual items stay removed across restarts; the
  first-run default box still seeds them from the deduped desktop enumeration. Virtual items
  cannot be deleted by the shell, so Delete (`DeleteItemAsync`/`DeleteItemsAsync`) and the
  Recycle-Bin drag hotspot in `BoxControl` exclude virtual items from
  `IFileOperationService.DeleteAsync` and remove them from the boxes only (virtual-only delete
  never pauses the watcher or touches the shell; filesystem items keep normal behavior).
- **Item context menu** — `BoxControl` desktop items and `FolderPortalControl` items (Icons and Details/List views) use the
  shared custom Win11-style `Win11ContextMenu` built by `ItemContextMenuBuilder` (top Cut/Copy/Rename/Share/Delete icon actions, Open/Open with/Copy as
  path/Properties, footer Show more options; Shift+right-click opens the classic menu directly).
  The Box container menu and FolderPortal header/empty-space menus use the same Win11 host
  (see [`windows-and-ui.md`](windows-and-ui.md)).
  Right-click preserves an already-selected multi-selection and selects only an unselected item;
  focus loss to the popup does not clear it, and closing the menu restores focus. The Menu key /
  Shift+F10 opens the same menu for the focused/selected item (current selection, bottom-left of
  the focused tile or cursor fallback) with keyboard navigation. Opening a menu for another item
  replaces the previous menu cleanly (old pending action cancelled, resources released, stale
  asynchronous Closed callbacks ignored). Virtual shell items (Box) instead enumerate their real
  `IContextMenu` into the same WPF chrome so special verbs (This PC Manage, Network Disconnect
  mapped network drives, Recycle Bin Empty Recycle Bin) surface in the modern style; native
  COM/menu handles stay alive until close and are then released.

## Known issues

- **`BoxContainerWindow` custom tab-drag** (moving a box tab between containers) has two unfixed
  bugs:
  1. A dropped tab is not visible after drop when the target container is on a different monitor /
     a different `BoxContainerWindow` than the source.
  2. The drag crosshair / drag-image is offset on **multi-DPI** setups because `GetScreenDragPoint()`
     (around `BoxContainerWindow.xaml.cs:824`) uses `PointToScreen` instead of `GetCursorPos`
     combined with per-monitor DPI. `Shcore.GetDpiForMonitorTyped` + `User32.MonitorFromPoint`
     already live in `Maktaby.Native` but are not yet wrapped in `Win32Apis`.

## Related

- Native API procedure: [`../guides/add-native-api.md`](../guides/add-native-api.md)
- Overview and layers: [`overview.md`](overview.md)
- Windows, chrome and theming: [`windows-and-ui.md`](windows-and-ui.md)
- Work tracker: [`../plans/work-tracker.md`](../plans/work-tracker.md)
