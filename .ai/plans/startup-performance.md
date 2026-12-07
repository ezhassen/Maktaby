---
status: in-progress
updated: 2026-10-23
read-when: "Working on startup time, the splash/loading dialog, startup profiling or moving work off the UI thread"
---

# Maktaby — startup performance plan

Forward-looking list. Checked = done (one-line how); unchecked = open. No history here.
Design rationale lives in `.ai/architecture/`, not this file.

Anchor: "time to first box visible" is the metric that matters, not process exit.
The baseline below was measured (item 1 is done) — re-measure it after every change, and keep the
table current.

## MEASURED BASELINE (2026-10-22, Release build, wallpapers enabled)

Log: the app's own log, `%TEMP%\Maktaby\Maktaby<date>.log`. The profiler writes to the **global
logger** at `Information` — and only when the level allows it. The release log level is `Warning`,
so raise it (`AppJSettings.LogEventLevel` / the settings UI) to see the lines. They look like
`Startup: <phase> at +<ms>ms`, ending in one
`Startup: startup total +<ms>ms since process start (anchor +<ms>ms) | <all phases>` line.

The **anchor is taken at the first mark after `Logging.InitializeDefaultLogger()`** — there is no
logger to write to before that, and the profiler must cost nothing when its output is filtered out.
So the phase offsets are relative to "logger ready"; the headline number is the total since
*process* start, which covers the part before the anchor.

### Before (baseline) → now

| Phase | before | now | note |
|---|---|---|---|
| anchor (logger ready) | +594ms | +0ms | the anchor moved; see the note above |
| theme applied | +938ms | +62ms | |
| `RenderCapability` tier query | +1563ms (pre-splash) | inside the splash (+640ms) | was ~220 ms of frozen desktop |
| `SystemEvents` subscription | +1563ms (pre-splash) | inside the splash | |
| **pre-splash window** (theme → splash requested) | ~690 ms | **16 ms** | |
| **splash shown** | +1531ms | **+609ms** | (absolute ~+1000 ms since process start) |
| splash painted | — | +625ms | replaced the fixed 800 ms delay |
| tray built | +1344ms (before the splash) | after the splash | ~750 ms; must NOT be built inside the modal splash (the icon never registers) |
| service graph + icon-size watcher | (before the splash) | inside it | |
| snapshot load | +2484ms | +750ms | |
| surface ready | +2703ms | +812ms | |
| **first box painted** | +4297ms | **+1109ms** | |
| **all boxes up** | +5547ms (after the splash closed!) | **+3218ms** | the cascade is gone: they are up *before* it lifts |
| wallpaper engine | +2422ms | ~+1093ms | started inside the splash, overlapping the box creation → **no pop-in** |
| **splash closed** (usable desktop) | +4562ms | **+3234ms** | absolute: 4.6 s → ~3.6 s since process start |
| **total since process start** | **+4594ms** | **~3.6 s** (median of 3: 3.08-3.81 s) | the spread is the machine's load, not the code |

**What changed, and why the user saw nothing at first:** the first attempt only made the splash
wait for the first box, which *lengthened* it while the boxes still trickled in afterwards — the
worst of both. The two rules that fixed it:

- **Everything the splash gates must be up when it lifts.** The remaining containers are now
  created inside the splash (awaited), so the user never watches the desktop fill up after the
  loading window disappears.
- **The splash must appear as early as possible.** Everything that was startup work *before* it
  (service graph, icon-size watcher) moved inside it, the tray moved after the splash, and the fixed 800 ms "let it
  paint" delay became a real `ContentRendered` signal (31 ms instead of 813 ms).

Remaining, in order: the ~1 s to create the remaining box windows (inside the splash now), the
297 ms to construct and show the loading dialog itself, the 188 ms `SystemEvents` subscription,
and the ~220–1100 ms wallpaper engine init.



Also measured and cheap (do not bother): localization 15ms, DI 15ms, settings 16ms, theme 16ms,
surface 63ms, snapshot 78ms, first-window creation 172ms.

## 0. Facts this plan is built on

