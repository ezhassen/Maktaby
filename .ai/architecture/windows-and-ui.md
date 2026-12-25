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
  keyboard navigation via the WPF `ContextMenu`. Right-clicking an unselected item selects only
  it; an already-selected item keeps the current multi-selection for the menu verbs. The clicked
  item takes focus without clearing that selection, and while the menu popup is open the control
  suppresses selection clearing on focus loss/deactivation (then restores focus to the item on
  close) so the right-clicked selection stays intact. The keyboard Menu key (`VK_APPS`) and
  Shift+F10 open the same custom menu for the focused/selected item
  (`ShowKeyboardContextMenu`, wired from `BoxContainerWindow.Window_PreviewKeyDown` — routed to
  whichever body has focus, Box or FolderPortal — plus `BoxControl_PreviewKeyDown` /
  `FolderPortalControl_PreviewKeyDown`; text boxes and inline rename keep their native key
  behavior). It operates on the current selection, is placed at the focused item's bottom-left
  (or the cursor when no item is focused), and focuses its first enabled entry so
  arrows/Enter/Escape work. `Win11ContextMenu` overrides `OnKeyUp` to swallow the `Key.Apps`
  release: WPF's `ContextMenu` otherwise closes itself on the Menu key's KeyUp right after it was
  opened on KeyDown. Shift+right-click bypasses the custom menu and opens the native classic shell
  menu directly; FolderPortal empty-space right-click keeps its paste menu.
- Opening a menu while another custom item menu is already shown replaces it cleanly: the old
  menu is detached and `DismissForReplacement()` cancels its pending action/callback, closes it
  and releases its COM/IDisposable resources before the new menu is shown. Close callbacks check
  identity against the active menu instance, so the old popup's asynchronous `Closed` event can
  never clear `_activeItemMenu`/selection guards or restore focus over the newer menu.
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
- Menu backdrop follows the same setting as app windows: `Win11ContextMenu` reads
  `UserSettings.GetWindowBackdropType()` and calls `Win11MenuBackdrop` on the popup HWND. Because
  WPF `ContextMenu` popups use `AllowsTransparency` (`WS_EX_LAYERED`), where DWM's
  `DWMWA_SYSTEMBACKDROP_TYPE` is ignored, non-layered hosts use the real system backdrop
  (`DWMWA_SYSTEMBACKDROP_TYPE` / legacy `DWMWA_MICA_EFFECT`) while layered popup windows use
  `SetWindowCompositionAttribute` acrylic blur-behind (`ACCENT_ENABLE_ACRYLICBLURBEHIND`) with a
  theme-matched tint plus a translucent surface brush over `FlyoutBackground`; `None`/high
  contrast/native failure falls back to the existing solid flyout background. It reapplies on
  open and on `ApplicationThemeManager.Changed` while open; native calls live in
  `Maktaby.Native` (`DwmApi`, `User32.SetWindowCompositionAttribute`) behind `Win32Apis`.
- `Controls/Win11ContextMenu` executes its close cleanup (drag/selection focus restore) before the
  pending action while native resources are still alive, then invokes the action and disposes them
  (or disposes before a queued Show more options action). `ShowAt` chooses pointer placement for
  mouse invocation or element placement for keyboard invocation and focuses the first enabled item
  when opened from the keyboard. All custom labels/tooltips live in en/ar xlf (`Box.ItemMenu.*`)
  and are reused by FolderPortal items; FolderPortal empty-area paste keeps its existing menu.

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
