---
status: reference
updated: 2026-10-29
read-when: "Investigating startup, icon, folder-portal, snapshot or build-size performance, or checking whether an optimization was already measured"
---

# Maktaby — performance investigation (I/O, CPU, memory) + self-contained build size

Date: 2026-10-29 (revision 3 — measured; §1.1 and §1.4 implemented) · Branch: `develop`

Revision 2 replaced the arithmetic in revision 1 with measurements; revision 3 adds the measured fix
for §1.4. Where a measurement contradicted the earlier ranking, the item was demoted or removed and the
retraction is written down (§2) rather than quietly edited away. Two product changes are now in the tree
(§1.1, §1.4), each with a before/after number; everything else below is still read-only analysis.

## How this was produced

1. Mapped the solution (7 projects), the publish path (`build.ps1`, `installer.iss`,
   `Directory.Build.props`, `Maktaby.csproj`, `Maktaby.WidgetPrebuild`) and the hot paths.
2. Read the app's own runtime logs in `%TEMP%\Maktaby` (7 launches on 2026-10-28) for startup, icon-load
   and cache figures.
3. Built a throwaway harness **outside the repo** (`%TEMP%\mkperf`, deleted afterwards) that measures the
   exact BCL/WPF/Serilog operations the product code performs, and that references the real
   `Maktaby.dll` (from a *copy* of `bin/Publish/win-x64-lean`) to exercise
   `JsonSnapshotPersistenceService` and `BoxJsonConverter` on the real 67 KB snapshot. The synthetic
   folder it created (20 001 entries + 2 000 hidden) was deleted by the harness.
4. Measured four publish configurations to `/tmp`; temp trees removed.

Machine: 20 logical cores, Windows 10.0.26300, .NET 10.0.13, NTFS with Defender real-time scanning on.
**Per-syscall latency is dominated by the virus filter here (~63 µs per metadata call), so treat the
absolute milliseconds as "this machine, with an AV filter" and the *ratios* as the portable claim.**

Tags: **[measured]** (a number below, from the harness or the app's log), **[inferred]** (read from
code, not timed), **[suspected]** (plausible, still unmeasured).

---

# 1. Ranked findings

## 1.1 Folder portal per-refresh metadata — **FIXED and measured** (1.6–2.2 s → 73 ms on 20 502 rows)

**Status: implemented** (`BoxViewModel.LoadFolderCoreAsync` + `FolderItemViewModel`, 2026-10-29). Before/after,
measured through the real `BoxViewModel.RefreshFolderAsync()` on a 20 502-row folder (worktree build of HEAD
vs the working tree; both runs repeated, order reversed the second time):

| | before (HEAD) | after |
|---|---|---|
| refresh median (4 timed refreshes) | **1 632 ms** (run 2: 2 151 ms) | **74.2 ms** (run 2: 73.1 ms) |
| refresh min / max | 1 529 / 1 824 ms | 47.4 / 82.6 ms |
| sort by size (`ApplyFolderSort`, still the old loop at the time) | **1 169 ms** (run 2: 1 196 ms) | **401 ms** (run 2: 431 ms) |

≈**22–29× faster per refresh**. The 400 ms of sort left over here was the O(n²) `IndexOf`+`Move` loop —
that is §1.4, and it has since been fixed too (same sort now **6–8 ms**).

Behavioural checks run headlessly against the same public path (all passed, before **and** after): row count
matches an independently computed expectation (hidden/system filtering per the Explorer policy), `FileSize`
and `ModifiedTime` equal the on-disk values exactly, directory rows report `IsDirectory`/0/empty size text,
the hidden-file policy is honoured, a row instance is reused across refreshes **and** its size text updates,
the single-row watcher refresh updates size, a missing folder yields an empty view without throwing, and the
size sort produces a non-decreasing order. The only API the old build lacked is the new
`RefreshMetadata()` (that check was reflected and reported as skipped on the baseline).

What changed (2 files): `LoadFolderCoreAsync` enumerates once with
`new DirectoryInfo(folder).GetFileSystemInfos()` and passes attributes/size/mtime into the row;
`ExplorerVisibility` reads the two Explorer values once per load; `ApplyFolderItems` adopts the fresh
metadata on a reused row (`ApplyMetadata`); `TouchSingleItem` calls `RefreshMetadata()` for the
`Changed` event; `TryAddSingleItem` builds the row from one `FileInfo`.

The rest of this section is the original finding and its attribution, kept as the rationale.

### Original finding

**Where**
- `src/Maktaby/ViewModels/BoxViewModel.cs:541-551` — `LoadFolderCoreAsync` enumerates with
  `Directory.EnumerateFileSystemEntries`, then per entry calls `ShouldShowEntry`.
- `src/Maktaby/ViewModels/BoxViewModel.cs:394-427` — `ShouldShowEntry` does `File.GetAttributes(path)`
  (plus a registry read for hidden/system entries).
- `src/Maktaby/ViewModels/FolderItemViewModel.cs:58` — the row constructor then does
  `Directory.Exists(path)` — a **second** metadata syscall for the same entry, only to learn
  `IsDirectory`.
- `src/Maktaby/ViewModels/FolderItemViewModel.cs:73-89` — `FileSize`/`ModifiedTime` (and
  `SizeText`/`ModifiedText` on top) are live getters: a stat per access.
- `src/Maktaby/Controls/ContainersControls/FolderPortalControl.xaml:457,474` — the details grid binds
  `SizeText`/`ModifiedText`, so those getters run on the UI thread for realized rows.

**Measured** (synthetic folder, files only, 3 iterations each — stable):

| What | 20 000 entries | 5 000 files |
|---|---|---|
| `EnumerateFileSystemEntries().ToList()` | 9–13 ms | — |
| current pattern (`GetAttributes` + `Directory.Exists` per entry) | **1 305 / 1 370 / 1 377 ms** | **315 / 319 ms** |
| single `DirectoryInfo.EnumerateFileSystemInfos()` pass (attributes + mtime + length) | **11–34 ms** | — |
| `File.GetAttributes` alone | — | 158–159 ms |
| `Directory.Exists` alone (the redundant call) | — | 161–168 ms |
| `new FileInfo(p).Length` per row (`SizeText`) | **665–729 ms** | — |
| `File.GetLastWriteTime(p)` per row (`ModifiedText`) | **692–714 ms** | — |
| sort by date with live getters + boxing vs typed precomputed | **671–704 ms** vs **2–4 ms** | — |
| 2 000 *hidden* entries: `GetAttributes` + 1 `Registry.GetValue` each | — | 100 ms for 2 000 |

