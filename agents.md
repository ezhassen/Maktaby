# AGENTS.md — Maktaby

Maktaby is a Windows desktop organizer: resizable Boxes pinned above the desktop for shortcuts,
files and folders, web and native widgets, and a live-wallpaper engine rendered behind the desktop
icons. WPF on .NET 10 (`net10.0-windows10.0.19041.0`); `Maktaby.Native` owns every Win32/Shell/COM
declaration.

## Start here

This file is the **always-loaded contract**: routing, hard rules and commands. Deep explanations
live in `.ai/` and are opened only when the task needs them.

1. Match the task to the routing table below and read those docs **before** editing.
2. Grep the code only to confirm a detail the doc does not cover. Do not scan the repository to
   "understand the architecture"; if a route is missing, add it here or to `.ai/README.md`.
3. If a doc and the code disagree, fix the doc in the same change (or fix the code if the doc is
   the contract). Bump the doc's `updated` date.
4. Check a plan's `status` before trusting it: `proposal` / `in-progress` means verify in code.
5. Keep context small: read one route doc plus one guide; for a plan over ~10 KB, read the status
   and the relevant section, not the whole file.
6. Keep changes consistent with the structure, naming, style and patterns of the surrounding code.

**Catalog**: [`.ai/README.md`](.ai/README.md) lists every doc with its status, date and `read-when`.

## Commands

```powershell
dotnet restore
dotnet build src/Maktaby/Maktaby.csproj     # app + its ProjectReference closure
dotnet build Maktaby.slnx                   # everything, incl. Maktaby.WidgetsCreator (CI skips it)
dotnet run --project src/Maktaby             # launch the app
pwsh .ai/scripts/check-docs.ps1              # after adding or moving docs
```

- Solution: `Maktaby.slnx` (XML; `dotnet build` understands it). SDK pinned in `global.json`,
  package versions centralized in `Directory.Packages.props`.
- Runtime logs: `%TEMP%\Maktaby\Maktaby<date>.log`.
- Build, verification and installer-naming details:
  [`.ai/guides/build-and-verify.md`](.ai/guides/build-and-verify.md).
- There are no test projects: verification is a warning-light build plus a manual UI check.

## Routing table

| Task | Read before coding |
| --- | --- |
| Orienting in the repo, adding a project or service, layer questions | [`.ai/architecture/overview.md`](.ai/architecture/overview.md) |
| Desktop surface/layering, Box or container behavior, shell item tracking, hide-all | [`.ai/architecture/desktop-and-boxes.md`](.ai/architecture/desktop-and-boxes.md) |
| Native widget, WidgetSdk, compile cache, prebuild | [`.ai/architecture/native-widgets.md`](.ai/architecture/native-widgets.md) then [`.opencode/skills/maktaby-native-widgets/SKILL.md`](.opencode/skills/maktaby-native-widgets/SKILL.md) |
| Live wallpaper, renderers, pause supervision, post-resume memory | [`.ai/architecture/live-wallpaper.md`](.ai/architecture/live-wallpaper.md) |
| Window/dialog/theme rules, web widget hosting, exception UI | [`.ai/architecture/windows-and-ui.md`](.ai/architecture/windows-and-ui.md) |
| Adding or changing a Win32/Shell/COM call | [`.ai/guides/add-native-api.md`](.ai/guides/add-native-api.md) |
| Building, verifying, installer asset naming | [`.ai/guides/build-and-verify.md`](.ai/guides/build-and-verify.md) |
| Release, tag, versioning | [`docs/releasing.md`](docs/releasing.md) |
| Docs, plans, OpenCode setup | [`.ai/guides/agent-docs-workflow.md`](.ai/guides/agent-docs-workflow.md) |
| Localization (app or native widgets) | [`.ai/plans/localization.md`](.ai/plans/localization.md) + [`.ai/plans/native-widget-localization.md`](.ai/plans/native-widget-localization.md) |
| Update checker/channels | [`.ai/plans/update-checker.md`](.ai/plans/update-checker.md) |
| AI widget assistant (preview), provider settings, agent tools | [`.ai/plans/widget-ai-assistant.md`](.ai/plans/widget-ai-assistant.md) |
| Performance work (startup, memory, measured history) | [`.ai/plans/performance-investigations.md`](.ai/plans/performance-investigations.md) + [`.ai/plans/startup-performance.md`](.ai/plans/startup-performance.md) + [`.ai/plans/memory-improvements.md`](.ai/plans/memory-improvements.md) |
| Open work, tickets, what is already done | [`.ai/plans/work-tracker.md`](.ai/plans/work-tracker.md) |

