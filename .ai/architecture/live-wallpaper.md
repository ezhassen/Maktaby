---
status: active
updated: 2026-12-07
read-when: "Working on the live-wallpaper engine, its desktop layer, renderers, playback pause supervision, or post-resume memory behavior"
---

# Live wallpaper

`Maktaby.LiveWallpaper` renders images, animated GIFs, videos and web pages behind the desktop
icons. It is a library used by `Maktaby`; `LiveWallpaperManager` in the app owns its lifecycle and
the tray/settings entry points, and the engine runs on its own thread.

## Desktop layer

- The engine re-parents its windows into the desktop band through
  `DesktopWallpaperLayerHost` (`Desktop/DesktopLayerHostBase.cs` in `Maktaby.Native`), which sits
  **below** the icons. The app's own surface (`DesktopWidgetLayerHost`) sits above them; the two
  hosts probe the same `Progman`/`WorkerW` structure.
- `DesktopWallpaperLayerHost.Attach` can move the `WorkerW` to the bottom
  (`EnsureWorkerWAtBottom`). The desktop app handles that race after startup with
  `DesktopManager.ReassertDesktopBand()`, which re-anchors the surface and re-orders the boxes, so
  the final band does not depend on how the two threads interleaved.
- Renderers: `ImageRenderer`, `VideoRenderer`, `WebViewRenderer`, composed by
  `CompositionHost` (Direct3D11 + DirectComposition swapchains).

## Shared pause supervision (auto-pause)

`Maktaby.Native/Playback/PauseSupervision.cs` owns **one** process-wide `PlaybackSupervisor`.
Both hosts subscribe to it instead of each newsing their own (they used to: the engine's
`EnsurePlayback` and `DesktopManager.StartWidgetAutoPause` each built a supervisor, so every
WinEvent was delivered twice and every evaluation walked all top-level windows twice).

- `PauseSubscription` = one host's registration: its own
  `Policy`/`Monitors`/`ExtraExcludedWindowClasses`/`OnTransition`, plus its own `SessionLocked`,
  `DisplayOff`, `Suspend`/`Resume`, applied `State` and QUNS `LastInputs`. Dispose to detach.
- `PauseSupervision.Shared.Subscribe(sub)` returns the subscription; the first attach constructs
  the supervisor, the last detach disposes it. Attach/detach logs
  `"Pause supervision: '{Host}' attached (N active, started hooks|reused hooks)"` — that line is
  the way to see the enable/disable condition in a log.
- The hosts deliberately keep **separate persisted policies** (`EngineConfig.Pause` vs
  `UserSettings.PauseWidgetsOn*`), so the merge shares the *capture*, never the policy: one
  `EnumWindows` + one system-flag read feeds N cheap in-memory `PauseDecision` passes. Do not
  "simplify" this into one merged policy — that silently breaks the asymmetric setting.
- The subscriber list is mutated in place, never rebuilt. A rebuild would re-install the hook set
  and start every attached host from empty state, re-firing transitions it already reported.
  Per-subscriber state lives on the subscription so hosts already attached are untouched when one
  joins or leaves.
- Exclusion sets are unioned across subscribers: safe, because an exclusion only ever removes a
  window from consideration and each host's own windows are already excluded by PID.
- `Suspend` is per-subscription, not supervisor-wide. The engine's user pause must not stop the
  widget host's supervision. If every subscriber is suspended the whole evaluation — the window
  capture included — is skipped.
- `extraExcludedWindowClasses` is effectively vestigial for both hosts: the engine is a library
  inside `Maktaby`, so its `WallpaperWindow` already dies at the `pid == OwnPid` filter, and the
  widget host passes `null`.
- Enable conditions: the engine attaches from `UpdatePauseSupervision` (enabled AND a renderer
  that can pause — video/web/animated GIF); the desktop app attaches from
  `DesktopManager.UpdateWidgetAutoPause` (not `IsDisabled` AND at least one Box marked visible in
  the model). The widget side is driven from `AddWindow`/`RemoveWindow` (every membership-changing
  path), not only from Show/HideContainer, and reads the **model's** `IsVisible` rather than
  `Window.IsVisible` so it never races Show/Close ordering.
