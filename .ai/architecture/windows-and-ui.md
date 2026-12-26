---
status: active
updated: 2026-12-26
read-when: "Adding or changing a window, dialog, theme resource, web widget host, or the global exception UI"
---

# Windows, theming and web widget hosting

## Window rules

- Every `ui:FluentWindow` in `Views/AppWindows/` must derive from `AppFluentWindow`
  (`Views/AppWindows/AppFluentWindow.cs`), never directly from `FluentWindow`. The base sets
  `ExtendsContentIntoTitleBar="True"`, `WindowBackdropType` from the user's
  `UserSettings.GetWindowBackdropType()` (default **Acrylic**), `WindowCornerPreference="Round"`
  plus the app icon, and provides a prebuilt `TitleBar` (host it in row 0 via a `ContentControl`,
  tweak only `ShowMaximize`/`ShowMinimize`).
- Why: without those properties an open window keeps the background/controls of the theme it was
  created with. Switching the app theme leaves it stale (light cards/inputs in dark mode) until it is
  closed and reopened.
- `LoadingDialog` (global modal loading splash, `WPFServices/LoadingDialogService` +
  `Views/AppWindows/LoadingDialog.xaml`) is exempt: plain `Window`, intentionally fixed skin,
  primary screen only.
- Section cards that collapse belong in `Controls/CollapsibleGroupBox` (`HeaderContent` +
  `Content` body, `IsExpanded`, `BodyPadding`) — never hand-roll another chevron/header toggle.
- The box context menu's per-box dialog (`Views/AppWindows/BoxSettingsWindow.xaml`) follows the
  same contract: derives from `AppFluentWindow` (shared `TitleBar`, localizable title),
  `Loc.ApplyTo(this)` for content-only flow direction, no RTL on the window/chrome. Its settings
  scroll content reserves a right gutter (`SettingsHost` margin) so WPF-UI's scrollbar can never
  overlap the group-box borders.
- `SettingsView` pins `SectionPreview` in an `Auto` row above the `*` `ContentScroll` in the
  right column, so the preview stays visible while sections scroll. `ContentScroll` starts at
  `SectionAppearance`; scroll-spy excludes `SectionPreview`, and the Preview category only
  flashes the pinned card instead of scrolling.
- Reference WPF-UI resource dictionaries via `ui:ThemesDictionary` / `ui:ControlsDictionary`
  (`App.xaml` already does); legacy pack URIs (`/Wpf.Ui;component/...`) are obsolete.

## DPI and geometry

`Maktaby/app.manifest` declares PerMonitorV2 DPI awareness — do not remove it, or popups and
geometry misbehave after display scale changes. Do not add a `compatibility` section to it either:
SxS activation fails on this machine when one is present (verified by bisecting). Container rescaling
keys off `DesktopResolution` (DIP work area) only — rescaling by the DIP ratio preserves both
physical size and relative layout across DPI changes, so there is no physical-pixel special-casing.
Widgets, containers and the desktop surface live on the **primary display only** — there is no
multi-monitor positioning support (for now), and rescaling keys off the primary work area alone.

## Desktop item context menu

- `BoxControl` (desktop items) and `FolderPortalControl` (both Icons tiles and Details/List rows)
  right-click opens the custom Win11-style WPF menu (`Controls/Win11ContextMenu.xaml/.cs`):
  rounded 8px flyout with subtle border/shadow, 34px rows, icon column, hover/pressed highlights,
  disabled state, separators, submenu chevrons/checkmarks, scrolling within the work area, and
  keyboard navigation (Up/Down/Home/End, Left/Right submenu, Enter/Escape) in a plain borderless
  top-level `Window` host (`WindowStyle=None`, `WindowChrome GlassFrameThickness=-1`, no
  FluentWindow chrome/caption; `WindowStyle=SingleBorderWindow`/FluentWindow added ~35 DIP of
  non-client/titlebar space around the card). Right-clicking an unselected item selects only
  it; an already-selected item keeps the current multi-selection for the menu verbs. The clicked
  item takes focus without clearing that selection, and while the menu window is open the control
  suppresses selection clearing on focus loss/deactivation (then restores focus to the item on
  close) so the right-clicked selection stays intact. The keyboard Menu key (`VK_APPS`) and
  Shift+F10 open the same custom menu for the focused/selected item
  (`ShowKeyboardContextMenu`, wired from `BoxContainerWindow.Window_PreviewKeyDown` — routed to
  whichever body has focus, Box or FolderPortal — plus `BoxControl_PreviewKeyDown` /
  `FolderPortalControl_PreviewKeyDown`; text boxes and inline rename keep their native key
  behavior). It operates on the current selection, is placed at the focused item's bottom-left
  (or the cursor when no item is focused), and focuses its first enabled entry so
  arrows/Enter/Escape work. `Win11ContextMenu` swallows the `Key.Apps` release so the Menu key's
  KeyUp cannot toggle/close the just-opened menu. Shift+right-click bypasses the custom menu and
  opens the native classic shell menu directly; FolderPortal empty-space right-click keeps its
  paste menu.