**Why it matters.** A folder portal is the app's only view built for thousands of entries, and it
re-reads all of that metadata on **every** refresh — every `FileSystemWatcher` event, every F5, every
navigation. The 1.4 s is off the UI thread (correct), but it is 1.4 s of stalled work per event, and
watcher events arrive in bursts (a copy of 50 files fires many). The redundant `Directory.Exists` alone
is **half** of the enumeration cost, and the single-pass `DirectoryInfo` route is 40–100× faster than
what runs today.

**Fix (cheap, low risk)** — one pass, three wins:
1. Replace the two calls with `new DirectoryInfo(folder).EnumerateFileSystemInfos()`: `Attributes`,
   `LastWriteTime` and `Length` come from the same info object (measured 11–34 ms for 20 k entries).
2. Pass `IsDirectory`/size/mtime into `FolderItemViewModel`'s constructor and make the getters pure.
   That removes the per-row stats (0.7 s per full pass) and the sort-time stats (0.7 s).
3. Read Explorer's `Hidden`/`SuperHidden` values once per load, not per hidden entry.

**Verification:** log the phase around `LoadFolderCoreAsync` before/after on a big folder; the
`ShouldShowEntry` count should drop to one stat per entry and the details-view sort should stop touching
the file system.

---

## 1.2 Box items: icon extraction is now bounded by the viewport — **FIXED (icon window)**, 300 shell calls → 39 **[measured]**

**Status v3.** The cost was never realization itself, it was *one cold shell extraction per realized
item*. `BoxControl` now tells the items which rows are on screen (`IsIconWanted`, one row of prefetch
each side); off-screen tiles keep their cell but hold no icon until they are scrolled into view.

**Measured** with a harness that hosts the **real `BoxControl`** in an off-screen 260×320 window (a
`BoxViewModel` of 300 items, a counting `IShellIconService` standing in for the shell):

| | shell requests |
|---|---|
| box shown, cold (260×320, 300 items) | **39** |
| ungated — every item wanted (the old behaviour) | **300** |
| after scrolling to the end | 57 total (+18 for the newly visible rows) |
| after resizing the box to 620 px tall | 69 total (+12) |
| any path asked twice | **0** (scroll-out/scroll-in is served from the kept bitmap) |
| filtered box (`"fake_02"`, 10 matches) | 10 wanted, 290 gated |

At the §1.2 per-icon cold cost measured below (~15.2 ms wall/icon at 8 lanes), 300 icons ≈ 4.5 s and
39 ≈ 0.6 s — i.e. the same ~87 % cut the old 135-icon launch would see, without touching the panel.
All harness checks passed: all 300 tiles still realize (panel unchanged), the first visible tile has its
icon, the last off-screen tile has none, scrolling/resizing resolve exactly the new rows, no path is
extracted twice, and a filter keeps only its matches wanted. Build: 0 warnings, 0 errors.

**Why gating instead of swapping the panel.** `VirtualizingIconPanel` is strictly cell-per-index, so a
filtered item (collapsed today, on purpose — indices must stay stable for selection/focus/marquee) would
leave a hole instead of reflowing, and `BoxControl`'s drop-slot math, marquee and drag collapse all read
containers by index. Swapping the panel needs a sparse, filter-aware layout plus an index↔cell map, and a
real mouse-driven test pass — materially larger than this fix, for the same shell saving. The structural
option stays open; nothing here blocks it.

**Where (original)**
- `src/Maktaby/Controls/ContainersControls/BoxControl.xaml:60-64` — plain `WrapPanel`, so all items
  realize (the virtualizing panel exists: `Controls/VirtualizingIconPanel.cs`, and the folder portal
  already uses it — `FolderPortalControl.xaml:212`). This is the known state recorded in
  `.ai/plans/startup-performance.md` §11.
- `src/Maktaby/WPFServices/IconImageService.cs:123,303-352` — 8-way gate, per-load CTS + 5 s deadline.
- `src/Maktaby/WPFServices/IconImageService.cs:362` — an `Information` line per scaled icon.
- `src/Maktaby/Shell/Services/ShellIconService.cs:24` — the shell call itself.

**Measured** (135 real shell paths, i.e. this machine's tracked-item count; same harness, two process
runs with the variant order reversed to rule out cache warm-up):

| Pass | current pipeline | simplified (no CTS/5 s timer, one hop) |
|---|---|---|
| first (cold shell) | **2 054 ms** | 2 202 ms |
| second (warm) | 137 ms | 139 ms |
| second run, reversed order | 148 ms | 149 ms |
| machinery only (zero-work body, 135 icons) | 9.7 ms | 2.1 ms |

