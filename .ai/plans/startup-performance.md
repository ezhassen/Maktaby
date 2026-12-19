---
status: in-progress
updated: 2026-12-19
read-when: "Working on open startup performance follow-ups, the splash/loading dialog or startup profiling"
---

# Maktaby - startup performance open items

Open work only. The anchor metric is **time to first box visible** (also watch splash-close time and
total since process start). Design rationale lives in `.ai/architecture/`.

Startup timings come from `Helpers/StartupProfiler` in the normal log
(`%TEMP%\Maktaby\Maktaby<date>.log`), written at `Information` only when the log level is raised
(`AppJSettings.LogEventLevel`; release defaults to `Warning`). Measure cold and warm starts
separately, and keep the baseline current after every change.

## Open items

### 1. Re-measure the startup baseline

- [ ] Record cold and warm startup timings before and after each startup change; update the
  baseline used for comparison. The latest baseline is from 2026-10-22 (Release, wallpapers enabled):
  first box painted ~+1.1 s after logger anchor, splash closed ~+3.2 s, total ~3.6 s since process
  start.

### 2. ReadyToRun for the self-contained `full` flavor

- [ ] Enable `<PublishReadyToRun>true</PublishReadyToRun>` for `full` only (no effect on `lean`,
  which uses the installed runtime).
- [ ] A/B cold-start `Startup: startup total` over several launches and measure installer-size cost.

### 3. Localization startup parsing

- [ ] `Loc.Initialize` loads every `.xlf` with `XDocument.Load` on the UI thread at startup even
  though one language is active; measured ~15 ms, so this is low priority unless many more languages
  are added. If needed: parse active language eagerly and others on demand, stream with `XmlReader`,
  or cache parsed dictionaries.

### 4. Data-layer JSON source generation

- [ ] Move reflection-based JSON serialization for `UserSettings` and the desktop snapshot to a
  source-generated `JsonSerializerContext` (in-box, no new package) to remove first-call metadata
  build cost (`JsonHelper.cs`, `JsonSnapshotPersistenceService.cs`).

## Measurement notes

- The startup profiler writes to the global `Serilog.Log` and only when `Information` is enabled;
  phase lines look like `Startup: <phase> at +<ms>ms`, ending in one `Startup: startup total ...`
  summary line.
- The startup anchor is the first mark after `Logging.InitializeDefaultLogger()`; phase offsets are
  relative to logger-ready, while the headline total is since process start.
- No polling watchdogs: keep startup work event-driven and keep timers off idle paths.
