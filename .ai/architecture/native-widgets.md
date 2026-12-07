---
status: active
updated: 2026-12-07
read-when: "Working on native widgets, the WidgetSdk surface, widget compilation/caching, the widget prebuild, or widget-host window behavior"
---

# Native widgets (plugins)

Native widgets are C#/WPF plugins. The contracts live in `Maktaby.WidgetSdk`, the host loads them
into a collectible `AssemblyLoadContext` (compiling the sources with Roslyn when needed), and
app-provided widgets are precompiled at build time. Authoring reference:
[`../../docs/native-widgets.md`](../../docs/native-widgets.md).

## Where the pieces live

- **`Maktaby.WidgetSdk/`** (`src/`) — plugin contracts only (`INativeWidget`, base control,
  manifest, folder-kind helper). BCL + WPF framework, no packages. Plugin authors reference the
  built DLL; never move host logic here.
- **`Core/Services/NativeWidgetService`** — native widget discovery/compile/load (Roslyn +
  collectible ALC, hashed cache).
- **`NativeWidgets/`** (`NativeClock`, `CalendarWidget`, `WeatherWidget`) — built-in plugins;
  `NativeClock` doubles as the reference implementation (settings, suspend/resume, theming).
  `WeatherWidget` is the biggest one and the reason the prebuild exists. Each folder ships its
  `.cs` plus a `thumbnail.png`.
- **`Maktaby.WidgetPrebuild/`** (`src/`) — build-time precompiler for the above. `Program.cs` only,
  invoked by `Maktaby.csproj`, never by hand; it holds no plugin logic of its own.
- **`Views/Containers/NativeWidgetWindow`** — the native plugin host window.

## Compile cache and prebuilt widgets

The compile-cache key hashes the plugin sources **and the WidgetSdk's ModuleVersionId, never its
assembly version**: the version comes from MinVer/git tags and does not move for an uncommitted SDK
edit, so a rebuilt SDK kept the same key and served plugin DLLs compiled against the previous ABI
— which then died at construction with `MissingMethodException` on the changed overload (this
actually happened; the log line names the missing signature). With deterministic builds the MVID
is a content hash, so it is stable across identical rebuilds and changes the moment the SDK's IL
does.

That is a *backstop*, not the safety net: `CreateInstance` also self-heals, treating
`MissingMethodException`/`MissingFieldException`/`TypeLoadException`/`FileLoadException` anywhere
in the chain as "built against another SDK" and evicting the cached build (unload the ALC, delete
the dll/pdb) so the next load recompiles. Sibling hash dirs are pruned after a successful compile
(age-guarded 5 min) so a key change does not orphan builds forever.

App-provided widgets are PREBUILT, and the prebuild is a **build step of `Maktaby.csproj`**
(`PrebuildNativeWidgets`, `BeforeTargets="Build"`), not a separate script: a widget that does not
compile fails the ordinary build, and `build.ps1` publishes through that project so the release is
gated by the same check. Output goes to `obj\nativewidgets\<rid>/<slug>/plugin.dll` — a disposable
per-runtime intermediate, **not** the source tree — and the csproj copies it into `$(OutDir)` and
`$(PublishDir)`, which is where `AppWidgetsRoot` looks.

Rebuilds are incremental per widget, keyed on a content hash of that widget's sources + XAML **and
the sources of the compile contract** (the prebuilder project and `Maktaby.Shared`, passed as
`--contract`, `*.cs` + `*.csproj`). Deliberately **not** the prebuilder's `ModuleVersionId`: MinVer
stamps the commit sha into `AssemblyInformationalVersion`, and the MVID hashes that metadata, so
keying on it rebuilt *every* widget on *every* commit. Editing one widget rebuilds one widget;
editing the compiler rebuilds all of them (verified by overriding `MinVerVersionOverride` with two
different fake shas: 0 built).