Conclusions that matter:
- The pipeline machinery is **7–10 ms for 135 icons** (~52 µs/icon). Removing the CTS/timer/double hop
  is worth ~7 ms — **not** a performance finding (it was ranked #4 in revision 1; see §2).
- What actually costs is the **shell extraction on a cold cache**: ~2.0 s for 135 icons at 8 lanes
  (≈15 ms wall per icon, ≈120 ms of shell time per icon amortised), falling to ~1.05 ms/icon once warm.
  So the lever is **how many icons you ask for** (realization count) and, secondarily, the 8-lane gate —
  not the async plumbing.
- Startup log agrees: `icons-settled (135 loads) at +4250ms`.

**Fix — what was done**
- *Icon window (implemented):* `BoxControl.UpdateIconWindow` runs on data-context change, collection
  change, `ScrollChanged`, size change, visibility and icon-size change; it computes the visible rows
  (+1 prefetch row each side) from the measured tile cell and sets `IsIconWanted` per item.
  `BoxItemViewModel.Icon` returns null while gated and only starts the shell call when wanted; a filtered
  box keeps its matches wanted (collapsed rows stay gated); `ReloadIconAtCurrentSize` no longer drags
  off-screen tiles back through the shell on a size change.
- *Cheap (also done):* the per-icon `Information` "DIAG requesting a scaled icon" line is gone.
- *Still open (structural, larger):* swap `WrapPanel` for `VirtualizingItemsControl`. Only worth it for
  the memory/layout of very large boxes, and it needs the sparse-filter layout described above plus a
  mouse-driven test pass. Do not refactor the async plumbing for performance; it is not the cost.

---

## 1.3 Marquee selection: O(n²) only matters for very large boxes **[measured]**

**Where:** `src/Maktaby/Controls/ContainersControls/BoxControl.xaml.cs:1897-1930` — `foreach` over
`box.Items` with `box.Items.IndexOf(it)` inside (`:1917`), then `ContainerFromIndex` +
`TransformToAncestor` per item. `:1943` `_editing => box.Items.Any(...)` is read per mouse event.

**Measured** (the `IndexOf` part only, 200 iterations, per mouse-move):

| items | current per move | index-loop per move | at 60 moves/s |
|---|---|---|---|
| 100 | 9.5 µs | 0.2 µs | 0.6 ms/s |
| 300 | 100 µs | 0.7 µs | 6 ms/s |
| 1 000 | 716 µs | 1.8 µs | 43 ms/s |
| 2 000 | 1 201 µs | 4.7 µs | 72 ms/s |
| `_editing` (`Any`) | 0.9 µs @100 / 2.7 µs @300 / 11 µs @1000 | — | — |

**Why it matters — and how much.** In a normal box (≤100 items) this is ~0.6 ms/s: invisible. It only
becomes real in a box holding 1 000+ items, where a drag-select burns 4–7 % of a core continuously. The
per-item `TransformToAncestor` and selection notifications are **not** included above, so these numbers
are a **lower bound** on the gesture cost — but the algorithmic part is the only part I can attribute.

**Fix (cheap, low risk):** `for (int i = 0; i < items.Count; i++)` — the index is already known. Cache
containers at gesture start. Cache the `Any`-based `_editing` flag. Low priority; do it in a batch.

---

## 1.4 Folder sort / diff collection churn — **FIXED and measured** (646 ms → 7 ms on 20 501 rows)

**Status: implemented** (2026-10-29). `ApplyFolderSort` no longer scans the collection to find a row, and
no longer moves rows one at a time when the whole order changes. Measured on the real `BoxViewModel` with
a 20 501-row folder (20 000 files with varied sizes, 500 hidden, one subdir), baseline = the same tree
with the old loop restored, both sides published lean and run twice in separate processes:

| operation | before | after |
|---|---|---|
| full reorder, size sort, direction flipped (median of 3) | **646 ms** (618.0 / 646.1 / 648.0) | **7.0 ms** (7.1 / 7.0 / 6.6) |
| name sort asc / desc | 631 / 830 ms | 21 / 12 ms |
| re-sort when the order is already correct | **247–286 ms** | **5–8 ms** |
| one file re-sized, then re-sort (watcher path) | 242–323 ms | 7–9 ms, including when the row has to travel the whole list |
| re-sort with 3 rows selected | 573 ms | 9–10 ms |

≈**90× on a sort-mode change**, and the two cases that matter most in daily use — "nothing moved" and
"one file changed" — went from ~250–320 ms of pure bookkeeping to single-digit milliseconds.

**Why the old loop was quadratic.** Two separate O(n) costs per row: `FolderItems.IndexOf(sorted[i])`
scanned the collection to find the row (that alone is ~200 M reference comparisons at 20k), and
`ObservableCollection.Move` shifts the backing array. Note the "nothing moved" row above: the old code
emitted **zero** `CollectionChanged` events yet still burned 247–286 ms, entirely on `IndexOf`.

**What changed** (2 files): `ApplyFolderSort` builds a `Dictionary<row,int>` of current positions once,
sums how far the rows have to travel, and then either

- moves the few out-of-place rows in place (keeping the map in step over the shifted window), which
  preserves scroll position, focus and selection — this is the watcher path, where one file changed; or
- past its budget — more than 4 096 moved rows, or more than 50 000 shifted elements (a sort-mode
  change, or one row jumping the whole list) — rebuilds the collection's contents with one `Reset` via
  the new `Helpers/BulkObservableCollection.ReplaceAll`. Selection lives on the rows, so the flags are
  snapshotted and re-applied after the reset (verified: 3 selected rows across the list keep
  `IsSelected` through a full reversal).

The two budgets exist because the in-place path has two costs: array shifts (distance) and one
`CollectionChanged` per moved row (~3.5 µs each, i.e. ~72 ms for 20 500 moves). A 121-row folder takes
the in-place path for a full reversal (0.2 ms, 119–120 moves, verified on a second fixture) and a 20 501-row
folder takes the reset path — both orders asserted correct in both fixtures.

The sort keys are now typed `Comparison<FolderItemViewModel>`s instead of a `Func<…,object>` selector +
`Comparer<object>` — no boxing of every date/size and no interface dispatch per comparison — with an
explicit `DisplayName` tie-break to keep the order deterministic now that `List.Sort` (unstable) replaced
`OrderBy` (stable).

**Behaviour checks** (harness, both builds, all passed): resulting order equals an independently
computed (key, name) order after every sort in both directions; row count and every row *instance*
preserved (no duplicates, no losses, so loaded icons survive); selection survives a bulk rebuild; the
order stays correct after a single-row metadata change.

**Not exercised:** the live `DataGrid`/`ItemsControl` behind these collections. A `Reset` regenerates
containers, so the grid's own scroll offset after a header-click sort is **unverified** — the model-side
state (order, `IsSelected`, row identity) is what the harness proves. That is the one thing to eyeball
in the app: sort a large portal by clicking a column header, confirm the selection stays visible and the
list does not jump to the top.

### Original finding (kept for the rationale)

**Where:** `BoxViewModel.cs:596-628` (`ApplyFolderItems`, `IndexOf`+`Move` per out-of-place element),
`:661-670` (`ApplyFolderSort`, same shape).

**Measured at the time** (worst case = current order fully reversed; `ObservableCollection` with a live
`ListCollectionView`, i.e. what a bound `DataGrid`/`ItemsControl` uses):

| items | `IndexOf`+`Move` | one bulk rebuild (`Clear` + `Add`s) |
|---|---|---|
| 300 | 61 ms* | 1 ms |
| 1 000 | 2 ms | 0 ms |
| 2 000 | 8 ms | 0 ms |
| 5 000 | **55 ms** (4 999 `CollectionChanged` events) | **2 ms** |

\* first-iteration JIT artifact; the 1 000/2 000 rows are the trustworthy points. That table understated
the real cost badly (5 000 synthetic rows ≈ 55 ms, but 20 501 real rows through the view-model ≈ 646 ms):
quadratic scaling plus per-row view-model indirection. Measure the real path, not a replica.

---

## 1.5 Snapshot save: 2.1 ms per save; coalescing and dropping `WriteThrough`/indentation is a micro-win **[measured]**

**Where:** `DesktopManager.cs:2247-2255` (uncoalesced `SaveAsyncFireAndForget`),
`JsonSnapshotPersistenceService.cs:19,56-100` (`WriteIndented`, `FileOptions.WriteThrough`).

**Measured** (real snapshot, 11 containers / 138 items / 67 KB; 9 iterations each; **round-trip verified**
— all three variants reload to 11 containers / 138 items):

| variant | median | min/max | file bytes |
|---|---|---|---|
| current (`WriteIndented` + `WriteThrough` + `Flush(true)`) | **2.06 ms** | 1.64 / 14.50 | 66 373 |
| indented, no `WriteThrough` | 1.44 ms | 1.23 / 1.52 | 66 373 |
| **not** indented, no `WriteThrough` | **1.06 ms** | 0.93 / 5.53 | **35 500** |

**Why it matters.** It doesn't, much: a save is ~2 ms. Coalescing is still worth doing (a burst of 20
saves is 40 ms of pointless serialisation and 20 physical flushes), but this belongs in a cleanup pass,
not a performance one. `WriteIndented=false` halves the file for free; the file is machine-read only.

