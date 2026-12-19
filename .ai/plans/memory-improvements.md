---
status: reference
updated: 2026-12-19
read-when: "Working on memory usage, icon or preload retention, hidden widget resources or folder-portal virtualization"
---

# Maktaby - memory improvement backlog

All paths repo-relative. Items are open until checked off with a one-line result. Ranking is an
inspection-based estimate of potential impact, then implementation effort; it is not a measured
profiler ranking. Validate each change against representative workloads before and after.

## OPEN

### 1. LiveWallpaper engine

- [ ] **High potential / Medium/large effort** - Bound duplicate preloaded-video memory across
  monitors. `EngineConfig.PreloadMaxBytes` caps the shared source-byte cache, but
  `VideoRenderer.UpgradeToPreloadedAsync` copies `entry.Bytes` into a separate
  `InMemoryRandomAccessStream` for every monitor/player (`src/Maktaby.LiveWallpaper/Rendering/VideoRenderer.cs`).
  A wallpaper assigned to several monitors can retain the shared bytes plus one full media copy per
  active renderer; the configured cap is not a total media-memory cap. Measure with one large video
  across multiple monitors, then evaluate a shared backing strategy or memory-first preload policy
  while preserving independent player lifetimes and reliable playback.
- [ ] **Baseline context / No change without measurement** - Each active `CompositionSurface` uses
  a 32-bit flip-model swapchain with two buffers at its surface dimensions
  (`src/Maktaby.LiveWallpaper/Rendering/CompositionHost.cs`). That is roughly 15.8 MiB per
  1920x1080 surface or 63.3 MiB per 3840x2160 surface, before driver/decoder allocations. Video and
  image renderers each own a full monitor content surface; do not count this display-sized output as
  a managed leak or reduce resolution/buffer count without validating visual quality and platform
  requirements.

### 2. Virtualize Folder Portal Icons view

- [ ] **High impact / Medium/large effort** - Replace full visual realization in
  `src/Maktaby/Controls/ContainersControls/FolderPortalControl.xaml` (Icons view `WrapPanel`) with
  reliable virtualization or incremental realization. `BoxViewModel.LoadFolderCoreAsync` builds a
  view model for every entry, and the `WrapPanel` realizes every icon; large folders therefore
  retain many WPF elements and icon sources. `VirtualizingIconPanel` already exists but is
  intentionally dormant because measure/scroll/selection/drag behavior is unresolved. Fix and verify
  those behaviors before enabling it; do not simply swap the panel back in.
- [ ] **High impact / Small/medium effort, after virtualization** - Ensure recycled/off-screen icon
  rows release their `FolderItemViewModel.Icon` references and cancel or ignore stale asynchronous
  icon loads. `IconImageService`'s bounded LRU (16 MiB path cache, 512 KiB PIDL cache) is not a
  total icon-memory bound while item view models independently hold strong `ImageSource` references.

### 3. Reclaim heavy resources for long-hidden widgets

- [ ] **High impact when many widgets are hidden / Large effort** - Explore an opt-in or delayed
  teardown policy for hidden Web and native widgets. `WebWidgetControl.Suspend()` uses WebView2
  `TrySuspendAsync`, which pauses rendering but retains the WebView, DOM/JS heap, and browser-side
  state; native widgets are suspended but keep their plugin visual tree/window resources. Releasing
  and recreating those resources could lower retained memory, but must preserve settings/state,
  handle unload/close races, and account for slower show/restore. Keep the current suspend behavior
  as the safe default unless measurements and UX requirements support a policy change.

### 4. Make wallpaper preload retention responsive to memory pressure

- [ ] **Medium impact / Small/medium effort** - Review the 100 MiB default
  `EngineConfig.PreloadMaxBytes` and add an event-driven way to trim unreferenced entries under
  genuine memory pressure. `PreloadedMediaCache` evicts unreferenced entries when a new item needs
  room or the cap is lowered; otherwise unused bytes can remain cached. Account for active renderer
  leases and decoder/stream copies: the cache's raw-byte cap is not a process-memory cap. Preserve
  the existing zero-cap and larger-file streaming behavior, and avoid a polling watchdog.

### 5. Add attribution before changing memory policies

- [ ] **Medium diagnostic value / Small effort** - Extend the existing memory snapshot/Performance
  Monitor diagnostics to report the bounded icon-cache bytes/entries, preload-cache
  bytes/entries/refs, active widget/WebView counts, and video-player pool counts alongside private
  and managed bytes. Existing hooks include `IconImageService.CacheStats()`, `Engine.PreloadCache`,
  and `VideoRenderer.MediaPlayerPool.GetStats()`; use them to distinguish managed retention from
  native/browser/graphics memory before choosing a target.

## Existing safeguards - avoid duplicating

- `IconImageService` already has byte and entry LRU bounds and limits concurrent shell-icon loads.
- Wallpaper media preload is configurable and capped; larger files bypass it. `VideoRenderer`
  clears idle players when leaving video playback and trims monitor affinities.

## Verification

- [ ] Capture comparable before/after measurements for the affected workload (large Folder Portal,
  many hidden widgets, or media playback); record private bytes, managed heap, and relevant
  cache/resource counts. No profiler trace was active during this source review, so the ranking
  above is provisional.