- Opening any menu while another Win11 menu is already shown replaces it centrally: every
  `Win11ContextMenu.ShowAt*` call first dismisses the single application-wide active root menu
  (`s_activeRootMenu`). The replaced root cancels any pending action and closes synchronously
  (running the previous owner's cleanup callback, clearing its active-menu field/focus state)
  before the new root window is shown and activated; stale `Deactivated` dispatcher checks are
  ignored because the old menu is already `_closing/_isOpen=false`. Owner-level
  `DismissForReplacement()` still detaches a menu before a same-owner replacement without running
  its close callback, and close callbacks check identity so an older menu can never clear
  `_activeItemMenu`/selection guards or restore focus over the newer menu. Owner close callbacks
  run state cleanup but skip owner activation/target refocus when the menu is replaced or closed
  because another top-level Maktaby window became foreground (`SuppressOwnerFocusRestore`), so the
  old close cleanup can neither dismiss the newly opened menu nor swallow the click that opened it.
  This keeps a Box header menu (or any other menu) open when invoked while an item/header/tray/widget
  menu was open.
- Regular filesystem items (shared builder `Controls/ContainersControls/ItemContextMenuBuilder.cs`
  used by both `BoxControl` and `FolderPortalControl`): top icon action row (Cut, Copy, Rename
  [single], Share [single
  filesystem file when the desktop Share UI is supported — hidden for folders, virtual shell items
  and `.lnk` shortcuts resolving to folders], Delete), then Open (bold), Open with…
  (single file, via documented `SHOpenWithDialog` + `OPENASINFO` flags
  `OAIF_ALLOW_REGISTRATION | OAIF_REGISTER_EXT | OAIF_EXEC` wrapped by `Win32Apis.OpenWithDialog`),
  Run as administrator (single `.exe`/`.msc`/`.bat`/`.cmd`/`.com`, or `.lnk` whose target resolved
  through `Win32Apis.ResolveShortcutTarget` is one of those; invokes the existing
  `ShellContextMenu.RunAsAdmin` ShellExecute runas path; shield glyph `E7EF`; store/virtual apps
  stay in their native menu), Copy as path, Set as desktop background (single image extensions
  `.jpg .jpeg .png .bmp .gif .webp .tif .tiff .jfif .heic .heif`, direct
  `Win32Apis.SetDesktopWallpaper` using `SystemParametersInfoW(SPI_SETDESKWALLPAPER, 0, path,
  SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)` after probing showed the imaging shell verb
  `setdesktopwallpaper` crashing when invoked through IContextMenu), Properties and the footer
  Show more options. In a FolderPortal, Open on a single folder navigates
  into it (existing Enter behavior), files launch through the existing shell open path, Delete
  uses the existing batched `DeleteFolderItemsAsync` path, Copy/Cut use the existing clipboard
  path and Rename uses the existing inline rename editor on the clicked tile or row. The Share
  button uses the documented desktop WinRT Share UI flow:
  `ModernShareService` activates `DataTransferManager` through `Combase` + native
  `IDataTransferManagerInterop.GetForWindow` / `ShowShareUIForWindow`, attaches `DataRequested`
  and fills a `DataPackage` with the `StorageFile`/`StorageFolder` (the classic menu's
  `&Share` entry is the `Windows.ModernShare` IExplorerCommand verb; invoking that through
  IContextMenu or ShellExecuteEx does not work). Because `GetForWindow` returns the window's
  cached manager and `DataRequested` is multicast, each Share call unsubscribes the previous
  handler before subscribing a handler for the current path/title (and drops it if
  `ShowShareUIForWindow` fails) so repeated shares always carry the newly chosen item.
  `DataTransferManager.IsSupported()` gates the button. The footer clicks close the custom menu
  and invoke `ShellContextMenu.ShowForPath/ShowForPidl` at the cursor;
  `WindowDragController` disarm/context-suppression and `NoteMenuClosed` semantics stay.
- Virtual/special items (`ShellItemFilter.IsVirtualShellItem`: This PC, Network, Recycle Bin,
  Control Panel, PIDL apps) hide the top action row and enumerate the real shell `IContextMenu`:
  `ShellContextMenu.CreateContextMenu` queries the native HMENU into a tree
  (`NativeMenuEntry`: text via `GetMenuStringW`, canonical verb via `GetCommandString`, enabled /
  checked / default / submenus), keeps `IContextMenu` + HMENU + `IShellItem` alive while the WPF
  menu is open and disposes/destroys them on close. Chosen leaves invoke `IContextMenu.InvokeCommand`
  (with the existing `runas` → `ShellExecuteEx` elevation path). Owner-drawn native entries get
  glyphs mapped by canonical verb/label heuristics with a generic fallback. Missing required verbs
  get localized fallbacks without duplicating native entries: This PC → Manage (`compmgmt.msc`),
  Network → Disconnect mapped network drives (confirm, then `net use * /delete /y`), Recycle Bin →
  Empty Recycle Bin (`SHEmptyRecycleBinW` via `Win32Apis.EmptyRecycleBin`). The footer Show more
  options remains available for the classic menu.
- Menu backdrop follows the same setting as app windows. `Win11ContextMenu` is no longer a WPF
  `ContextMenu` popup or a `FluentWindow`: it is a plain borderless top-level `Window`
  (`WindowStyle=None`, `WindowChrome GlassFrameThickness=-1`,
  `AllowsTransparency=False`, `ShowInTaskbar=False`, `ShowActivated=False`, `Topmost`,
  `WS_EX_TOOLWINDOW`, DWM corner preference Round, `SizeToContent=WidthAndHeight`,
  `MinHeight=0`). It resolves `UserSettings.GetWindowBackdropType()` and calls WPF-UI's
  `WindowBackdrop` (`RemoveBackdrop`/`RemoveBackground`/`ApplyBackdrop`/`RemoveTitlebarBackground`)
  on the menu HWND — the same mechanism as `AppFluentWindow`/`SettingsView` — so the real DWM
  system backdrop applies (Acrylic = `DWMWA_SYSTEMBACKDROP_TYPE` 3 / `DWMSBT_TRANSIENTWINDOW`,
  Mica = 2, Tabbed = 4, Auto = 0) and the transparent content root shows it through. `None`, high
  contrast, or a failed/unsupported backdrop falls back to solid `FlyoutBackground`. Layout is
  exact-fit: window bounds hug the card on all sides (`SizeToContent=WidthAndHeight`, no
  FluentWindow template/caption/border gap; diagnostic layout log reports window == surface).
  The first node with `Actions` (top icon row) and the last node with `IsFooter` (Show more
  options) are hosted in fixed rows outside `MenuScroll`; the middle items scroll in `MenuScroll`
  with a subtle 6px scrollbar, mouse wheel, and keyboard focus auto-`BringIntoView`. Height is
  constrained to the target monitor's work area (DPI-aware via `MonitorFromWindow`/
  `GetMonitorInfo`/`TransformFromDevice`, fallback `SystemParameters.WorkArea`) leaving a small
  margin; width fits its content naturally between a 176 DIP minimum and a 380 DIP maximum
  (also clamped to the target work area width): short rows/submenus shrink toward the minimum,
  the fixed action row and footer use their natural button/text width, long labels ellipsize at
  the maximum. Menu open animation is a
  140ms ease-out fade + 5 DIP translate + 0.98 scale on the card, skipped when
  `SystemParameters.ClientAreaAnimation` is false and cleared on close; no timers/polling are
  used (the submenu hover delay uses one one-shot `DispatcherTimer`, stopped on leave/close).
  Submenus are matching child windows of `Win11ContextMenu` (same backdrop/rounding/positioning
  and scroll limiting): open after ~180ms hover, header click or Right arrow; placed right of
  the parent row or flipped left and clamped within the work area; Left returns to the parent
  row; Escape/outside click closes the whole menu family; checkmarks/icons/disabled states carry
  over. Hover-opened submenus schedule a one-shot 350ms close check when the pointer leaves the
  parent row/submenu window; it cancels if the pointer enters the submenu and closes the submenu
  when the pointer is over neither (moving to another row or far away also closes/switches it).
  Keyboard-opened submenus stay open on mouse movement until the pointer actually enters another
  row. Row highlighting is a single host-owned `Win11MenuItem.IsMenuHighlighted` state shared by
  mouse hover and keyboard focus (no WPF `MenuItem.IsHighlighted`/hover/focus triggers), so only
  one row is highlighted across parent/submenu windows; keyboard navigation skips disabled rows,
  wraps, and brings the focused row into view. `Deactivated` closes the family only when no
  root/child window is active; focus restore/activation runs only when the foreground window
  belongs to this process. All menu windows are per-open and closed/disposed with their COM
  resources. Native declarations stay in `Maktaby.Native`/`Win32Apis`.
