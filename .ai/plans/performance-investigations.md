---
status: reference
updated: 2026-12-19
read-when: "Picking up open performance follow-ups: marquee selection, snapshot save cleanup, perf monitor, icon cache budget or publish size"
---

# Open performance follow-ups

Only unresolved items from the earlier I/O, CPU, memory and publish-size investigation. Completed
and rejected findings were removed; re-measure before acting on any unmeasured item.

## Marquee selection: O(n^2) only matters for very large Boxes [measured]

`BoxControl.xaml.cs` iterates `box.Items` with `box.Items.IndexOf(it)` inside, then resolves
`ContainerFromIndex` + `TransformToAncestor` per item; `_editing => box.Items.Any(...)` is read per
mouse event.

Measured for the `IndexOf` part only (per mouse-move): 100 items 9.5 us (0.6 ms/s at 60 Hz),
300 items 100 us (6 ms/s), 1,000 items 716 us (43 ms/s), 2,000 items 1,201 us (72 ms/s). Only boxes
with 1,000+ items feel it; normal boxes are below the noise floor.

**Open fix:** use an index `for` loop, cache item containers at gesture start, and cache the
`Any`-based `_editing` flag. Low priority; fold into a cleanup pass.

## Snapshot save cleanup [measured]

A real snapshot save (11 containers / 138 items / 67 KB) takes about 2.1 ms. Measured variants:
`WriteIndented` + `WriteThrough` + `Flush(true)` = 2.06 ms / 66 KB; indented without `WriteThrough`
= 1.44 ms; non-indented without `WriteThrough` = 1.06 ms / 35.5 KB.

**Open cleanup:** coalesce overlapping `SaveAsyncFireAndForget` calls into a single-flight save;
consider dropping indentation and `WriteThrough`. Not urgent; the file is machine-read only.

## Perf monitor reflection and process enumeration [unmeasured]

`PerformanceMonitorViewModel` resolves `_widgetControl` via reflection on every 1 Hz tick and builds
a full process-parent map plus `Process.GetProcessesByName("msedgewebview2")`. Window-open only and
disposed with the window.

**Open cleanup:** cache the `FieldInfo` as a static readonly and reuse the parent map within a tick.

## Icon cache budget may thrash at large icon sizes [unmeasured]

`IconImageService` caps the path cache at 16 MB and keeps one resolution per path. A 96 px frozen
icon is about 36 KB, a 128 px one about 64 KB, so the cap is about 440 / 250 icons: a large-icon Box
with more items evicts while scrolling. Confirm with `CacheStats()` (startup logs entry count and
bytes) while scrolling a large-icon Box; flat entries with rising shell loads means thrash.

**Possible fix:** scale the byte budget with the configured tile size.

## Micro items [unmeasured, low priority]

- `Converters/AdaptiveTileSizeConverter.cs`: `double.TryParse(parameter.ToString())` per tile.
- `WPFServices/IconImageService.cs`: `GetDpiForSystem()` P/Invoke and a `new[] { 16, 24, 32, 48 }`
  allocation per request.
- `Core/Services/LocalizationProvider.cs`: plural template re-split per `Get`.
- `Maktaby.LiveWallpaper/Rendering/VideoRenderer.cs`: `ClearBlack()` before every full-surface copy.
- `Views/AppWindows/LogViewerWindow.xaml.cs`: log-file list re-enumerated per 1 Hz tail tick.

## Publish / installer size

### ReadyToRun for the `full` flavor

Enable `<PublishReadyToRun>true</PublishReadyToRun>` for `full` only, A/B cold-start time over about
five launches, and compare installer size. Measured cost: +61 MB publish tree (212 -> 273 MB).

### Single-file + compression (blocked)

Single-file + compression measured a 212 -> 90 MB tree, but runtime compilation of user widgets is
blocked by `NativeWidgetCompiler.cs` using `typeof(INativeWidget).Assembly.Location`, which is empty
in a single-file bundle. Fix the SDK reference to come from the bundle/app directory first, then
verify runtime user-widget compilation, wallpaper and gallery flows. Expect slower first launch from
bundle decompression.

### Trimming (blocked)

`PublishTrimmed=true` with WPF fails with `NETSDK1168`. The only viable route is an out-of-band
ILLink pass on `Microsoft.Windows.SDK.NET.dll` with a root descriptor for the WinRT types used;
medium-high risk because trimmed WinRT projections fail at call time.

### Publish-tree tidiness

`-p:DebugType=none` drops about 0.6 MB of app/plugin PDBs and
`-p:AllowedReferenceRelatedFileExtensions=none` drops about 1.2 MB of WebView2 XML docs. Do not
enable `InvariantGlobalization` (Arabic digits/plurals) or `UseSystemResourceKeys` (diagnostics rely
on framework exception text). Roslyn (~9.8 MB) is a deliberate runtime-compilation dependency.
