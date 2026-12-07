---
status: reference
updated: 2026-10-26
read-when: "Picking up open work, checking whether a task is already done, or recording a new todo or ticket"
---

# Maktaby — work tracker

All paths repo-relative. Checked = done (one-line how); unchecked = open. No history here.
Design rationale lives in `.ai/architecture/`, not this file.

## OPEN

### Winget
- [x] First submission: PR microsoft/winget-pkgs#449836 for 1.0.33. Validation **passed** (`Azure-Pipeline-Passed`, `Validation-Completed`, no error/policy labels) — tags `desktop/organizer/wallpaper/widget` were accepted by Manifest Policy Validation
- [ ] Confirm the Microsoft CLA is signed for this account (cla.opensource.microsoft.com) — a `Needs-CLA` label blocks the merge and it is checked outside the validation pipeline
- [ ] Wait for moderator review, then package approval in the winget-pkgs dashboard. Merging the PR is NOT enough; only after approval does it reach the CDN source
- [ ] After the package is live, add `winget install EzzHassan.Maktaby` to the README install section (deliberately not added yet — it would not resolve until then)

### Winget — 1.0.37 manifest update (release has 4 installers)
- [ ] **Edit the open PR in place, do not open a second one.** The package is not in the repo yet, so `wingetcreate update` cannot work and a second PR for the same package is closed as a duplicate. Rename `winget/manifests/e/EzzHassan/Maktaby/1.0.33/` → `1.0.37/`, set `PackageVersion: 1.0.37`, and retitle the PR to "New package: EzzHassan.Maktaby version 1.0.37"
- [ ] **The manifest can list only TWO installers, not the four release assets.** winget's validator keys installer uniqueness on `{installerType, arch, language, scope}`, so two Inno entries both marked `x64` (lean + full) = `Manifest Error: Duplicate installer entry found` → the PR cannot merge. Decided: list the **`-full`** (self-contained) asset for **x64 + arm64** only. Lean would need a `PackageDependencies` entry for the .NET Desktop Runtime instead, and a separate package identity (`EzzHassan.Maktaby.Full`) would split search results — not worth it at launch
- [ ] **List ARM64.** Without an `arm64` entry, ARM64 users silently get the emulated x64 build
- [ ] **Hashes come from the published release, not the local build.** Validation downloads the installer and compares the SHA256: `gh release download v1.0.37 -R ezhassen/Maktaby -p 'Maktaby-1.0.37-*-setup-full.exe' -D $env:TEMP\winget` then `Get-FileHash <file> -Algorithm SHA256`
- [ ] **Inno language fallback in silent mode.** winget installs Inno with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`, and Inno still shows the *language-selection* dialog in silent mode when the OS language matches no `[Languages]` entry — the install hangs on e.g. a German Windows. Verify English is the first/default entry in `installer.iss` `[Languages]`, else add `InstallerSwitches: Silent: ... /LANG=english` to the manifest
- [ ] **Nudge the moderator review, but read the labels first.** New packages are reviewed oldest-first and get more scrutiny (identity, installer provenance, metadata accuracy), so ~9 days in the queue is normal — the community reports new-package PRs averaging well over a week. `Needs-Author-Feedback` means it is waiting on **us** and the bot auto-closes after 10 days; `Validation-Completed` / `Azure-Pipeline-Passed` means it is queued. If queued: one polite comment, or @mention 1–2 recently-active community moderators (find them from recently *closed* PRs), or ask in the repo's Discord/Gitter. Never mention more than two moderators at once

### Why `winget/` has to live in this repo (do not delete it)

The GitHub Action never regenerates a manifest from scratch — it copies the newest committed
manifest and stamps three values (version, installer hash, release date). So
`winget/manifests/e/EzzHassan/Maktaby/<version>/` is the **template source of truth**, and
`winget/new-manifest.ps1` is the step that transforms it. Without that folder committed to
`main`, the Action fails at startup ("No manifests directory"). The `+2` lines in the repo
copy of the 1.0.33 installer manifest that are not in the submitted PR
(`MinimumOSVersion`, `UpgradeBehavior`) are deliberate: they cannot be added to an
already-merged manifest, so they enter at 1.0.34 by living here.

### Steps to make the GitHub Action update the manifest

The automation is **parked on the local `wingetworkflow` branch** (commit `28749cc`, 5
files: `.github/workflows/winget.yml`, `winget/new-manifest.ps1` and the three 1.0.33
manifests). `develop` and `main` do not contain it. That is deliberate: the Action is
useless and noisy until the winget package is actually live, so it should not sit on main
running on every release in the meantime.

- [ ] **0. Merge `wingetworkflow` into `develop`, then promote `develop` -> `main`** — but
  only after the winget package is public and installable. Order matters: this merge must
  land on `main` *before* the next stable tag is cut, or that release gets no automated
  manifest and needs a manual `wingetcreate` submission (and then commit that new version
  folder into `winget/manifests/` so the template stays current). Do not delete the branch
  until then
- [ ] **1. Fork** `microsoft/winget-pkgs` -> `github.com/ezhassen/winget-pkgs` (the Action
  pushes a branch here; it never writes to upstream)
- [ ] **2. Secret** `WINGET_PKGS_TOKEN`: a **classic** PAT, scope `public_repo` only.
  A fine-grained token does NOT work — winget-create documents it as unsupported
  (microsoft/winget-create#595), because opening a PR against `microsoft/winget-pkgs`
  needs access to a repo a token scoped to the fork cannot have
- [ ] **3. Variable** `WINGET_PKGS_FORK` = `ezhassen/winget-pkgs` (optional; that is the default)
- [ ] **4. Merge** `winget/` **and** `.github/workflows/winget.yml` to **main**, in the same
  merge. The trigger is `release: published` and `actions/checkout` fetches the *tagged
  commit*, so a workflow merged after a tag was cut will not see that release
- [ ] **5. Verify** with the first automated run: Actions -> Winget should show the SHA
  cross-check pass, the manifest diff (3 files, one new version folder), and a PR opened
  against `microsoft/winget-pkgs` from the fork branch `winget/<version>`. The run
  deliberately **skips pre-releases** and hard-fails on a release-notes hash mismatch

### What the Action deliberately does NOT do

- Package approval in the winget-pkgs dashboard, and CDN propagation after merge, are manual
  and outside the repo. Treat "PR opened" as the end of automation, not "package is
  installable"
- It does not retry a submission: a version folder already present on the fork makes the next
  run fail loudly rather than silently overwriting. Delete the folder on the fork, or ask
  `@wingetbot run` on the PR, to recover

### Live verification
- [ ] Verify post-hibernate fix live: install build, hibernate → resume, watch `%TEMP%\Maktaby\Maktaby<date>.log` for "Settled topology disagrees" (expect ~0 rebuilds when topology unchanged) + "Post-resume native memory elevated" (expect none when healthy), Task Manager private bytes stable across 2–3 cycles
- [ ] Confirm the NativeWidgets post-resume climb across several cycles: hibernate → resume, read the **ungated** "Render tier 0" / "recovered" lines (each carries `private=…MB` + the census, no switch needed). Enable `GlobalFeaturesSwitches.EnableHealthSnapshots` only for the minute-by-minute trend. **Decision rule:** if private bytes still climb while `cache:0` persists after a tier-0 pass, the BitmapCache hypothesis is dead — look at window render surfaces, do not widen the cache work

### Idle CPU
- [ ] Hands-off A/B, engine off: hide the clock widget, leave the mouse alone 60 s, read Task Manager → Details → `Maktaby` CPU. Needed because all prior traces caught live mouse input (~10 Hz `NativeClock` timer suspected), so interaction and baseline were never separated
- [ ] Idle 2–3.6% CPU with live wallpaper on — not a leak: `VideoRenderer` frame path + MF thread stay hot while *playing*. `ToggleDisableAsync` intentionally covers containers/widgets only
- [ ] `dotnet-trace` before/after the supervisor merge to confirm the CPU win (see done item "PlaybackSupervisor structural")

### TICKET
- [ ] **Weather hero icon: the crescent moon is MIRRORED under an Arabic session.** The icon is meant to keep its position (right side) but never be mirrored. Reproduced by the user after deleting the obj cache and rebuilding — so it is not a stale-prebuilt illusion. My own harness MISSED it because I tested the code-2 sun+cloud glyph, which is near-symmetric; only an asymmetric glyph (the crescent) exposes it. WPF does not mirror a `Path`, and `WeatherWidget`/`NativeWidgetControl` contain no mirroring transform, so the cause is still unidentified. Next step: render the night glyph (`BuildWeatherGeometry` code for clear-night, not code 2) under `FlowDirection=RightToLeft` and diff the pixels against LTR, then find which layer mirrors. Suspect the SDK host rather than the widget: `NativeWidgetControl.ApplyContentFlowDirection` only assigns the property, so check whether the *window/chrome overlay* mirrors its content.

## DONE (leak/CPU hunt)

- [x] Icon pipeline — LRU-1000 icon caches + GDI try/finally (`IconImageService.cs`); in-place `ApplyFolderItems` diff (`BoxViewModel.cs`)
- [x] WebView2 sprawl — teardown/suspend coverage verified sound; added startup `EBWebView` prune (`WebViewUserDataMaintenance.cs`, hooked in `App.OnStartup`)
- [x] Pinned windows/VMs — `BoxContainerWindow.OnClosed` detaches VM subs + kills hover timer; `BoxViewModel.Dispose()` in `RemoveTab`; de-static `BoxControl` drag refs; `Detach()` clears the static source window; `MainViewModel.RemoveContainer` unregisters boxes + disposes tabs
- [x] Layout/decode storms — folder diff (above) + cached `ThumbnailBitmap` (`WidgetsListWindow.xaml.cs`)
- [x] Layered GPU/always-on — removed tray-host transparency; icon-size safety-net backs off 10s→60s; clock/calendar timers verified suspend/dispose-aware; global hook stays off
- [x] `FolderPortalControl` — idempotent VM attach, guarded 13× `AddHandler`, unload detach
- [x] `WebWidgetControl` — detach-before-attach visibility/theme subs
- [x] `ShellDesktopWatcher` — `UnregisterClass` on `Stop` (new `WindowsNative.User32` import)
- [x] `DesktopSurface` — detach-before-attach hook/layer glue (`DetachLayerGlue`); cached `_surfaceHwnd` instead of per-call resolve
- [x] Container close zero-HWND — detach uses the attach-time `_layerHwnd`, not a dead re-resolve
- [x] Live-wallpaper COM probe noise — HKCR CLSID pre-check before activating `DesktopWallpaperClass`
- [x] Tray binding error 4 — removed redundant `FindAncestor MenuItem` bindings (inheritance covers it)
- [x] Snap-list per-pixel allocs — pooled `Action<List<RectD>>` collectors in `WindowDragController`
- [x] Settings preview per-tick regen — coalesced to one dispatcher-pass update
- [x] Lazy async folder load — no ctor enumeration; off-UI-thread load with coalescing; `ProgressRing` on `IsLoadingFolder` (stuck-on fix: the setter owns all writes); `Ensure` on select
- [x] Watcher suspend/resume — suspend on background tab/rolled/hidden (`IsVisible` gate); refresh on return only when events were missed (epoch-guarded flag)
- [x] `ContainerViewModel` dispose — named `OnSelectedIndexChanged`, `Dispose()` detaches child subs, called from `MainViewModel.RemoveContainer`
- [x] `ProgressRing` render loops — indeterminate rings animate even while `Collapsed`; `IsIndeterminate` now bound to the live flag instead of constant `True`
- [x] Startup-under-fullscreen shows Playing — `ApplyToMonitor` enforces the current pause state on fresh renderers post-`Load`, **and** `Enable()` now creates the supervisor *before* `ApplyFromConfig` (the supervisor didn't exist yet at apply time and its first evaluation reports no transition for a pre-existing state, so nothing paused the fresh renderers)
- [x] Wallpaper media preload into RAM — shared refcounted LRU `PreloadedMediaCache` (mtime-validated, `LiveWallpaperPreloadMaxMB` default 100, live-applied in Settings → General); videos ≤ cap play via `CreateFromStream` after a URI fast-start + one seamless swap; animated GIFs play from a shared `MemoryStream`; monitor shows per-monitor Preloaded column + shared total
- [x] Post-hibernate 3 GB private + 5% CPU — confirmed private-bytes growth, not WorkingSet inflation. Cause: filesystem event storms post-resume (AV/indexer/sync) driving full folder enumerations per event + LOH churn. Folder watcher events now batch into ONE trailing UI pass of single-item deltas with one in-memory resort; storms >1000 collapse to a single full refresh; ambiguous cases fall back to full refresh. Added a managed-heap readout to `PerformanceMonitor` so a recurrence splits managed vs native instantly
- [x] Post-hibernate 1–3 GB native video-memory stranding — dump+ETL diagnosis: 34× ~32 MB write-combined private blocks, stacks `d3d9 → igd9trinity64 → dxgkrnl` = MF decoder pools orphaned per video-pipeline destroy, zero managed owners left. **Mitigation only** (driver strands are uncurable): notifications re-glue + settled-pass rebuild-if-mismatch instead of immediate `ReapplyAll`; resume arms a 10 s settle + one recycle gated on elevated private bytes (900 MB / +350 MB, once per resume + 30 min cooldown); unlock no longer shortens a pending settle. Full analysis in `.ai/architecture/live-wallpaper.md` → Known issues
- [x] Per-desktop wallpaper orphan churn — Windows never deletes `VirtualDesktops\Desktops\{guid}` keys, so `ReadAll`/`SetAll`/`Restore` touched 155 entries per apply. Now scoped to live desktops via `VirtualDesktopIDs`, with an all-subkeys fallback when unreadable
- [x] MediaPlayer pool hardening — fewer destroys = fewer ~32 MB driver strands; fixed ctor-rent handing a live player to two renderers, added checked-out tracking so affinity never shares a live player, cached the monitor-count cap (60 s TTL; the perf monitor polls ~1 Hz), `TrimAffinity` skips still-rented players, stats gained `inuse`
- [x] MediaPlayer pool clear on leaving video — `ApplyToMonitor` calls `VideoRenderer.ClearPool()` for image/web selections; `ClearIdle` touches only generic + idle-affinity players
- [x] Shared wallpaper path classification — new `WallpaperPath` (`WallpaperKind {None,Image,Video,Web}`) moved off `Engine`; video is a positive `CodecSupport.VideoExtensions` check, `None` = unsupported (skip + `ClearRenderer`, never attempted)
- [x] NativeWidgets post-resume native climb — **mitigation, root cause unconfirmed**; user-verified that memory dropped after resume. `WidgetWindow.OnRenderTierChanged(bool)` (no-op default) called on tier 0 + recovery; `NativeWidgetWindow` and `WebWidgetWindow` share `Helpers/SoftwareRenderingFallback` (cache drop + chrome-overlay freeze + `ForgetCaches()` on teardown). Cache lifecycle proven with a temporary forced-tier harness (since removed): `cache:1` → tier 0 → `cache:0` → recovery → `cache:1`. See `.ai/architecture/native-widgets.md` → Known issues
- [x] `PlaybackSupervisor` idle CPU — per-evaluation cost cut, no behavior change: class name memoized per HWND (pruned to the live set each capture, so a recycled HWND can't serve a stale name), `EnumWindowsProc` hoisted to a field with a `[ThreadStatic]` handoff list (captures can overlap — the direct-call entry points bypass the evaluation gate), per-thread `StringBuilder`, debounce timer re-armed once per storm instead of once per event, dropped the no-op `TranslateMessage`. Bonus: memoized names are reference-stable, so `LastInputs.SameExceptQuns`'s `SequenceEqual` no longer string-compares every window
- [x] `PlaybackSupervisor` structural — **two supervisors were alive at once** (engine `EnsurePlayback` + `DesktopManager.StartWidgetAutoPause`): every WinEvent delivered twice, every evaluation walking all top-level windows twice. Merged into one shared supervisor with per-subscriber policies; the merge shares the *capture*, never the policy, so the asymmetric setting still works. Verified: one `Playback event hooks installed` at startup, `'wallpaper' attached (1 active, started hooks)` + `'widgets' attached (2 active, reused hooks)`, pre-merge ×2 duplication of every transition gone, ref-count matrix proven with a throwaway harness. Design in `.ai/architecture/live-wallpaper.md` → Shared pause supervision

## DONE (features)

- [x] Per-instance native-widget settings ? `DesktopItemContainer.SettingsFileName` (`string?`, `[JsonIgnore(WhenWritingNull)]`), assigned only when a same-slug instance holding `null` already exists; files are `WidgetSettings\{slug}\settings_{8hex}.json` (App, migrated from the old flat path on first resolve) and `UserWidgets\{slug}\settings*.json` (User). Names are random and never renamed, so a delete can never cross-wire settings. Deleted only when non-null, and only via `DesktopManager.RemoveContainer` — reset/restore remove containers through `IContainerService` directly and so never trip it. `MigrateSharedWidgetSettings` gives pre-existing duplicates private files seeded from the shared one, then `CleanupOrphanedWidgetSettings` drops instance files no container references. Untrusted name (it round-trips through the snapshot) is rejected to the default path

- [x] Backup/restore gaps ? `.dbe1` now carries `WidgetSettings/` alongside `UserWidgets/`, restore **overlays** instead of replacing (`OverlayDirectory` — a widget only on disk survives, one in both is overwritten), and `MergeSettingsJson` applies the bundle's keys onto the live `UserSettings.json` so a setting added since the backup is not reverted to a default. An already-open Settings window is reloaded from `UserSettings` after a successful restore, without which `Save()` wrote the pre-restore fields back and undid the restore. Verified by driving the real private statics via reflection (14/14). Reset also deletes `WidgetSettings/` so built-in widgets return to their declared defaults

- [x] Lightbox gallery navigation ? `show((i + n) % n)` over the `[data-lightbox]` triggers, so prev/next loop at both ends; arrows + buttons + touch swipe; counter pill; neighbours pre-decoded. Verified wrap-around in both directions, keyboard, close-restores-scroll, 414px and 1440px
- [x] Pages workflow Node 24 ? `checkout@v7`, `configure-pages@v6`, `upload-pages-artifact@v5`, `deploy-pages@v5` (v4/v5 generation runs Node 20 and the runners warn on every run); trigger narrowed to `branches: [main]` so a develop push never publishes. `ubuntu-latest` left alone — the Ubuntu 26 notice is informational and the migration is transparent for a pwsh+bash job

- [x] Landing page ? `website/` (no build tooling; dark+light toggle persisted, reveals, lightbox, mobile nav). Stable/Beta download buttons resolved live from the GitHub releases API — Stable renders as a disabled **"No stable release yet"** button until the first stable tag exists, and falls back to the releases page when the API is rate-limited/offline. Images are not duplicated: `website/build.ps1` stages `.github/assets` into `dist/img`; `.github/workflows/pages.yml` deploys to gh-pages and fails the build on any unresolvable local `src`/`href`53|
- [x] Native widget settings persistence + UI — `INativeWidgetSettingsService` (user-folder `settings.json`, app widgets in `AppData/WidgetSettings/{slug}.json`, defaults on first load, unknown/mismatched values ignored); applied in `AttachPlugin` via `ValueChanged`; `WidgetSettingsWindow` (per-kind editors, live-apply, Save persists, Cancel reverts, Reset restores defaults); `DisplayName`; clock `showTicks`/`showHours`/`showAmPm`/`showDate`, 1-min timer when seconds hidden
- [x] Native widget settings `ListOfStrings` — SDK `Coerce` arm with option-membership validation (also fixed: the new `DefineSetting` overload never added to the list); host `ComboBox` editor + load path treats it as string; clock `showSeconds`+`smoothSeconds` merged into `secondsHandMode` (Hide/Smooth/Step)
- [x] Native widget settings in WidgetSdk — `WidgetSetting` (typed getters, string/number/bool), opt-in `IWidgetSettingsProvider` (no `INativeWidget` break), `NativeWidgetControl.DefineSetting/FindSetting`; demo `showSeconds` on the built-in clock + authoring docs
- [x] `BodyContent` built in code-behind — XAML hosts an empty grid; children created on demand (single cached instance per kind), shown via `ShowBodyChild`, nullable `BoxContent`/`FolderPortalContent` with all call sites null-guarded
- [x] Tab hover-switch dwell — `TabItem_DragLeave` cancels the pending switch so only an uninterrupted 400 ms dwell fires; no position check (`IsMouseOver` freezes in OLE drags); routed enter/leave
- [x] Copying indicator for file drops — `DropHelper.AddToBoxAsync` takes `IProgress<DropProgress>`; `BoxControl` shows a bottom-centered pill, external drops only. Stuck-pill fix: `Progress<T>` posts async so a fast drop's "show" could land after the hide — generation counter drops stale posts
- [x] Cross-kind widget Change — both widget menus open the unfiltered gallery; same-kind swaps in place, cross-kind removes the old container and creates the other kind at identical bounds
- [x] Gallery preview WebView2 env — relocatable `UserDataFolder`, pointed at `EBWebView.Previews` in `App.OnStartup`, covered by the startup prune
- [x] Gallery `PressedForeground` binding error — WPF-UI Button template copies state brushes via `{Binding RelativeSource=TemplatedParent}`; a `DataTemplate` child's `TemplatedParent` is the `ContentPresenter`, which lacks those DPs. Local `GalleryRowButtonTemplate`: `TemplateBinding` only in the visual tree, state/base colors as literal `DynamicResource` brushes (keys verified against the WPF-UI 4.3.0 style dump; `TemplateBinding` is illegal in trigger setters)
- [x] Snapshot restore behind the loading dialog — `SettingsView.Restore_Click` wraps `RestoreAsync` in `Loading.ShowAsync(..., pausePlayback: false)`. `pausePlayback: false` records `_didPausePlayback = false`, so it neither pauses nor later resumes playback
- [x] Tray menu suppressed while busy — no cancellable pre-open event exists on `ContextMenu` (only `Opened`/`Closed`) or WPF.UI `NotifyIcon`, so suppression is at the source: `MenuOnRightClick` off + close an already-open menu. Wired to the app-lifetime `ILoadingDialogService.StateChanged`; `ReplaceTrayIcon` reapplies the current busy state
- [x] App description — short tagline in `Maktaby.csproj` `<Description>` and `AboutView.xaml`; all 6 projects now carry a description


- [x] Full rename Desktop Boxes -> Maktaby — committed (`bb5b2a0`), 278 files, 826 insertions / 826 deletions (a pure 1:1 line rename). `DesktopBoxesUI`->`Maktaby`, `WindowsNative`->`Maktaby.Native`, `DesktopBoxes.WidgetSdk`->`Maktaby.WidgetSdk`, `DesktopLiveWallPaperEngine`->`Maktaby.LiveWallpaper`, `WPFShared`->`Maktaby.Shared`, `WebWidgetsCreator`->`Maktaby.WidgetsCreator`; solution, csproj files, folder names, `AssemblyName`/`RootNamespace`, emitted DLL/exe names, `build.ps1`, `build_publish.ps1`, `installer.iss`, tray tooltip, About, loading dialog. Data folder now `%LOCALAPPDATA%\Maktaby`, logs `%TEMP%\Maktaby`, no migration. Verified: clean build 0W/0E, app starts, both new folders created, 0 ERR/FTL in the log, no residual old identifiers. **Note:** `WPFShared` had to become `Maktaby.Shared`, not `Maktaby.Wpf.Shared` — a `Maktaby.Wpf` scope shadows the WPF-UI `Wpf.Ui.Controls` namespace, so it fails to compile from inside. **Note:** GitHub URLs now point to `ezhassen/Maktaby` (remote renamed).


## OPEN

### Multi-arch / self-contained / Arabic release pipeline (2026-10-14)
- [x] Flavor-aware in-app updater ? `Core/Services/InstallFlavorInfo` (detects lean/full from where `System.Private.CoreLib` loaded, falling back to `includedFrameworks` in the `.runtimeconfig.json`); `UpdateService.SelectInstaller` now matches arch **and** flavor. Verified both branches against the real source in a framework-dependent and a self-contained process.
- [x] `build.ps1 -Runtime win-x64|win-arm64 -Flavor lean|full` ? one publish tree per target (`bin/Publish/<rid>-<flavor>`), `BuildVersion.inc` -> generated `BuildTarget.inc` carrying the whole target, `Assert-SelfContained` (reads the runtimeconfig so a fat-fingered flag cannot ship silently), `runtimes\` trim (measured: 3 files, ~0.5 MB; root copy is the one the apphost loads - verified arch-matched per publish)
- [x] Bilingual `installer.iss` ? `[Languages]` en + `compiler:Languages\Arabic.isl` (official since Inno 6.5.0, already `RightToLeft=yes`), `installer/languages/{English,Arabic}Custom.isl` for the two `{cm:...}` captions built in `[Code]`. Relative `MessagesFile` resolves against `SourceDir` - use `{#MyRepoRoot}`. Script `[CustomMessages]` overrides message files for every language, so it stays empty.
- [x] Architecture gating ? `ArchitecturesAllowed`/`ArchitecturesInstallIn64BitMode` = `x64compatible` / `arm64` from the include. Plain `x64` is deprecated in Inno 6.3+ and means "x64 Windows only".
- [x] All four installers build and are correctly named: x64-lean 14.6 MB, x64-full 63.6 MB, arm64-lean 14.5 MB, arm64-full 57.7 MB. ARM64 publishes verified as **genuine ARM64 PE** (apphost + `WebView2Loader.dll`), not emulation. Full build launched and loaded its own runtime from the app folder.
- [x] Found and fixed a pre-existing update bug: Inno Setup 6 **does** call `InitializeWizard` for `/VERYSILENT`, so every in-app update re-ran `--enable-startup` and switched Windows startup back **on** for users who had turned it off. `IsUpdateRun` + `/MAKTABY-UPDATE` now suppress it (verified: HKCU Run value not written on a simulated update).
- [x] `release.yml` ? `validate` / 4-way `build` matrix (`fail-fast: false`) / `release` jobs; the four targets declared once in `TARGETS_JSON` and consumed by both the matrix and the notes table; exact-path installer lookup + all-four-present gate. `Maktaby-latest-x64-setup.exe` alias removed from all five places it existed.
- [x] `ci.yml` ? added a `build-arm64` job (`dotnet build -r win-arm64`) so an ARM64-only break is caught on a PR, not at tag time.
- [x] Website ? `index.ar.html` (full RTL Arabic), reciprocal `hreflang` + `og:locale` + sitemap alternates, header language switch (plain links, works without JS), `styles.css` converted to logical properties, `[dir="rtl"]` block for the chevron/icons/forced-LTR `code`, and `main.js` rewritten for arch detection (UA-CH, `bitness`-aware) + the four-asset matcher. Verified: identical element ids across both pages, 11 asset-selection unit checks against the shipped functions, HTML well-formed, all local `src`/`href` resolve (the check `pages.yml` runs).
- [ ] **Verify the ARM64 installer end-to-end on real ARM64 hardware** - it has never been launched. WebView2 Evergreen, the D3D11/Vortice wallpaper path and the collectible-ALC plugin compile are the risky parts.
- [ ] **Verify R3 (one `AppId` for x64 + arm64) on an ARM64 machine.** If Inno does NOT collapse the two architectures onto one uninstall entry, ARM64 users get two Add/Remove Programs rows. Measure before deciding whether `AppId` needs an `{#MyArch}` suffix.
- [ ] **winget branch** (`wingetworkflow`, not on `develop`): re-check that `winget/new-manifest.ps1` still finds the installer hash in the new release-notes body (format is unchanged: `<hash>  <name>` per asset, now four lines) and that it emits the **two-installer** shape decided above (x64 + arm64, `-full`): it must pick the asset by arch **and** flavor, not take the first hash line
- [ ] **Arabic OG card** ? `assets/img/social-card.*` still has English text baked in. Author `social-card-ar.svg` and rasterize it (System.Drawing does not shape Arabic reliably - use Inkscape/ImageMagick); until then `index.ar.html` points at the English card.
- [ ] **Self-contained size** ? the full build is 63.6 MB installed / ~237 MB uncompressed. `SatelliteResourceLanguages` would drop ~15 MB of satellite assemblies; needs a decision on whether .NET's own exception text should follow the app language (keep `ar`).