- **All remaining app menus use the custom Win11 menu.** Every app-authored `ContextMenu` has
  been migrated to `Win11ContextMenu`; dynamic menus build `Win11MenuNode` lists at open time:
  - **Tray icon** (`Controls/TrayIconUI`): right-click opens the Win11 menu at the cursor
    (`ShowAtScreenPoint`); Wpf.Ui's native `NotifyIcon.Menu`/`MenuOnRightClick` path is disabled
    and `RightClick` is handled directly so no second classic popup appears. All entries keep
    their original order/icons (WPF-UI `SymbolRegular` icons on `Win11MenuNode.Symbol`), tooltips,
    checkmarks, separators, disabled-while-app-disabled allow-list, debug/portable/test visibility
    and handlers. The Live Wallpaper submenu items keep the menu open (`Win11MenuNode.KeepOpen`)
    and refresh their checked/header/icon/enabled state through `RefreshNodeStates`; Loading-dialog
    suppression still blocks the menu and closes an open one (`TrayIconUI.CloseMenu`). Tray
    left-click behavior is unchanged.
  - **Box container menu** (`BoxContainerWindow` hamburger/title right-click +
    `BoxContainerMenuBuilder`): Lock, Hide, Rename, Box settings (shared helper), Title position,
    Add/Remove Tab/Folder Portal, Box Type, Folder View, Roll Direction, Icon Size (including the
    custom pixel slider as a `Win11MenuNode.CustomContent` row that live-updates the preset
    checks via `RefreshNodeStates`), Delete. Checkmarks/dynamic visibility are computed from live
    state when the menu opens; chrome stays pinned via `_boxMenuOpen`.
  - **Box/FolderPortal empty space** (`BoxControl`, `FolderPortalControl`) and the FolderPortal
    header overflow menu (`HeaderMenuButton`): Paste (shared clipboard-enabled node),
    Open in Explorer, Change folder, Sort by submenu, Ascending; localized via new
    `FolderPortal.*` en/ar keys.
  - **Widgets** (`NativeWidgetWindow`, `WebWidgetWindow`, shared `WidgetContextMenuBuilder`):
    Change Widget, Widget Settings (native, only when settings exist) / Edit (web, hidden for app
    widgets), Duplicate, Lock, Hide, Delete; opens on widget/chrome right-click, overlay menu
    button, or the Menu key / Shift+F10.
  - **Widget editor** (`WidgetDataWindow` AvalonEdit editors): Cut/Copy/Paste/Select All with
    shortcuts and selection-based enablement.
  - **Performance Monitor** Windows grid: Hide/Show, Suspend/Resume.
  - **Desktop surface marquee menu** (`DesktopSurface`): Create New Box / Folder Portal /
    Widget at the release point (work-area clamped via `ShowAtScreenPoint`), marquee hidden on
    close.
  - Keyboard/placement: mouse invocations open at the cursor; keyboard invocations (Menu key,
    Shift+F10, keyboard-activated header buttons) open at the control's bottom-left and focus
    the first enabled item. New rows support `Symbol`, `ToolTip`, `Danger`/`Success` colour,
    `KeepOpen`, `RefreshNodeStates` and `CustomContent`; menus close their tracking state and
    restore focus/activation with identity-checked callbacks, replacing any prior menu of the
    same owner cleanly.