## Non-negotiables

1. **Never use scripts to edit project files.** Use the Edit tool.
2. **Never auto-commit.** Do not run `git commit` unless the user explicitly requests a commit.
3. **Core stays platform-free.** `Core/` may only define models, interfaces and pure-.NET service
   implementations — no WPF, Win32 P/Invoke or Shell COM. Use Core geometry types (`RectD`,
   `PointD`, `SizeD`) in contracts and convert at the boundary.
4. **All native interop lives in `Maktaby.Native`.** Never scatter `DllImport`/P/Invoke elsewhere.
   New APIs are `[LibraryImport]` (never `[DllImport]`, never CsWin32): the project is
   `IsTrimmable`, so a `DllImport` there is a trimming regression, not just style. Procedure:
   [`.ai/guides/add-native-api.md`](.ai/guides/add-native-api.md).
5. **A Box is one control/window holding many items.** Never create a Window or native handle per
   `BoxItem`.
6. **Attach desktop windows through `DesktopLayer.Attach`** (`Win32APIs/Services/DesktopLayer.cs`);
   never copy the ownership/tool-window/z-order sequence.
7. **UI-thread work goes through `IDispatcher`** (`Helpers/WpfDispatcher`, registered in
   `App.Services`). Register services in `App.xaml.cs` behind their Core interface.
8. **Say "Box" everywhere** (code, comments, UI), never "Fence".
9. **CommunityToolkit.Mvvm**: prefer `public partial` properties over private backing fields for
   `[ObservableProperty]` (supported since 8.4):
   `[ObservableProperty] public partial string Name { get; set; }`.
10. **DPI**: `Maktaby/app.manifest` declares PerMonitorV2 — do not remove it, and do not add a
    `compatibility` section (SxS activation fails on this machine with one; verified by
    bisecting). Container rescaling keys off `DesktopResolution` (DIP work area) only; rescaling
    by the DIP ratio preserves physical size and relative layout across DPI changes, so there is no
    physical-pixel special-casing.
11. **Desktop geometry is primary-display only** (for now): widgets, containers and the surface
    have no multi-monitor positioning support, and rescaling uses the primary work area.
12. **Keep the NuGet surface small.** Allowed today: `Microsoft.Extensions.DependencyInjection`,
    `CommunityToolkit.Mvvm`, `Wpf.Ui` (4.3.0), `Wpf.Ui.Tray` (4.3.0), and `AvalonEdit` (6.3.1.120,
    user-approved for HTML/CSS/JS highlighting in `WidgetDataWindow` only). Versions live in
    `Directory.Packages.props`, never on a `PackageReference`.
13. **WPF-UI usage**: reference resource dictionaries via `ui:ThemesDictionary` /
    `ui:ControlsDictionary` (legacy `/Wpf.Ui;component/...` pack URIs are obsolete). Every
    `ui:FluentWindow` in `Views/AppWindows/` derives from `AppFluentWindow`, never `FluentWindow`
    directly (`LoadingDialog` is exempt). Collapsible section cards use
    `Controls/CollapsibleGroupBox` — never hand-roll a chevron/header toggle. Pass the provided
    user-data folder straight to WebView2 init (the engine creates `EBWebView` inside it).
