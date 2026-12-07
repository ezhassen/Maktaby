---
status: active
updated: 2026-12-07
read-when: "Orienting yourself in the repo, adding a project or service, or deciding which layer a file belongs in"
---

# Solution overview

Maktaby is a Windows desktop organizer: it pins resizable Boxes holding shortcuts, files and folders
above the desktop, hosts web and native widgets, and runs a live-wallpaper engine behind the desktop
icons. The main app is WPF on .NET 10 (`net10.0-windows10.0.19041.0`, PerMonitorV2 DPI through
`app.manifest`); `Maktaby.Native` owns every Win32/Shell/COM declaration in the solution.

## Runtime shape

```
Maktaby.exe  (tray-only WPF app; App.xaml.cs is the composition root)
  ├─ DesktopManager ── desktop surface (above icons) + Box container windows + shell watcher
  ├─ LiveWallpaperManager ── Maktaby.LiveWallpaper engine (behind icons, own engine thread)
  ├─ Widgets ── web widgets (WebView2) and native widgets (WidgetSdk plugins)
  └─ App windows ── Settings, About, widget gallery/editor, log viewer, performance monitor
```

The app runs from the tray; `DesktopSurface` is the invisible window glued to the desktop that
receives the desktop input, and each Box is one window/control holding many items.

## Projects

| Project | Kind | Responsibility |
| --- | --- | --- |
| `src/Maktaby` | WinExe (WPF) | The app: views, view models, Box/desktop management, shell services, settings, tray. |
| `src/Maktaby.Shared` | library (WPF) | Code shared by the app and widget tooling: dialogs, view models, the native-widget compiler. |
| `src/Maktaby.WidgetSdk` | library (WPF) | Plugin contracts only: `INativeWidget`, base control, manifest, folder-kind helper. |
| `src/Maktaby.Native` | library | Every Win32, Shell and COM declaration (`[LibraryImport]`, marshallers, desktop-layer core). |
| `src/Maktaby.LiveWallpaper` | library | The wallpaper engine: layer host, renderers, video/GIF/web rendering. |
| `src/Maktaby.WidgetPrebuild` | build tool (exe) | Precompiles app-provided native widgets; invoked by `Maktaby.csproj`, never by hand. |
| `src/Maktaby.WidgetsCreator` | WinExe (WPF) | Standalone authoring tool for web widgets; not on the app's runtime path, and CI does not build it. |

## Inside the main app

- **Core/Models** — domain types. Keep them simple and extensible.
- **Core/Interfaces** — contracts, including platform abstractions. Use Core geometry types
  (`RectD`, `PointD`, `SizeD`) instead of WPF/Win32 coordinate types.
- **Core/Services** — platform-independent implementations only (no OS-specific IO).
- **Shell/** — Windows Shell behavior. Shell COM interop itself lives in `Maktaby.Native`
  (`Shell32`/`ShellCom`); `Shell/` keeps only the calling services.
- **Win32APIs/** — raw Win32 callers. `NativeMethods/Win32Apis.cs` is the UI's thin wrapper over
  `Maktaby.Native`; `Services` holds the callers. All declarations live in `Maktaby.Native`.
  Desktop-band glue (ownership, tool-window/minimize styles, activation and z-order pins) lives in
  `Win32APIs/Services/DesktopLayer.cs` — attach new desktop windows through `DesktopLayer.Attach`
  instead of copying the sequence.
- **Views / Controls / Converters / Resources / WPFServices / AttachedProperties / Animations /
  App.xaml** — WPF only. View models use `CommunityToolkit.Mvvm` source generators
  (`[ObservableProperty]`, `[RelayCommand]`).
  - **Views/DebugViews/** WPF debugging overlays.
  - **Views/AppWindows/** app windows such as Settings and About.
  - **Views/Containers/** windows that host widgets/controls placed on the desktop surface.
  - **Views/HelpersViews/** overlays, ghost windows and other non-interactive helpers.
- **Helpers/** static or sealed shared helper classes; may use WPF types.
- **WPFServices/** services that touch WPF types directly (for example `ImageSource`).
- **WebWidgets/** built-in web widgets.
- **AttachedProperties/** WPF attached properties.
- **Animations/** WPF animations.
- **docs/** user-facing guides (`native-widgets.md` is the plugin authoring reference).

Widget-specific layers (`Maktaby.WidgetSdk`, `NativeWidgetService`, the native widget host and the
prebuild) are covered in [`native-widgets.md`](native-widgets.md); desktop/Box structure in
[`desktop-and-boxes.md`](desktop-and-boxes.md); windows and theming in
[`windows-and-ui.md`](windows-and-ui.md); the wallpaper engine in
[`live-wallpaper.md`](live-wallpaper.md).

## Dependency injection

- All services are registered in `App.xaml.cs` (`ConfigureServices`). Register new services there
  behind their Core interface. Prefer `AddSingleton` for stateless platform services and
  `AddTransient`/`AddSingleton` for view models as appropriate.
- View models get their dependencies via constructor injection resolved from `App.Services`.

## Where data lives

| Path | Contents |
| --- | --- |
| `%LocalAppData%\Maktaby` | `UserSettings.json`, `boxes.snapshot.json` (layout), `UserWidgets/`, `WidgetSettings/`, `Updates/` |
| `%TEMP%\Maktaby` | Daily rolling log files (`Maktaby<date>.log`) — read these for runtime issues |

## Where to go next

- Build, verify, release: [`../guides/build-and-verify.md`](../guides/build-and-verify.md)
- Desktop surface, Boxes and shell item tracking: [`desktop-and-boxes.md`](desktop-and-boxes.md)
- Native widgets: [`native-widgets.md`](native-widgets.md)
- Live wallpaper: [`live-wallpaper.md`](live-wallpaper.md)
- Windows, theming and known UI quirks: [`windows-and-ui.md`](windows-and-ui.md)
