---
status: active
updated: 2026-12-19
read-when: "Working on the live-wallpaper engine, its desktop layer, renderers, or playback pause supervision"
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

## Related

- Native widgets: [`native-widgets.md`](native-widgets.md)
- Overview: [`overview.md`](overview.md)
- Open performance work: [`../plans/performance-investigations.md`](../plans/performance-investigations.md)
