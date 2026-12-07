---
status: active
updated: 2026-12-07
read-when: "Working on desktop layering, Box or container behavior, desktop item tracking (shell watcher, rules, snapshot), or the hide-all toggle"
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