**Clean removes the prebuilts** (`CleanNativeWidgets`, `AfterTargets="Clean"`): the
`obj\nativewidgets\<rid>\` cache plus the `plugin.dll`/`.pdb` copies under `bin\$(Configuration)\**`
*and* `bin\Publish\**`. No incremental clean knows about those, and a stale prebuilt is worse than
none — the app prefers it over the sources. It deletes only the widget files, never a whole publish
tree.

The tool stamps `"assembly": "plugin.dll"` into `nwidget.json`, which `ResolveAssembly` prefers over
the sources: no Roslyn on the first launch. The `.cs` files still ship and are the fallback. The
compiled DLL is **AnyCPU** (`ProcessorArchitecture None`), so one prebuild serves x64, ARM64 and
both flavors — the RID keys the cache, it is not an input.

Two fallbacks are load-bearing:

- A **missing** prebuilt compiles from source, so a fresh clone that never ran the prebuild does not
  lose the widget.
- A prebuilt that fails to **bind** is recorded in `_prebuiltDisabled` and rebuilt from source for
  the rest of the session: `EvictStaleBuild` cannot delete it, because it lives in the install
  folder and may be read-only, so without that the widget would fail on every launch forever.

A **corrupt** prebuilt still fails loudly on purpose — silently replacing shipped bytes with a
source rebuild is the wrong response to something that looks like tampering. Serving a prebuilt also
deletes the widget's old `NativeCache/<slug>` entry (`EvictSupersededCache`): installs that predate
this still carry a source-compile cache per widget, and `PruneStaleBuilds` only runs after a
successful compile, which these widgets no longer do.

The compile itself is `Maktaby.Shared/NativeWidgetCompiler`, shared by the runtime and the
prebuilder. ONE implementation is the point: the implicit-usings list, the reference set and the
XAML resources are all part of the contract, and a second copy would compile subtly different IL —
a divergence that only shows up as a `MissingMethodException`, days later. The tool needs `UseWPF`
+ a WidgetSdk reference for the same reason: `BuildReferences` reads the current process's
`TRUSTED_PLATFORM_ASSEMBLIES`, so the plugin must be compiled against the reference surface the
running app will offer.

`UserWidgets/<slug>` folders are shared with CSS widgets; `WidgetFolder.PeekKind` (WidgetSdk)
decides ownership without loading code — keep it so.

## The widget host window

`Views/Containers/NativeWidgetWindow` shares `WidgetChromeOverlay` via `IWidgetChromeOwner`
(implement the interface for new chrome owners, don't fork the overlay). Its window background is
`#01000000` and the overlay's title bar is **collapsed unless the manifest opts in**
(`showTitleBar`, default false) — a widget draws its own top row, and a fully transparent window is
click-through, which costs click-to-focus and the right-click menu on empty space.

Drag-to-move therefore comes from the widget body, not a title bar: the host injects a mover into
`NativeWidgetControl` (`SetWindowMover`, internal + `InternalsVisibleTo`), which calls it on
mouse-down unless the press is on an interactive control or a subtree tagged
`NativeWidgetControl.NoDragTag` (`"no-drag"`); a widget can set `MoveWindowOnMouseDownEnabled =
false` and drive it itself.

Collapsing the title bar must **not** hide the overlay window: its `WM_NCHITTEST` hook is the only
provider of the resize edges and the 1px border is the selection affordance — so `ShowTitleBar`
collapses the header strip and zeroes its hit-test band (`WidgetChromeOverlay` `OnWndProc`), and
leaving the 28px fallback active for a collapsed header would park an invisible drag strip over the
widget's top row. Web widgets are unaffected: their title bar is still always on.

## Development data hook

`WidgetSdk/WidgetDev` — `WidgetDev.SimulateData` is a **debug-only** hook so a native widget that
calls a live service can serve generated data instead of refetching on every window open, resume and
refresh tick. The host publishes it once at startup from
`GlobalFeaturesSwitches.SimulateNativeWidgetData` (false in release). A widget must still check the
flag itself before skipping its own I/O, and must check it BEFORE any staleness logic — otherwise
the network is still reached on the "is it stale?" path.

## Trust model

Native widgets run with full trust: a native widget is arbitrary .NET code executing inside the app
with the user's privileges. User widgets prompt once per content hash before running (fail-closed on
edit); built-ins are implicitly trusted. Only install widgets from folders you trust.

## In-app editor

`NativeWidgetEditorWindow` (`Views/AppWindows`) edits a native widget without leaving the app:

- It works on a throwaway draft in `%LocalAppData%\Maktaby\WidgetDrafts\<guid>\` (`nwidget.json`
  plus the C# sources copied from the widget, along with XAML, third-party DLLs, `langs/` and the
  thumbnail). The draft is deleted when the window closes; nothing is written to `UserWidgets`
  until Save.
- Manifest fields and one AvalonEdit tab per source file. The shared AI panel (see
  [`../plans/widget-ai-assistant.md`](../plans/widget-ai-assistant.md)) can read and edit the
  files and compile them.
- **Check** compiles the draft through `NativeWidgetService.GetAssemblyPath` - the same pipeline
  a real load uses, so the diagnostics match. **Run preview** starts the widget in a separate
  `Maktaby.exe --widget-preview <draft>` process after an explicit danger confirmation: a hung or
  crashing plugin cannot take the desktop app down, and the process is killed when the editor
  closes or the preview restarts. That child bypasses the single-instance guard on purpose and its
  `OnExit` returns early, so it never saves the snapshot or restores desktop icons; the editor
  captures it for the assistant with `PrintWindow` (`NativePreviewSession`).
- Save calls `CreateUserWidget`/`UpdateUserWidget`, then offers to trust the new content hash and
  generate its thumbnail. Trust stays an explicit consent, never automatic.

## Known issues

### NativeWidgets post-resume native-memory climb (mitigation shipped, root cause NOT confirmed)

Hard to reproduce: it needs the display driver to actually degrade to WPF render tier 0 on resume,
which does not happen on demand. Working hypothesis — the same stranded-native-memory class as the
wallpaper-engine leak (see [`live-wallpaper.md`](live-wallpaper.md)), reached through WPF/GDI
rather than a frame server: a tier flip under a live `BitmapCache` (and under every `Effect`, which
caches an intermediate surface) can strand those surfaces permanently, and `Suspend()` never
touched them (it only stops plugin timers/animations — the visual tree stays live and keeps being
GDI-rasterized).

Both widget window types route through `Helpers/SoftwareRenderingFallback` (one instance per
window, owned by the window), driven by `WidgetWindow.OnRenderTierChanged(bool)` — override that in
any new widget window; it is a no-op by default, and `App.OnRenderTierChanged` calls it on tier 0 and
again on recovery. `Apply(contentVisual, overlay, software, reevaluateChrome)` does two things and
restores both on recovery:

- it clears every non-null `CacheMode` in the content visual (remembered, so recovery restores
  exactly what was dropped; restore skips elements with no `PresentationSource` so a torn-down
  plugin is never resurrected and its collectible ALC never pinned — hence `ForgetCaches()` on
  plugin swap / WebView2 teardown);
- it freezes the `WidgetChromeOverlay` (`IsFrozen` gates `UpdateChrome` in both windows;
  `SyncSuppressed` gates `OwnerPosChanged`/`OverlayPosChanged`, since every Show/Hide and every
  `SyncFromOwner` re-acquires that window's render surface and a resume DPI-remaps it).

Root each window on its OWN content visual (`PluginVisual` / `WidgetVisual`) — never
`Window.Content`, which is host chrome that is never dropped. `WebWidgetWindow`'s freeze is the
whole story there: `WebWidgetControl.Suspend()` already calls `TrySuspendAsync` (the WebView2
browser process really stops) and the WPF side has no `CacheMode`; the cache drop is still routed
through the shared helper so a future control with one is covered for free. A surviving `Effect`
count in the census is expected — only `CacheMode` is dropped.

**2026-09-28 evidence, and why there is now a SECOND, resume-driven mitigation:** after a long
hibernation, re-showing a hidden NativeClock blew private bytes 849 MB → 3769 MB and GDI 229 →
2362 with a flat managed heap, sustained ~4.5% CPU — and the log showed `OutOfMemoryException` ×23
inside `DUCE.Channel.SyncFlush` ← `HwndTarget.UpdateWindowPos` (the MIL composition channel itself
starving, not managed code) with **zero tier lines anywhere**: the driver reported tier 2 while
stranding render-target memory per frame, so the tier-0 pass above never engaged. The trigger fits
the channel theory exactly: the clock is the only continuously-invalidating visual (10 Hz timer) —
hidden, nothing invalidates and nothing leaks; re-shown, every tick allocates through the degraded
channel.

So `App.xaml.cs` also quiesces on the power-resume broadcast (`SystemEvents.PowerModeChanged` →
`Resume`, the same `PBT_APMRESUMEAUTOMATIC` the engine converges on), independent of tier:
`OnPowerResumeQuiesce` suspends live widget windows + releases their render resources (the same
`Suspend()` + `OnRenderTierChanged(true)` pair) and forces `RenderOptions.ProcessRenderMode` to
`SoftwareOnly` up front (dropping the suspect HW render targets before the post-resume storm of DPI
remaps / re-glues / overlay re-syncs runs); one one-shot 10 s timer (same settle as the engine, NOT
a watchdog) runs `RecoverPowerResume`, which hands the pipeline back to `RenderMode.Default` (safe
at any tier — Default under tier 0 is still software) and resumes exactly what this pass suspended.

Composition with the tier pass: quiesce skips the widget half while `_tierPauseActive` (tier owns
it); recovery while tier-0 is active ADOPTS our suspended list into `_tierSuspendedWidgets` instead
of resuming behind its back (those windows were already suspended when tier-0 arrived, so the tier
pass never listed them — without adoption nobody would resume them); a second resume inside the
settle window recovers first, then quiesces fresh, so nothing is orphaned. Both passes log UNGATED
`Power resume…` lines with `MemoryFragment()` + census (same reasoning as the tier lines).
`ClockWidget.Dispose` also unhooks `Tick`/`Loaded`/`Unloaded` and clears the face `Effect`, so
hide/show cycles (which destroy and recreate the host window every toggle) cannot pin the old tree
+ ALC per cycle.

**Attribution, not proof:** every tier transition logs a census (per-widget `cache`/`fx`/`vis`
counts — the clock now reads `cache:0,fx:1`; any `cache:1` on it after this date means a cache crept
back in).

**2026-09-29 root cause found — it was the `BitmapCache`, and it is gone:** deleting the clock
stopped the leak, a freshly added clock re-leaked, and the cache-less `CalendarWidget` stays flat —
so the leak was never a stale window, it was the cache surface itself: allocated on the render device
present at creation, that device is a zombie after long sleep/hibernation, the cache never hits
again, and every 10 Hz invalidation re-renders + reallocates it with each allocation stranding
driver-side. `ClockWidget` no longer sets `staticLayer.CacheMode` (comment at the site explains
why); per-tick cost without it is just the moved hands + composite via dirty-region tracking, the
face/`DropShadowEffect` only re-render when actually invalidated. Census expectation for the clock is
now `cache:0,fx:1`.

The tier-0 + resume-quiesce machinery above is RETAINED (other/future widgets may still cache, and
the `Effect`/overlay handling still applies) — but a clock-only native-memory climb after this date
means the burner moved elsewhere, not the cache. Tier lines carry a `private=…MB managed=…MB gdi=…
user=…` fragment (`App.MemoryFragment`). Those tier lines are deliberately UNGATED — they fire a
handful of times per driver degradation, and a native-memory incident that only the gated `Health:`
line could evidence would leave a release build with no record at all. The periodic `Health:` line
(also census + memory, once a minute) stays behind `GlobalFeaturesSwitches.EnableHealthSnapshots`,
which is an investigation tool and must stay off in release — do not move the tier-transition data
behind it.

Read these before widening any of this: if private bytes still climb with `cache:0` persisting after
a tier-0 pass, the BitmapCache hypothesis is dead and the cost is in the window surfaces, not the
caches. The census deliberately does **not** count `Storyboard`/`DispatcherTimer` (neither is
reachable from the visual tree and neither is publicly enumerable) — a leaking animation clock shows
up as climbing CPU with a flat census, not a climbing census. `CalendarWidget` already stops its nav
storyboard in `OnSuspend`; keep that in any new animated widget.

## Related

- Widget authoring reference: [`../../docs/native-widgets.md`](../../docs/native-widgets.md)
- Windows, chrome and web widgets: [`windows-and-ui.md`](windows-and-ui.md)
- Wallpaper engine memory constraints: [`live-wallpaper.md`](live-wallpaper.md)