- **Intentionally left in place**: stock WPF text-editing context menus on default
  `TextBox`/`PasswordBox` inputs (search/filter/rename fields, Settings inputs) because they are
  platform-provided edits; WebView2 page content menus (`AreDefaultContextMenusEnabled = false`);
  OS-shell classic menus (Shift+right-click on items, Show more options footer, native shell
  fallbacks, empty desktop right-click forwarded to Explorer) because those are Explorer-owned
  menus. `AppStyles.xaml` keeps its implicit `ContextMenu`/`MenuItem` templates for those
  untouched standard text menus, but no app-authored `ContextMenu` remains on the old look.
- `Controls/Win11ContextMenu` executes its close cleanup (drag/selection focus restore) before the
  pending action while native resources are still alive, then invokes the action and disposes them
  (or disposes before a queued Show more options action). `ShowAt` chooses pointer placement for
  mouse invocation or element placement for keyboard invocation and focuses the first enabled item
  when opened from the keyboard. All custom labels/tooltips live in en/ar xlf (`Box.ItemMenu.*`,
  `FolderPortal.*`) and are reused by FolderPortal items; FolderPortal empty-area paste uses the
  custom menu too.

## Web widgets

- For WebView2 initialization, pass the provided user-data folder directly: the engine creates the
  `EBWebView` shared environment folder inside it.