---

## 1.6 Perf monitor: reflection and process enumeration every second **[unmeasured — inferred from code]**

`PerformanceMonitorViewModel.cs:601` and `:743` resolve
`typeof(WebWebWidgetWindow).GetField("_widgetControl", NonPublic|Instance)` on every 1 Hz tick;
`:630` runs `Process.GetProcessesByName("msedgewebview2")`; `:622` builds a full parent map. I did not
instrument it (it lives behind a WPF window; measuring would mean editing product code). It is bounded
by "window open" and the timer is correctly disposed (`:881-888`). Treat the field-info lookup as a
free `static readonly` cache and the parent map as reusable within a tick — low priority.

## 1.7 Icon cache budget may thrash at large icon sizes **[unmeasured — suspected]**

`IconImageService.cs:44-56` caps the path cache at 16 MB and `:210-244` keeps one resolution per path.
A 96 px frozen icon is ~36 KB, a 128 px one ~64 KB, so the cap is ~440 / ~250 icons — a single large-icon
box with more items than that evicts while the user scrolls. The file documents the policy as a
deliberate trade. **Not measured** (needs the live app); confirm with `CacheStats()` (already logged at
startup: `paths 104 entries / 988 KB`) while scrolling a large-icon box: flat entry count + rising shell
loads = thrash. Fix: scale the byte budget with the configured tile size.

## 1.8 Micro items — individually below the noise floor **[measured where noted]**

| Where | What | Measured cost |
|---|---|---|
| `Converters/AdaptiveTileSizeConverter.cs:19` | `double.TryParse(parameter.ToString())` per tile | not measured; allocation per realization, µs-scale |
| `WPFServices/IconImageService.cs:87` | `GetDpiForSystem()` P/Invoke per icon request | µs-scale |
| `WPFServices/IconImageService.cs:63-70` | `new[] { 16, 24, 32, 48 }` per request | 1 allocation |
| `Core/Services/LocalizationProvider.cs:344-370` | plural template re-split per `Get` | not measured; startup plan already judged it negligible |
| `Maktaby.LiveWallpaper/Rendering/VideoRenderer.cs:713` | `ClearBlack()` before every full-surface copy | one full-target GPU clear/frame — measure on a GPU if you care |
| `Views/AppWindows/LogViewerWindow.xaml.cs:36-79` | log-file list re-enumerated per 1 Hz tail tick | not measured; window-only |

---

# 2. Retractions — what revision 1 claimed and measurement contradicted

These are recorded so the file cannot be read as if the earlier ranking still stood.

1. **"JSON load: options clone per box + string round-trip" was not a performance issue.**
   Measured on the real snapshot: **load = 3.5 ms median** (3.3–130.7 ms including a cold-cache
   outlier) for 67 KB / 11 containers / 138 items; `new JsonSerializerOptions(options)` = **0.3 µs**
   × 11 boxes; `GetRawText()` of every container = **1.1 ms**. The code is still worth tidying
   (a cached options + reading from `ref Utf8JsonReader`), but it is not a cost. Removed from the
   ranking.
2. **The startup log's `snapshot-loaded` gap (1 203 → 2 344 ms in different runs) is NOT file parsing.**
   Revision 1 implied it was. The parse is 3.5 ms; that mark must be dominated by other startup work
   between the marks. Do not optimise the JSON layer for startup.
3. **"Icon pipeline: two thread hops + CTS + 5 s timer" was not a cost.** Measured machinery = 9.7 ms
   for 135 icons (vs 2.1 ms simplified): ~7 ms total. Only the *cold shell extraction* (≈2 s for
   135 icons) is expensive, and that is the shell, not the plumbing.
4. **The O(n²) sort/diff was first *understated*, then real.** The synthetic 5 000-row replica measured
   55 ms, so revision 2 demoted it; the real `BoxViewModel` at 20 501 rows measured **646 ms**, and even
   the "nothing changed" case paid 247–286 ms. Lesson recorded: a replica with a plain item type and no
   view-model indirection under-reports this class of cost by an order of magnitude. Fixed in revision 3
   (§1.4), same sort now 7 ms.
5. **The marquee was ranked too high.** Measured 0.6 ms/s at 100 items, 6 ms/s at 300. It only matters
   above ~1 000 items per box. Demoted from #3 to #3-of-8 with an explicit "only for huge boxes".
6. **Hot-path logging is a hygiene issue, not a performance one.** Measured 0.051 ms per `Information`
   line (6.9 ms per 135 icons) and 0.0003 ms for a filtered `Debug` line. Remove the `DIAG` icon line and
   guard the `z-fight` lines because they pollute the log at the level people raise while debugging —
   not because they cost time.