- **Batched window changes must opt out per call and re-evaluate once at the end.**
  `AddWindow`/`RemoveWindow`/`CloseAll` all take `bool updateWidgetAutoPause = true`. A loop over N
  containers must pass `updateWidgetAutoPause: false` on every call and let the batch's single
  trailing `UpdateWidgetAutoPause()` do the work — otherwise a 50-box startup re-resolves the
  monitor/supervision condition 50 times instead of once. The defaults stay `true` so unbatched
  callers cannot silently forget. Current batched sites: `StreamRemainingContainersAsync` (startup
  streaming), `CloseAll` inside `ResetAsync`, `RestoreAsync` and `RestoreBundleAsync` — all three of
  the latter re-enter `InitializeAsync`, which re-evaluates via the stream's `finally`. Note
  `CloseAll` disposes `_widgetPause` unconditionally before its own trailing update, so a batch
  always detaches; the trailing update only re-subscribes if Boxes remain. A forgotten flag shows
  up as a **stale ref-count** (a hook thread that never appears, or never goes away) — no crash, so
  it can sit unnoticed until someone reads the `"Pause supervision: ..."` log lines.
- Anything scheduled as a callback that runs async work must be typed `Func<Task>`, not `Action` —
  an `Action` turns an async lambda into `async void`, whose exceptions escape the surrounding
  `try/catch`/`finally` and land on the dispatcher. `StreamRemainingContainersAsync` is typed this
  way for exactly that reason.

## Known issues

### Post-sleep/hibernate native video-memory leak (measured 2026-09-20, mitigated not curable)

Private bytes climb to 1–3 GB after resume. Dump + ETL diagnosis: destroying an active frame-server
`MediaPlayer` orphans ~32 MB/monitor of Intel GPU driver video memory (`d3d9 → igd9trinity64 →
dxgkrnl`, write-combined private mappings, ~6 MB/s in the post-resume state). Managed teardown is
complete when this happens (zero renderers/players/D3D wrappers left, threads reaped) — the strands
are purely native and only a driver reset reclaims them, so **every full video-pipeline destroy has
a permanent ~32 MB/monitor cost**.

Consequences, all in `Maktaby.LiveWallpaper/Engine.cs` unless noted:

- Transient notifications (display change, TaskbarCreated, unlock) must NEVER run an immediate
  `ReapplyAll` — they go through `OnTopologyMightHaveChanged` (cheap re-glue) + the settled pass,
  which rebuilds only on real topology disagreement; `ReapplyAll` is reserved for genuine
  layer/device loss.
- Resume arms a 10 s settle (`ResumeSettleDelay`) plus one recycle gated on actually-elevated private
  bytes (900 MB absolute / +350 MB growth, once per resume + 30 min cooldown —
  `EvaluatePostResumeRecycle`); unlock must not shorten a pending resume settle (`OnSessionUnlocked`).
- Do not add polling memory watchdogs (event-driven checks only, per the Performance expectations in
  `AGENTS.md`).

Related fixes shipped with it: `VideoRenderer` preload never worked until
`DataWriter.DetachStream()` was added before disposal (undisposed writer closed the stream →
`Seek(0)` ODE, silently swallowed → disk streaming forever); preload outcome is logged per upgrade
(`HIT` / `MISS + filled` / `unavailable`, `VideoRenderer` + GIF path in `ImageRenderer`), and tray
actions log in `LiveWallpaperManager` so manual toggles are attributable.

`VirtualDesktopWallpaper` can only scope orphan `Desktops\{guid}` keys via the `VirtualDesktopIDs`
value — absent on some builds (then it falls back to all subkeys, hence `Saved 155…` log lines);
`SetAll`/`Restore` are diff-before-write so steady state costs reads only.

If private bytes keep climbing with no `Settled topology disagrees` / recycle lines in the log, the
stranding is happening on live pipelines (driver state) — widen the recycle window, do not add more
rebuilds.

## Related

- Native widget memory behavior: [`native-widgets.md`](native-widgets.md)
- Overview: [`overview.md`](overview.md)
- Performance measurements: [`../plans/performance-investigations.md`](../plans/performance-investigations.md)
