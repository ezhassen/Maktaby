---
status: active
updated: 2026-12-25
read-when: "Adding or changing a window, dialog, theme resource, web widget host, or the global exception UI"
---

# Windows, theming and web widget hosting

## Window rules

- Every `ui:FluentWindow` in `Views/AppWindows/` must derive from `AppFluentWindow`
  (`Views/AppWindows/AppFluentWindow.cs`), never directly from `FluentWindow`. The base sets
  `ExtendsContentIntoTitleBar="True"`, `WindowBackdropType="Mica"`, `WindowCornerPreference="Round"`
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

- `BoxControl` right-click on a desktop item opens the custom Win11-style WPF menu
  (`Controls/Win11ContextMenu.xaml/.cs`): rounded 8px flyout with subtle border/shadow, 34px rows,
  icon column, hover/pressed highlights, disabled state, separators, submenu chevrons/checkmarks,
  scrolling within the work area, and keyboard navigation via the WPF `ContextMenu`. Right-clicking
  an unselected item selects only it; an already-selected item keeps the selection. Shift+right-click
  bypasses the custom menu and opens the native classic shell menu directly.
- Regular filesystem items: top icon action row (Cut, Copy, Rename [single], Share [only when the
  native shell exposes a share verb], Delete), then Open (bold), Open with… (single file, via
  `rundll32 shell32.dll,OpenAs_RunDLL`), Copy as path, Properties and the footer Show more options.
  The footer closes the custom menu and invokes `ShellContextMenu.ShowForPath/ShowForPidl` at the
  cursor; `WindowDragController` disarm/context-suppression and `NoteMenuClosed` semantics stay.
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
- `Controls/Win11ContextMenu` executes a pending action on close while native resources are still
  alive, then disposes them (or disposes before a queued Show more options action). All custom
  labels/tooltips live in en/ar xlf (`Box.ItemMenu.*`). FolderPortal file rows keep their existing
  behavior for now.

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