7. **Unchanged from revision 1 (still true, still measured):** the folder metadata pattern (§1.1), the
   icon realization count (§1.2), the snapshot save options (§1.5), and every number in §3 (build size).

---

# 3. Build / installer size for self-contained publish **[measured]**

## Current state

| Configuration | Publish tree | Notes |
|---|---|---|
| existing `bin/Publish/win-x64-full` | **239 MB** | self-contained; installer already excludes `.pdb`/`.xml` |
| existing `bin/Publish/win-x64-lean` | **67 MB** | framework-dependent; the app's own dependencies dominate |
| full + `SatelliteResourceLanguages=en` | **212 MB** (−27 MB) | 13 satellite folders, ~2.0–2.7 MB each |
| full + satellites + `PublishReadyToRun` | **273 MB** (+61 MB vs 212) | startup lever, not a size lever |
| full + satellites + single-file + compression | **90 MB** (one 83 MB exe) | NETSDK1236 warning about excluded x86/arm64 `WebView2Loader.dll` is benign |
| installer for the 239 MB tree | **~15.8 MB** | `lzma2/max` + solid already |
| **applied (R1+R2), same publish command** | **203.8 MiB / 208 723 KB** | from **239.4 MiB / 245 127 KB**: −36 404 KB (−14.9 %); 666 → 330 files |

Dominant files: `Microsoft.Windows.SDK.NET.dll` **23.7 MB**, `System.Private.CoreLib` 15.3,
`PresentationFramework` 15.1, `System.Windows.Forms.dll` 13.1, `PresentationCore` 7.9,
`System.Private.Xml` 7.4, Roslyn **9.8 MB**, `Wpf.Ui` 6.3 — plus 7.4 MB of
`Microsoft.Windows.Compatibility` assemblies that nothing calls (removed in R2) and 28.3 MB of satellite
resource folders (removed in R1).

## Already correct — do not "improve"