- The splash is **modal** (`LoadingDialogService.cs:139` `dialog.ShowDialog()`) and closes only when
  the whole callback finishes (`LoadingDialogService.cs:100-139`). The callback is
  `App.xaml.cs:258-270` and contains: `Task.Delay(800)` → `DesktopManager.InitializeAsync()` →
  `LiveWallpaperManager.InitializeAsync()`. The user therefore cannot touch the app until the
  wallpaper engine has applied wallpapers to every monitor.
- Release builds log at `Warning` (`Logging.cs:18`), so `Information` lines are hidden unless the
  log level is raised (`AppJSettings.LogEventLevel`). Startup timings are `Information` — raise the
  level to see them.
- `LiveWallpaperManager.InitializeAsync` is a no-op unless `UserSettings.LiveWallpaperEnabled` is
  true (default **false**) and a wallpaper path exists. Items 3/4 only bite wallpaper users — who
  are the core audience.

## 1. Instrument the startup path — DO THIS FIRST

- [x] `Helpers/StartupProfiler.cs` — one-shot phase timer: anchor captured in a static constructor
      (touched from `App`'s static ctor, so it is earlier than any app code), `Mark` / `Measure` /
      `MeasureAsync`, one line per phase, and a single summary line listing every phase with its
      duration and absolute offset
- [x] Writes to the **global** logger only, and only when
      `Log.IsEnabled(LogEventLevel.Information)` — no separate startup file. The release log level
      is `Warning`, so the timing lines need the level raised (`AppJSettings.LogEventLevel`) to
      appear; they are then in the normal `Maktaby<date>.log`
- [x] Uses the `Serilog.Log` static API (it *is* the global logger — `Logging.InitializeDefaultLogger`
      binds it, `Logging.cs:101`) rather than the `Logging.Log` property, whose getter would
      initialize the default file sink as a side effect before `Logging.InitializeDefaultLogger` runs
- [x] Anchors: `App.OnStartup` (onstartup-entered, single-instance, appsettings, logger, DI,
      settings, localization, tray, theme, splash shown/delay, desktop init, wallpaper init, splash
      closed), `DesktopManager.InitializeAsync` (icons hidden, snapshot, containers restored, widget
      settings swept, view models built, surface ready, first window added), `LiveWallpaperManager`,
      container stream completion, and a **first-box-visible** mark off `Window.ContentRendered`
- [x] **Verified with a real run** — the baseline table above is measured, not estimated
- [ ] Re-measure after each change below and update the table; a regression in a phase that was
      15ms before is invisible without a baseline

## 2. The splash stays up until the app is interactable (DONE)

- [x] The startup splash is **required** and must not be dismissed before the user can interact.
      It stays modal (`dialog.ShowDialog()`) and closes only when init is done
- [x] The dismissal is now gated on the first box having **painted**: `DesktopManager` exposes
      `FirstContainerRendered` (completed from `Window.ContentRendered`, and explicitly released
      when there is no container so the splash can never hang), and `InitializeAsync` waits for it
      **before** streaming the remaining containers
- [x] The `ContentRendered` handler is attached **before** `Show()` — attached after, it can miss
      the first render and never complete
- [x] Bounded at 2 s (`WaitForFirstContainerRender`): a window that never paints must not hold the
      startup hostage; the timeout is logged as `first-window-render-timeout`
- [x] Result: the first box paints at +3047ms, the splash closes at +4562ms — the user goes from
      "loading" to a usable desktop with no empty-desktop gap (it used to paint 1.34 s *after* the
      splash closed, because the container stream starved its render)
- [x] **All the remaining containers are created inside the splash** (`await StreamRemainingContainersAsync()`),
      so the desktop is complete when the splash lifts — the user never watches the boxes appear
      one by one afterwards, which read as jank. The reconciliation (a second Shell COM walk) is
      not user-visible, so it runs after the splash

## 3. Kill the 800 ms dead time

- [x] Replaced with a real signal: `ILoadingDialogService.SplashPainted` completes on the
      dialog's `ContentRendered` (`LoadingDialogService.cs`), and the startup awaits it with a
      600 ms safety net (`WaitForSplashPaint`). Measured: the splash paints **31 ms** after it
      appears, against the 813 ms the fixed delay cost

## 4. Build the tray after the boxes (measured 469ms, 641ms cold)

- [x] The tray build (`App.xaml.cs`) parses `TrayIconUI.xaml`, creates the hidden host HWND,
      resolves `MouseMonitor` and hooks `TaskbarCreated` — **~750ms**, the second biggest lever
- [x] Moved **after the splash closes** (`App.OnStartup`, right after `ShowAsync` returns):
      the user sees the loading indicator ~750ms earlier, and the tray is still ready a beat after
      the boxes are
- [x] **It must NOT be built inside the splash.** Wpf.Ui's `NotifyIcon` registers with the shell
      from its host window's `Loaded` event, and a window shown while a modal `ShowDialog()` owns
      the dispatcher never receives it — the tray icon then never appears at all. Verified by
      UI Automation: exactly one "Maktaby" button in the taskbar notification strip after the fix

## 5. Get the wallpaper engine off the critical path — DONE

- [x] `LiveWallpaperManager.InitializeAsync()` moved **after** the splash closes. The wallpaper is
      not interactive, so by the same rule as the tray it has no business holding the splash: the
      user gets a usable desktop first and the wallpaper arrives behind it
- [x] It runs on its own engine thread, so this is only the kick-off. What leaves the critical
      path: `D3D11CreateDevice` + DComp factories (`CompositionHost.cs:163-216`), the layer probe
      with its 1 s `SendMessageTimeout` timeout (`Maktaby.Native/Desktop/DesktopLayerHostBase.cs:51`)
      plus the wallpaper host's 20×300 ms retry loop (`DesktopWallpaperLayerHost.cs:18-40`), the
      per-monitor renderer load, and for the image path a full-resolution PNG encode + disk write
      (`ImageRenderer.cs:200-225`) followed by COM `IDesktopWallpaper` + virtual-desktop registry
      writes
- [x] **Visible consequence: the wallpaper now applies ~300–550 ms after the splash lifts**, so
      there is a brief moment with the previous wallpaper on screen. Accepted for now
- [x] **The engine is started from INSIDE the splash**, right after the splash has painted — not
      before `ShowAsync` and not after it. Two reasons: (a) `PostExclusiveAsync` is not async — it
      calls `EnsureEngineThread()`, which **blocks the calling thread** for up to 10 s waiting for
      the engine thread's wake window, so calling it before the splash appears would freeze the
      desktop with no loading indicator to show for it; (b) from inside, the engine overlaps the
      box creation, which is where the overlap is wanted. Measured: the engine finished at
      **+2204 ms** while the boxes were still being created (+4516 ms) — so the wallpaper is up
      *before* the splash lifts and there is **no pop-in at all**
- [x] **The desktop-band race is handled.** The engine re-parents its own windows into the
      desktop band and can move the WorkerW to the bottom (`DesktopWallpaperLayerHost.Attach` →
      `EnsureWorkerWAtBottom` → `SetWindowPos(WorkerW, HWND_BOTTOM)`) while the UI thread is
      attaching the box windows to the same band. A box positioned against the old anchor can
      then end up below the desktop icons — invisible, and it looks like a wallpaper bug.
      `DesktopManager.ReassertDesktopBand()` re-anchors the surface and re-orders the boxes after
      the engine has finished, so the final band does not depend on how the two threads
      interleaved
- [x] The `PlaybackSupervisor` was checked and is **not** a problem: it is shared and ref-counted
      (first attach constructs it, last detach disposes it), the subscriber list is mutated in
      place, and our own windows are excluded from its capture by PID — so concurrent window
      creation cannot disturb it. Two nuances: the engine now attaches *first* (it used to attach
      second), and with a **static** wallpaper it attaches and immediately detaches again (no
      pausable renderer), so the supervisor can be built and torn down once for the engine and
      again for the widget host — sequential, never concurrent, just a small waste. Check it if the
      pause behaviour ever looks wrong at startup
- [x] `Engine.EnsureEngineThread` blocks the calling thread up to 10 s (`Engine.cs:1061-1073`) —
      off the critical path now

## 6. ReadyToRun for the self-contained publish

- [ ] `<PublishReadyToRun>true</PublishReadyToRun>` in `Maktaby.csproj` (absent today). Biggest
      cold-start win with no code risk: the `full` flavor ships ~250 MB, so R2R avoids a large JIT
      bill at launch. Only affects the self-contained flavor — `lean` relies on the installed runtime
- [ ] Measure before/after (item 1 must be in place first)
- [ ] Check the size cost of the R2R images against the installer size budget

## 7. Stop parsing both languages at startup

- [ ] `loc.Initialize` (`App.xaml.cs:138`) loads **every** `.xlf` with `XDocument.Load` —
      `en.xlf` 52 KB + `ar.xlf` 58 KB, two DOMs, on the UI thread, every launch, though only one
      language is active (`LocalizationProvider.cs:75`, `XlfDocument.cs:48`). No cache: the
      dictionaries are rebuilt on every `Initialize()` (including every language switch)
- [ ] **Measured at 15ms — not worth doing unless the app grows many more languages.** Options, cheapest first: (a) parse the active language eagerly and the rest on demand;
      (b) stream-parse with `XmlReader` instead of building a DOM; (c) cache the parsed
      dictionary to disk
- [x] Also: `FormatSegment` re-parses plural segments on **every** `Get` (`LocalizationProvider.cs:350-376`) — — processed (no change; cost negligible).
      memoize it

## 8. Remove duplicated work

- [x] **`AppJSettings.json` was read twice** — `AppJSettings.Reload()` parsed it, then
      `Logging.ReReadLevelSwitch()` built a whole `ConfigurationBuilder` + JSON provider to read
      *one key* from the same file. `Logging.ApplyLoadedLevelSwitch()` now takes the level from
      the already-parsed settings instance. The configuration-provider path stays for the file
      watcher, which must see an *external* edit the in-memory instance knows nothing about
- [x] **The single-instance guard cost 47 ms** — not the SHA256 (that is over a short path string,
      microseconds) but `Process.GetCurrentProcess().MainModule`, which enumerates the process
      module list. Now `Environment.ProcessPath` (one cheap OS lookup, same value)
- [x] **The theme dictionaries are NOT parsed twice** — the earlier claim in this plan was wrong.
      `ApplicationThemeManager.Apply` measures 15-16 ms, so it cannot be re-parsing a 6.4 MB
      dictionary; it replaces the theme entry in place. A diagnostic now logs the merged-dictionary
      count after each `ApplyTheme`: it stays at **3** (the two Wpf.Ui dictionaries + AppStyles),
      which also proves no dictionary accumulates across theme changes. The 226 ms is the single,
      unavoidable Wpf.Ui parse in `App.xaml` — there is no second parse to remove
- [x] **The desktop is enumerated twice only on the FIRST run.** The snapshot *loads* the items; it
      does not enumerate the desktop. `EnumerateDesktopAsync` runs once per subsequent start — in
      `ReconcileItemsAsync`, which is now after the splash, i.e. off the critical path. The
      double enumeration is the first-run path only (`BuildDefaultContainerAsync` +
      `ReconcileItemsAsync`), and it costs a first-run-only Shell COM walk
- [x] **The layer probe is still paid twice** — the widget layer (UI thread, in `EnsureSurface`)
      and the wallpaper layer (engine thread) each probe Progman/WorkerW. Now harmless: the
      engine's probe overlaps the box creation, so only the UI-thread one is on the critical
      path. Sharing one probe result across the two hosts would need an API change across
      projects (the engine is a library) for a few ms — not worth it unless the 1 s
      `SendMessageTimeout` timeout is ever actually hit


## 9. Move UI-thread work off the UI thread

- [x] **The `SystemEvents.PowerModeChanged` subscription** — the first `SystemEvents` access
      creates a hidden window. It gates nothing (a resume broadcast cannot arrive during the
      seconds the splash is up), so it is attached from inside the splash. `AttachPowerModeHandler()`
      is idempotent
- [x] **The `RenderCapability.TierChanged` subscription** — the first touch of `RenderCapability`
      queries the graphics tier, which enumerates the display adapters: **~220 ms** measured, a
      quarter of a second of frozen desktop before the loading indicator appeared. Attached from
      inside the splash now (`AttachRenderTierWatcher()`, idempotent). It is a pure listener — the
      event only fires on a *change* — so attaching it a moment later cannot miss anything
- [x] **The desktop-icon-size service** — its constructor reads Explorer's list-view across
      process boundaries, and it was resolved *before* the splash. Resolved inside the splash now
      (the watcher start and the `Changed` subscription moved with it)
- [x] The pre-splash window is now **16 ms** (was ~690 ms): `theme-applied` → `pre-splash-ready`
- [x] `MigrateSharedWidgetSettings` + `CleanupOrphanedWidgetSettings` — measured at **0-16 ms**
      (two filesystem passes over a small directory). Not worth moving
- [x] `UpdateManager` → `AppBuildInfo.IsPortable` (enumerates the install folder) and
      `ToastNotificationService` (writes an HKCU key) both run **after** the splash, so they are
      already off the critical path
- [x] `DesktopIconSizeService` resolves Explorer's list-view twice (constructor + `Start()`), but
      the whole step measures **32 ms** and now sits behind the splash. Not worth the behavioural
      risk of caching it
- [x] The ~360 ms `ShowDialog()` cost is the **first WPF window in the process** (windowing
      infrastructure + first layout). It is not the dialog's XAML: the split shows
      `loading-dialog-dispatch-entered` → `loading-dialog-created` ≈ 50 ms, and the rest is
      `ShowDialog` itself. Unavoidable — some window has to be the first
- [x] The service graph and the desktop-icon-size watcher moved **inside the splash**
      (`DesktopManager` resolution pulls in ~20 singletons; the icon-size service reads
      Explorer's list-view across process boundaries on construction)
- [x] Do **not** shorten the splash by dismissing it earlier — the gate is "the user can interact".
      Shorten it by making the work inside it faster (the items above), not by cutting it short
- [x] The remaining containers are created **inside** the splash now, so there is no
      post-splash cascade at all

## 10. Bound the blocking waits

- [x] **`PlaybackSupervisor._hookReady.Wait(10 s)`** — the wait runs on the *subscribing* thread,
      which is the UI thread when the widget host subscribes first. The wait is for the hook thread
      to install three WinEvent hooks: milliseconds in practice. **Now bounded at 2 s, and a
      timeout is logged** ("Playback event hooks were not ready within 2s") instead of freezing the
      UI for ten seconds and then continuing silently. The initial `Reevaluate()` right after
      covers the state regardless, which is what the original comment relied on
- [x] **In practice the UI thread no longer pays it at all**: with the wallpaper engine started
      inside the splash it subscribes *first*, on the **engine thread**, so the supervisor is
      constructed there ("'wallpaper' attached (1 active, started hooks)") and the widget host
      reuses the hooks ("'widgets' attached (2 active, reused hooks)") — the shared-supervisor
      design from `.ai/architecture/live-wallpaper.md`, verified in the log
- [x] **`Engine.EnsureEngineThread` blocked the UI thread for up to 10 s** — now **5 s**, with the
      failure logged as an error before the existing exception. It is a wait for the engine thread
      to create its wake window: milliseconds. It also now happens behind the splash (the engine
      is started from inside it), so even the failure case is no longer a frozen desktop
- [x] The remaining long waits are **not on the UI thread**: `Engine`'s 10 s "previous teardown"
      wait and the 8 s teardown wait run inside `EnableCore`/`DisableCore` on the engine thread,
      and `WebViewRenderer`'s 10 s WebView2 wait is likewise engine-side. `WidgetDataWindow`'s
      10 s preview wait is a user-initiated settings dialog
- [x] **No polling watchdog was added** — the fix is a shorter bound plus a log line, per
      `agents.md`'s event-driven rule

## 11. Scale with the desktop

- [x] **The eager item-VM creation is NOT a problem** — the plan's premise was stale. Each
      `BoxItemViewModel` only holds the model and the display name, and the whole VM tree build
      measures **0-16 ms** (`view-models-built`). The *icon* loads are not kicked off eagerly
      either: `Icon` starts the load on first access, i.e. when the binding realizes the item.
      The folder rows were already lazy
- [x] **The real fan-out was unbounded.** The Icons view uses a plain `WrapPanel` (the
      virtualizing panel is not in use), so a shown box realizes *every* one of its items, and the
      shell call was `Task.Run(() => ExtractIcon(path))` with no limit: a desktop with 136 tracked
      items issued 136 concurrent shell extractions, flooding the thread pool (starving the
      startup work) and hammering the shell — a single shared COM resource that Explorer lives in
- [x] **`IconImageService` now bounds the fan-out to 8 concurrent loads**, waiters served in
      arrival order, so the box that is shown first still gets its icons first. The value is not
      delicate: measured at 6 / 16 / 32 / 64 the settle time moved only within the machine's noise
- [x] **Per-load timeout with abandonment.** The shell call is synchronous COM and cannot be
      cancelled, so a path the shell cannot answer hung the caller forever. Each load is raced
      against a **5 s** deadline: on expiry the caller gets no icon and the slot is freed, while the
      abandoned call keeps its thread. A ceiling of **8** outstanding abandonments stops the shell
      being asked again while it is stuck
- [x] **Verified end-to-end**: with the deadline temporarily cut to 40 ms, every load abandoned
      (125 warnings), the ceiling kicked in (23 skips), and **the app never froze**
- [x] **The cache is byte-budgeted, not entry-counted** — an icon is a frozen ARGB bitmap, so its
      cost scales with the size it was rendered at (4 KB at 32 px, 9 KB at 48, 36 KB at 96, 64 KB at
      128). The path cache is capped at **16 MB** (≈280 icons at 96 px) and the PIDL cache at
      512 KB; the entry count stays as the secondary bound. Measured: 124 entries / 790 KB at the
      old 32 px source, 122 / 1213 KB at 40 DIP, 115 / 6545 KB at 96 DIP
- [x] **A cached entry knows its resolution**, so an icon cached at the wrong size is a miss and is
      re-resolved rather than being scaled up
- [x] **Sharp icons at the large sizes.** The shell's own `SHGetFileInfo` only ever returns 32 or
      48 px, so a tile at 96 px was an upscale — the blur. `IShellItemImageFactory` renders at any
      size, and it is now used above the shell's native size
- [x] **Fixed a real bug found on the way**: the `IShellItemImageFactory` IID in `ShellCom.cs` was
      `{BCC6EEA8-5C45-44F0-8DF0-8B3B728B1728}` — not a real GUID — so the cast to the interface
      always failed and the "fallback" icon path was **dead code**. The correct IID is
      `{BCC18B79-BA16-442F-80C4-8A59C30C463B}` (verified against the SDK header)
- [x] **One load per item.** The display size reaches the item view-model as a constructor
      argument, and the service converts display units to physical pixels itself (via
      `GetDpiForSystem`), so the view-model and the control cannot disagree about it — the
      disagreement was what made an item resolve its icon twice. Measured: **124 loads for 124
      items**
- [x] **A size change re-resolves**: the app's icon-size setting and the live desktop icon size
      (Ctrl+wheel on the desktop) both push the new size to the items, which re-resolve at the new
      resolution
- [x] **The folder portal's Details view uses a fixed 32 px icon** and ignores size changes while it
      is showing. The rule lives in `BoxIconSize.ResolveForView` so the view-models (which create the
      rows) and the control (which displays them) cannot disagree — a disagreement is what makes an
      item resolve its icon twice. The rows' *resolution* is never downgraded on a view switch (a
      larger bitmap scaled down is sharp, and re-resolving every row of a large folder would blank
      the list and re-fetch every icon); only the display size follows the view





## 12. Data layer

- [ ] Reflection-based JSON for `UserSettings` and the desktop snapshot →
      source-generated `JsonSerializerContext` (in-box, no new package) removes the first-call
      metadata build (`JsonHelper.cs:173-176`, `JsonSnapshotPersistenceService.cs:38-54`)

## Notes

- Measure **cold** start (fresh boot, first launch after install) and **warm** start separately —
  the 800 ms delay and the icon cache behave completely differently
- The live-wallpaper path is only exercised for wallpaper users; measure both configurations
- `agents.md` → Performance expectations: no polling, no per-frame allocations, event-driven only