14. **Performance**: the app runs continuously. No polling, timers or excess dispatcher use; prefer
    event-driven APIs (monitor/DPI/Explorer/filesystem notifications). Cache icons and load them
    lazily; do not retain Shell/COM objects. No per-frame or per-item allocations in hot paths.
    Looping visuals must stop when not visible: `Visibility.Collapsed` does NOT stop animation
    clocks, so gate the loop on the live condition (bind `IsIndeterminate`, stop storyboards in
    `OnSuspend`/`Unloaded`/`Dispose`) — one forgotten `ProgressRing` per box is a permanent idle
    CPU baseline.
15. **Build must stay warning-light and succeed.**

## Releasing

Never build or upload an installer by hand: releases are tag-driven and GitHub Actions does the
rest ([`docs/releasing.md`](docs/releasing.md)). A `-beta` tag must be reachable from `develop`,
a plain tag from `main`; a beta series holds its core still. One tag publishes **four** installers
(`{x64, arm64} × {lean, full}`) — the names are owned by `build.ps1` / the generated
`BuildTarget.inc` and must never be hard-coded anywhere.

## Commit messages

Releases build the public changelog from the first line of every commit subject, so every commit
must start with one of these conventional types (an optional gitmoji prefix such as `:bug:`,
`:sparkles:`, `:memo:` is fine and is stripped from the changelog):

- `feat:` (or `feat(scope):`) and `perf:` → **Highlights**
- `fix:` → **Fixed**
- `docs:`, `refactor:`, `chore:`, `ci:`, `build:`, `style:`, `test:` → **Internal**

Use an imperative subject after the type, one logical change per commit — e.g.
`:bug: fix: keep widget chrome overlay above its widget` or `feat(ai): attach preview to the next
message`. Unprefixed or vague subjects ("update", "changes") fall into **Other**; merge commits
are skipped. Full mapping: `docs/releasing.md` → "How commits are grouped".

## Repo map

| Path | Purpose |
| --- | --- |
| `src/Maktaby/` | Main WPF app: views, view models, desktop/Box management, shell services, tray |
| `src/Maktaby.Shared/` | Shared dialogs/view models and the native-widget compiler |
| `src/Maktaby.WidgetSdk/` | Native-widget plugin contracts only |
| `src/Maktaby.Native/` | All Win32/Shell/COM declarations and the desktop-layer core |
| `src/Maktaby.LiveWallpaper/` | Live-wallpaper engine (behind the desktop icons) |
| `src/Maktaby.WidgetPrebuild/` | Build-time native-widget precompiler (invoked by `Maktaby.csproj`) |
| `src/Maktaby.WidgetsCreator/` | Standalone web-widget authoring tool (not on the runtime path) |
| `docs/` | User-facing guides: native widgets, releasing |
| `website/` | Landing page (plain HTML/CSS/JS) |
| `build.ps1`, `build_publish.ps1`, `installer.iss`, `Installer/` | Publish + installer pipeline |
| `.github/workflows/` | CI, release and Pages workflows |
| `.ai/` | Agent knowledge base (architecture, guides, plans, docs checker) |
| `.opencode/` | Project skills and slash commands |

## Documentation

- `.ai/architecture/` — how the system works now.
- `.ai/guides/` — repeatable procedures.
- `.ai/plans/` — dated proposals, investigations and implementation records; check `status`.
- Every doc has front matter (`status`, `updated`, `read-when`) and is indexed in
  `.ai/README.md`.
- After adding or moving docs, run `pwsh .ai/scripts/check-docs.ps1`.
- Do not duplicate deep explanations here; add a route instead.

### AI working files

- The `.ai` knowledge base is committed: `README.md`, `architecture/`, `guides/`, `plans/`,
  `scripts/`.
- `.ai/probe/` and `.ai/verify/` are throwaway harnesses and stay git-ignored, along with scratch
  files at the `.ai` root (notes, backups, one-off scripts). Never scatter agent files elsewhere in
  the repo.
- `.ai/plans/work-tracker.md` is a forward-looking list only: open todos, tickets and verification
  steps. Mark finished items `[x]` with a one-line how; no completed-work narratives.