Two flavors with RID-specific publishes and one generated name (`build.ps1`/`BuildTarget.inc`);
installer excludes `*.pdb,*.xml,*.log`; `lzma2/max` + `SolidCompression`; `Remove-RedundantRuntimeAssets`
already deletes the `runtimes\` fallback payload; no bundled ICU on Windows (the usual ICU-stripping
advice does not apply); `CETCompat=false` is deliberate.

## R1 — strip satellite resources — **APPLIED, measured −28.3 MB**

```xml
<!-- src/Maktaby/Maktaby.csproj, main PropertyGroup -->
<SatelliteResourceLanguages>en</SatelliteResourceLanguages>
```

Effect in the applied tree (self-contained `win-x64`, `runtimes\` removed, both sides published the same
way): the 13 satellite folders (`cs de es fr it ja ko pl pt-BR ru tr zh-Hans zh-Hant`) are gone,
**28 960 KB**. Installer effect is smaller (~2–4 MB) because satellite DLLs compress well.
Risk: **low** — these are framework/toolkit localized *exception and framework UI* strings; the app's own
UI localization is `.xlf`-driven and `Langs\` still ships `ar.xlf` + `en.xlf` unchanged. Verify: switch to
Arabic, open Settings/About, confirm no `[Key]` placeholders.

## R2 — drop `Microsoft.Windows.Compatibility` — **APPLIED, measured −7.4 MB**

```xml
<!-- src/Maktaby.LiveWallpaper/Maktaby.LiveWallpaper.csproj: PackageReference removed -->
<!-- Directory.Packages.props: its PackageVersion removed too (it was the only consumer) -->
```

Evidence: no use of `System.Management`, `System.ServiceProcess`, `System.Data.SqlClient`,
`System.DirectoryServices*`, `System.Speech`, `System.IO.Ports`, `System.Web.Services`,
`System.Runtime.Caching`, `System.ComponentModel.Composition*`, `System.ServiceModel*` anywhere in the
projects (grep over `*.cs`/`*.xaml`: only `System.Drawing` and `Microsoft.Win32.Registry` hits, both
provided elsewhere). `System.Drawing` is covered by the explicit `System.Drawing.Common` reference in the
same csproj, and `Microsoft.Win32.Registry` comes from the shared framework — confirmed present in the
self-contained publish (`Microsoft.Win32.Registry.dll` ✓, `System.Drawing.Common.dll` ✓).

Applied effect: **7 408 KB** of root assemblies gone, including the largest
`System.ServiceModel.Primitives.dll` (2.3 MB), `System.Data.SqlClient.dll` (1.0 MB), `System.Speech.dll`
(0.7 MB), `nsi.dll`/`sni.dll`, `System.Management.dll`, `System.DirectoryServices*`.

**Dependency-closure check** (a `System.Reflection.Metadata` scan of every DLL's `AssemblyRef` table in
both trees): the after tree has 7 unresolved references, all inside framework facades that only load them
on demand — `System.Data.dll` → `System.Data.{Odbc,OleDb,SqlClient}`, `System.dll` → `System.IO.Ports`,
`System.ServiceModel.Web.dll` → `System.ServiceModel.Syndication`, `System.ServiceProcess.dll` →
`System.ServiceProcess.ServiceController` (the 7th, `System.Runtime.Serialization.Schema`, was unresolved
before the change too). No app/WPF/package assembly references anything that stopped shipping, and the
build reports **0 warnings, 0 errors**.
Risk: **low-medium** — still wants one GUI smoke test: Settings, an image wallpaper, a video wallpaper,
one update check (compile + closure check cannot prove the runtime paths; the removed assemblies are only
reached through those facades, which this app never constructs).

## R3 — single-file + compression **[measured 212 → 90 MB]** — has a code blocker

```powershell
dotnet publish src/Maktaby/Maktaby.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
```

**Blocker:** `src/Maktaby.Shared/NativeWidgetCompiler.cs:107` does
`MetadataReference.CreateFromFile(typeof(INativeWidget).Assembly.Location)`. In a single-file bundle
`Assembly.Location` is empty, so runtime compilation of user-authored widgets breaks. `InstallFlavorInfo`
already handles the null case explicitly (`InstallFlavorInfo.cs:120-137`) — only the compiler reference
needs fixing (copy the SDK reference out of the bundle, or reference it from `AppContext.BaseDirectory`).
Also expect a slower first launch (bundle decompression). Verify: launch, image + video wallpaper, add a
gallery widget, edit a user widget in `WidgetDataWindow` (that is the compile path).

## R4 — ReadyToRun: a trade, decide with the startup number **[measured +61 MB]**

Measured 212 → 273 MB. This is the only lever for the pre-anchor startup: the app's profiler shows the
logger ready **3.5–5.1 s after process start** across 7 launches (2026-10-28:
`startup total +4964…+6899ms (anchor +3828…+5109ms)`), i.e. most of the launch is CLR/JIT/framework load.
Enable for `full` only, A/B the `Startup: startup total` line over ~5 cold launches, and compare the
installer size. (Already requested by `.ai/plans/startup-performance.md` §6.)

## R5 — trimming: **blocked**, confirmed by a real publish

```
error NETSDK1168: WPF is not supported or recommended with trimming enabled.
```

Measured with `-p:PublishTrimmed=true -p:TrimMode=partial`. So `TrimMode=partial` — the safe variant that
only trims assemblies marked `IsTrimmable` — cannot be enabled through MSBuild for a `UseWPF` project.
It would have targeted exactly the right assembly: `Microsoft.Windows.SDK.NET.dll` (23.7 MB) **is** marked
`IsTrimmable`, as is `Vortice.*`; WPF, Roslyn, WinForms, `Wpf.Ui` and AvalonEdit are not. The only viable
route is an out-of-band ILLink pass on that one DLL with a `RootDescriptor` for the WinRT types actually
used (`Windows.Media.Playback.MediaPlayer`, `Windows.Storage.*`), then a runtime test (video wallpaper,
WebView2 widgets, image wallpaper). Risk: **medium-high** — trimmed WinRT projections fail at call time.
`Directory.Build.props` already carries the ILLink plumbing stubs.

## R6 — Roslyn (9.8 MB) — deliberate trade, not a bug

`Microsoft.CodeAnalysis[.CSharp]` ships only to compile user-authored widgets at runtime (built-ins are
prebuilt). Options: accept it; load it on demand from a side folder when a user widget actually needs
compiling; or ship it as an optional "developer tools" download. No cheap win.

## R7 — publish-tree tidiness (installer-invisible)

`-p:DebugType=none` (drops ~0.6 MB of app + plugin PDBs) and
`-p:AllowedReferenceRelatedFileExtensions=none` (drops ~1.2 MB of WebView2 XML docs). Do **not** enable
`InvariantGlobalization` (the app formats per-language, including Arabic digits and CLDR plurals) or
`UseSystemResourceKeys` (diagnostics rely on framework exception text).

---

# 4. Checked and found clean

- **JSON persistence** — measured load 3.5 ms, save 2.1 ms, round-trip verified for all three variants;
  atomic tmp+rename; single write gate. (Only the `WriteIndented`/`WriteThrough` options and save
  coalescing are worth touching, and only as cleanup.)
- **Icon pipeline plumbing** — measured 52 µs/icon of machinery. Fine.
- **Update download** (`UpdateInstaller.cs:110-170`) — `ResponseHeadersRead`, reused 80 KB buffer,
  streaming write, single hash pass. No buffering.
- **Video wallpaper** (`VideoRenderer.cs:698-745`) — hardware frame server, no per-frame managed
  allocation; the 9 MB staging readback runs once per load (static-frame capture), not per frame.
- **Shared pause supervision** (`Maktaby.Native/Playback/PauseSupervision.cs`) — one `EnumWindows` per
  evaluation shared by all subscribers, event-driven.
- **Clock widget** — 10 Hz only for smooth seconds, 1 Hz stepped, 60 s hidden, stopped on
  unload/suspend; no `BitmapCache`.
- **Weather widget** — shared `HttpClient`, per-instance CTS, bounded geo cache (64).
- **Watchers** — `FileSystemWatcher` + shell notifications, no polling.
- **Localization load** — measured 94–141 ms at startup by the app's own profiler; not worth changing.
- **Desktop enumeration** (`DesktopService`) — one STA COM walk with correct `ReleaseComObject`/`ILFree`,
  off the UI thread.
- **Perf-monitor lifecycle** — timer stopped, process handle disposed, window unhooks on close.

---

# 5. Prioritized checklist

### Done

1. **§1.1 Folder metadata single pass** — implemented; refresh on 20 502 rows **1 632/2 151 ms →
   74.2/73.1 ms** (22–29×), behaviour checks pass.
2. **§1.4 Sort/diff bulk rebuild** — implemented; full sort **646 ms → 7 ms**, no-op re-sort **247–286 ms
   → 5–8 ms**, one-file change **242–323 ms → 6–8 ms**. Needs one human check in the app: header-click a
   large portal and confirm the scroll offset and selection look right (the `Reset` path is model-verified
   only).

### Do next

3. ~~**§1.2 Box icon window**~~ — **implemented**: a 300-item box asks the shell for **39** icons at open
   instead of 300 (harness on the real `BoxControl`), scroll/resize add only the new rows, no double
   extraction. Needs one human pass in the app (scroll a big box, change icon size, filter) — the harness
   proves request counts, not how the tiles look while scrolling.
   **Still open here:** the panel swap (memory/layout only), which needs a sparse-filter layout.
4. **§1.3 Marquee loop** — index `for` loop, containers cached per gesture, cached `_editing` flag.
   Only matters above ~1 000 items, so fold it into a cleanup PR.
5. **§1.5 Save options + coalescing** — `WriteIndented=false` (66 KB → 35.5 KB), drop `WriteThrough`,
   single-flight save. Cleanup, not a speed fix.

### Size (measured, in order)

6. ~~**R1 satellites** and **R2 drop Windows.Compatibility**~~ — **applied**: −28.3 MB + −7.4 MB
   = **245 127 → 208 723 KB** (−35.6 MiB, −14.9 %, file count 666 → 330). Remaining: the GUI smoke test
   (Settings, image wallpaper, video wallpaper, update check) and an installer-size measurement via
   `build.ps1 -Action Publish`.
7. **R4 ReadyToRun** for `full` only — A/B cold start vs installer size, decide with numbers.
8. **R3 single-file** — only after fixing the `Assembly.Location` reference; big tree win, medium risk.
9. **R5 ILLink post-step** / **R6 Roslyn** — only if install size becomes a product requirement.

### Keep on the watch list (unmeasured)

10. **§1.7** icon-cache byte budget vs large tile sizes; **§1.6** perf-monitor reflection caching;
    the micro items in §1.8. None of these has a measured cost yet.

---

# Appendix A — harness (deleted after use; not in the repo)

`%TEMP%\mkperf` — a `net10.0-windows` console app with `UseWPF`, referencing `Maktaby.dll` and
`Serilog.dll` from a **copy** of `bin/Publish/win-x64-lean` (run from that copy so dependencies resolve).
It reproduces the product code's exact calls, not its classes, except for the JSON suite, which calls the
real `JsonSnapshotPersistenceService.LoadFromFileAsync`/`BoxJsonConverter` on the real
`%LOCALAPPDATA%\Maktaby\boxes.snapshot.json`.

A second harness (`%TEMP%\mkfolderperf`) drives the **real** `BoxViewModel` for §1.1: it builds a 20 502-entry
folder (20 000 files + a `target.txt` + 500 hidden + one subdir + one nested file), constructs
`new BoxViewModel(box, new IconImageService(new ShellIconService()))` with a `FolderPortal` box in Details
view, and calls the public `RefreshFolderAsync`/`ApplyFolderSort`. The "before" build is a
`git worktree` of `HEAD` in `%TEMP%\mkbase` compiled with the same SDK — so both sides are the same
commit lineage and differ only by the two changed files (`ModuleVersionId` is printed by the harness to
prove which assembly was loaded). Both scratch trees and the worktree were removed afterwards.

A fourth harness (`%TEMP%\mkboxperf`) hosts the **real `BoxControl`** (not a replica) in an off-screen
260×320 `Window` with a `BoxViewModel` of 300 items and a counting `IShellIconService` that returns a fresh
HICON per call (`ExtractIconExW`), so the only thing measured is *how many* extractions the box requests;
it then scrolls, resizes and filters, and re-checks the counts. Deleted afterwards.

A third harness (`%TEMP%\mksortperf`) measures §1.4 the same way: it publishes the working tree lean to
`%TEMP%\mksort_after` and a **copy of the whole working tree with only the old `ApplyFolderSort`/`SortEntries`
restored** to `%TEMP%\mksort_before`, builds the harness against each (the two builds have different
assembly versions, so it is compiled per side), and drives the real `BoxViewModel` — refresh, then the four
sorts, with order/count/identity/selection assertions after each. Folder fixture: 20 500 files with varied
sizes + 500 hidden + 1 subdir = 20 501 rows. Both publishes, the harness and the fixture folder were
deleted afterwards; `git status` shows only the two product files plus this report.

Not reachable without instrumenting product code (so still **inferred**, not measured): the WPF part of
`UpdateMarquee` (`TransformToAncestor` + selection notifications), the per-row binding evaluation inside
the live `DataGrid`, the perf monitor's real per-tick cost, and icon-cache eviction during scrolling.
The live WPF window was **not** launched for §1.1 (it is a desktop/tray app that rearranges the user's
desktop); the folder-refresh behaviour was exercised through the same public view-model entry point the
window uses, with the assertions listed in §1.1.

## Appendix B — raw output

```
machine cores=20 os=Microsoft Windows NT 10.0.26300.0 clr=10.0.13