- `WebWidgetControl`/`WebWidgetPreviewControl` use the **HwndHost `wv2:WebView2`** (the
  `WebView2CompositionControl` alternative sits commented out in both XAMLs) — *not* the composition
  control. It was tried and rejected: it does not activate its host window on click, and has
  mouse/window-event and performance problems.

### Airspace and the chrome overlay

Two consequences of HwndHost are load-bearing:

- **WPF cannot draw anything over the page**, so the chrome lives in a separate top-level
  `WidgetChromeOverlay` window and can never become WPF content inside the widget window.
- The widget window hosts a **GDI child HWND**. `WebWidgetWindow` is `AllowsTransparency="True"`
  (`WS_EX_LAYERED`) *and* hosts that child — the combination that made the overlay intermittently
  render behind the widget, because DWM let the child win in some frame orders.

The fix is **ordering, not pinning**: last inserted wins, so `UpdateChrome` shows the overlay through
`Dispatcher.BeginInvoke(ShowChromeOverlay, DispatcherPriority.Background)` instead of inline, letting
the widget's activation raise and the desktop-band re-pin settle first; `ShowChromeOverlay` re-checks
freeze/drag/`CanShowHeader()` before showing. Do **not** "fix" this by re-pinning from
`WM_WINDOWPOSCHANGING` — that message fires *before* the reposition applies, and a diagnostic run
proved `GW_OWNER` ownership and the resulting order were already correct: another Maktaby widget
window legitimately sits between overlay and owner, which Windows allows (owned means *above*, not
*immediately above*), so the repair was a no-op that looped.

Hover/click come from the DOM bridge (`pointerenter`/`pointerleave`/`mouseenter`/`mouseleave`/
`mousemove`/`click`/`mousedown` → `chrome.webview.postMessage` → `WebMessageReceived` →
`WidgetMouseEnter/Leave/Clicked`, forwarded to `WebWidgetWindow`), never from WPF events over the
control. There is **no `HwndHook` on `WebWidgetWindow`**; `OnWidgetMouseLeave` re-checks cursor
containment against `GetWindowRect` before clearing `_isHover`. Note `ShowChromeOnHover = false` in
both widget windows, so `CanShowHeader()` collapses to `_isActive || IsActive || IsFocused` — hover
never affects chrome visibility and `_isHover` is effectively dead state, so don't add
hover-dependent behaviour without flipping it. `WindowDragController`'s hit-test already respects
`ResizeMode` for non-resizable widgets.

## Known issues

### `WindowExceptionHandler` unhandled-exception flow (lives in Maktaby.Shared)

`Maktaby.Shared.Helpers.ExceptionHandler.Register(app, options)` wires
`DispatcherUnhandledException` / `AppDomain` / `TaskScheduler` (returns `IDisposable` to unwire);
`App.xaml.cs:OnStartup` calls it (`#if !DEBUG` gate) with the app-specific ignorable check and log
sinks.

The dialog is a `Wpf.Ui.Controls.FluentWindow`
(`Maktaby.Shared/Controls/WindowExceptionHandler.xaml`, no host assets referenced) bound to
`WindowExceptionHandlerViewModel` (`Maktaby.Shared/ViewModels`, `CommunityToolkit.Mvvm`:
`[ObservableProperty]`, `[RelayCommand]`). It offers **Continue** (keep the app alive,
`HasChosenContinue=true`, no shutdown) and **Exit Application** (`Danger`), plus **Copy details**;
only **Exit Application** shuts down — closing via the X button, Alt+F4 or any system close just
dismisses the dialog (treated as Continue). If you add new global exception sources, keep the
`HasChosenContinue` / `RequestClose(bool)` contract intact.

## Related

- Desktop layering: [`desktop-and-boxes.md`](desktop-and-boxes.md)
- Native widget host window: [`native-widgets.md`](native-widgets.md)
- Overview: [`overview.md`](overview.md)