FOLDER iter=0 entries=20001/20001 enumerate=13ms currentPattern(attrs+exists)=1377ms singlePassInfo=27ms
FOLDER iter=1 entries=20001/20001 enumerate=10ms currentPattern(attrs+exists)=1370ms singlePassInfo=34ms
FOLDER iter=2 entries=20001/20001 enumerate=11ms currentPattern(attrs+exists)=1305ms singlePassInfo=11ms
FOLDER 5000 iter=0 File.GetAttributes=159ms Directory.Exists=161ms both=315ms
FOLDER 5000 iter=1 File.GetAttributes=158ms Directory.Exists=168ms both=319ms
FOLDER rows=20000 warm=0 SizeText(new FileInfo.Length)=665ms ModifiedText(GetLastWriteTime)=692ms
FOLDER rows=20000 warm=1 SizeText(new FileInfo.Length)=729ms ModifiedText(GetLastWriteTime)=710ms
FOLDER rows=20000 warm=2 SizeText(new FileInfo.Length)=797ms ModifiedText(GetLastWriteTime)=799ms
FOLDER sort rows=20000 iter=0 boxedLiveStat=704ms precomputedTyped=4ms (same order: True)
FOLDER sort rows=20000 iter=1 boxedLiveStat=671ms precomputedTyped=2ms (same order: True)
FOLDER hiddenEntries=2000 attrsPlusRegistry=100ms

MARQUEE n=100  _editing(Any)=0.97usPerRead  currentPerMove=9.5us   fixedPerMove=0.2us at60Hz=0.6msPerSec
MARQUEE n=300  _editing(Any)=2.73usPerRead  currentPerMove=100.2us fixedPerMove=0.7us at60Hz=6.0msPerSec
MARQUEE n=1000 _editing(Any)=11.17usPerRead currentPerMove=716.0us fixedPerMove=1.8us at60Hz=43.0msPerSec
MARQUEE n=2000 _editing(Any)=19.83usPerRead currentPerMove=1200.8us fixedPerMove=4.7us at60Hz=72.0msPerSec

SORT n=1000 currentIndexOfMove=2ms  singleRebuild=0ms verified=True
SORT n=2000 currentIndexOfMove=8ms  singleRebuild=0ms verified=True
SORT n=5000 currentIndexOfMove=52ms singleRebuild=0ms verified=True
SORT n=300  boundView current(IndexOf+Move)=61ms* events=299 | bulkRebuild=1ms events=301
SORT n=1000 boundView current(IndexOf+Move)=2ms  events=999 | bulkRebuild=0ms events=1001
SORT n=2000 boundView current(IndexOf+Move)=8ms  events=1999 | bulkRebuild=0ms events=2001
SORT n=5000 boundView current(IndexOf+Move)=55ms events=4999 | bulkRebuild=2ms events=5001
   (* n=300 was the JIT-warm first bound iteration; ignore it)

ICONS shellPaths=135
ICONS overheadOnly count=135 currentPipeline=9.7ms simplified=2.1ms delta=7.6ms
ICONS realShell order=current-then-simple current=2054.0ms simple=153.9ms
ICONS realShell warmRound current=137.0ms simple=138.9ms perIconCurrent=1.01ms perIconSimple=1.03ms
ICONS realShell order=simple-then-current simple=2202.2ms current=148.0ms
ICONS realShell warmRound simple=160.9ms current=148.7ms perIconSimple=1.19ms perIconCurrent=1.10ms

LOG informationLines=1000 total=51.1ms perLine=0.051ms (=> 135 lines = 6.9ms)
LOG filteredDebugLines=1000 total=0.3ms perLine=0.0003ms (=> 200 lines = 0.06ms)

JSON loadFile bytes=67018 median=3.5ms min=3.3ms max=130.7ms containers=11 items=138 rules=1
JSON attribution containers=11 optionsClone=0.3usEach getRawTextAll=1.11ms textBytes=67018
JSON save [current(indented+WriteThrough+Flush(true))] median=2.06ms min=1.64ms max=14.50ms bytes=66373
JSON save [indented, no WriteThrough]                 median=1.44ms min=1.23ms max=1.52ms bytes=66373
JSON save [not indented, no WriteThrough]             median=1.06ms min=0.93ms max=5.53ms bytes=35500
JSON save roundTrip containers=11 items=138 expectedItems=138 ok=True   (all three variants)

baseline bin/Publish/win-x64-full                     239 MB
+ SatelliteResourceLanguages=en                       212 MB
+ SatelliteResourceLanguages=en + PublishReadyToRun   273 MB
+ SatelliteResourceLanguages=en + PublishSingleFile + compression  90 MB (83 MB exe)
framework-dependent lean                              67 MB
PublishTrimmed=true TrimMode=partial                  NETSDK1168 (WPF not supported)

IsTrimmable: Microsoft.Windows.SDK.NET.dll = yes, Vortice.Direct3D11.dll = yes,
             Wpf.Ui / Microsoft.CodeAnalysis* / Microsoft.Web.WebView2.Core / AvalonEdit = no

---- §1.2 icon window: real BoxControl hosted off-screen, 300 items, counting IShellIconService ----
SHOW        items=300 realizedContainers=300 shellCalls=39 wanted=18 maxConcurrent=8
SCROLLTOEND shellCalls=57 (+18) wanted=18 (different rows)
RESIZE      shellCalls=69 (+12) wanted=30   (box 320 -> 620 px tall)
UNGATED     shellCalls=300 (+231) allIcons=True      (old behaviour: every item wanted)
FILTER      matches=10 wantedMatches=10 gatedMatches=0
RESULT      all checks passed (no path extracted twice; off-screen tiles keep no icon)

---- §1.4 A/B through the real BoxViewModel (20 501 rows), published lean, order reversed ----
BEFORE  LOAD rows=20501
BEFORE  NOOP size-asc(already ordered)=247.5ms events=0(moves=0,resets=0)
BEFORE  NOOP size-asc(already ordered)=286.4ms events=0(moves=0,resets=0)
BEFORE  FULL size-desc=648.0ms events=19995   FULL size-asc=618.6ms events=20496   FULL size-desc=646.1ms events=19995
BEFORE  SELECTION sort=573.1ms   ONECHANGE(1 row re-sized)=323.2/241.7ms   NAME asc/desc=631.1/829.5ms
BEFORE  RESULT all checks passed
AFTER   NOOP =8.1/6.7ms (`Dictionary` build only)   FULL size-desc/asc/desc = 7.1 / 7.0 / 6.6ms (1 reset each)
AFTER   SELECTION sort=8.9/9.2/10.2ms   ONECHANGE = 6.9–8.8ms (row travelled the whole list; bulk path)
AFTER   NAME asc/desc = 10.9/11.5ms and 11.8/11.4ms (two runs)
AFTER   small fixture (121 rows, full reversal each way, in-place path): 0.2ms, moves=119/120, resets=0
AFTER   RESULT all checks passed (both runs)

---- §1.1 A/B through the real BoxViewModel (20 502 rows), two runs each ----
BEFORE  ROW ctorParams=3  LOAD warmup=1858.0ms  refresh=1823.9/1632.0/1618.7/1529.0ms median=1632.0ms
BEFORE  SORT bySize=1168.6ms  RESULT all checks passed
BEFORE  (second run) LOAD median=2150.9ms  SORT bySize=1196.2ms  RESULT all checks passed
AFTER   ROW ctorParams=6  LOAD warmup=87.5ms   refresh=74.2/63.8/82.6/61.3ms median=74.2ms
AFTER   SORT bySize=401.3ms  RESULT all checks passed
AFTER   (second run) LOAD median=73.1ms  SORT bySize=430.9ms  RESULT all checks passed

Checks (same harness, both builds): row count == independent expectation; FileSize/ModifiedTime == disk;
SizeText rendered; file vs directory flags; directory size 0 / empty SizeText; hidden rows match the
Explorer policy; row instance reused across refresh AND its SizeText updated; (after only) RefreshMetadata
updates size; missing folder -> empty view without throwing; restored folder -> rows back; size sort
non-decreasing.
```

## Appendix C — startup numbers from the app's own log (2026-10-28, 01:32 run)

```
Startup: logger-ready +0ms | di-ready +32ms | settings-loaded +78ms | localization-ready +125ms |
theme-applied +188ms | pre-splash-ready +203ms | loading-dialog-created +547ms |
loading-dialog-loaded +953ms | splash-shown +969ms | splash-painted +1000ms | services-ready +1063ms |
snapshot-loaded +1203ms | view-models-built +1235ms | surface-ready +1297ms |
wallpaper-init-done +1688ms | first-box-visible +1719ms | icons-settled (21 loads) +1828ms |
first-window-added +2032ms | icons-settled (80 loads) +3110ms | containers-streamed +3797ms |
desktop-init-done +3953ms | splash-closed +3985ms | tray-ready +4047ms
Startup: startup total +5177ms since process start (anchor +4078ms)
Icon cache after startup: paths 104 entries / 988 KB
```

Across the day's 7 launches: total **+4964 … +6899 ms**, anchor **+3828 … +5109 ms**.
