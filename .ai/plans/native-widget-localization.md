---
status: proposal
updated: 2026-10-12
read-when: "Adding localization to native widgets, changing the WidgetSdk localization API or loading plugin langs/ files"
---

# Plan — Native widget (plugin) localization support

Status: **proposed — awaiting review**
Scope: `src/Maktaby.WidgetSdk` (new plugin-facing API) + `src/Maktaby` host wiring.
Reuses the existing Xliff-2.0 runtime loader; no resx, no new packages.

## Goal

Each native widget plugin ships its own translations in a `langs/` subfolder of its
widget folder (`UserWidgets/<slug>/langs/*.xlf` or `NativeWidgets/<slug>/langs/*.xlf`).
The host's `NativeWidgetService` loads them and exposes a per-widget string + flow-
direction API the plugin uses **in code and in its loose XAML**, following the active
app language (the language the user picked in Settings → Language).

## Architecture constraints (from the codebase)

- **`Maktaby.WidgetSdk` is standalone** — BCL + WPF only, no reference to Maktaby. The
  API a plugin calls must therefore live *in the SDK*, not in Maktaby. The SDK cannot
  see `Maktaby.Core`'s `ILocalizationProvider`.
- Plugins load into a **collectible ALC** and implement `INativeWidget`;
  `NativeWidgetControl` (a `UserControl`) is the convenience base most derive from.
- The host instantiates a plugin in `NativeWidgetWindow` (`CreateInstance` →
  `AttachPlugin`, `NativeWidgetWindow.xaml.cs:141/177`) and already injects theme and
  settings there — that is the natural injection point for localization too.
- `NativeWidgetInfo.FolderPath` locates the widget folder; `langs/` sits inside it.
- The app-level `Loc` facade already parses Xliff 2.0, does English fallback, CLDR
  plurals, and exposes `CurrentFlowDirection` + `LanguageChanged`. We reuse the same
  file format so translators learn one format.

## Design

### 1. SDK-side API (new, in `Maktaby.WidgetSdk`)

A small, dependency-free localization surface a plugin derives from `NativeWidgetControl`
(or uses directly if implementing `INativeWidget`):

```csharp
namespace Maktaby.WidgetSdk;

/// Per-widget localization, provided by the host. Null-safe: every member returns a
/// sensible default when the host has not attached one (design time, standalone use).
public interface IWidgetLocalization
{
    string Get(string key, params object?[] args);   // key -> current language, English fallback, [key] last
    string Plural(string key, int count, params object?[] args);
    System.Windows.FlowDirection FlowDirection { get; }   // LTR/RTL of the active language
    event Action? LanguageChanged;                         // re-translate on live switch
}
```

`NativeWidgetControl` gains:

```csharp
// Host calls this right after construction (before/at Visual). Idempotent.
internal void SetLocalization(IWidgetLocalization? loc);   // internal: host-only seam

// Plugin-facing (protected):
protected string L(string key, params object?[] args) => _loc?.Get(key, args) ?? Fallback(key);
protected string LPlural(string key, int count, params object?[] args) => ...;
protected System.Windows.FlowDirection ContentFlowDirection => _loc?.FlowDirection ?? LeftToRight;

// A markup extension in the SDK so loose XAML works:
//   <TextBlock Text="{sdk:Loc Today}" />
public class LocExtension : MarkupExtension { public string Key {get;set;} ... }   // resolves via the active control's IWidgetLocalization
```

**Key problem to solve in design**: a markup extension in loose XAML has no reference to
*which* `NativeWidgetControl` instance owns it. Two options:

- **(A) Ambient/current-control**: `NativeWidgetControl` sets a thread-static (UI-thread)
  "current localization" while its constructor builds the visual, so `{sdk:Loc …}`
  extensions parsed during that construction resolve against it. Simple, but fragile if a
  plugin builds visuals lazily/off the ctor.
- **(B) Post-parse walk** (recommended): `{sdk:Loc Key}` is a `MarkupExtension` that
  returns a placeholder string at parse time and records `(element, property, key)` via
  `IProvideValueTarget`. `SetLocalization` (host, right after ctor) walks the recorded
  targets, resolves each key, sets the value, and subscribes to `LanguageChanged` to
  re-push on a live switch. This mirrors exactly how the host's own `{loc:LocKey …}`
  already works, so behavior is consistent and live-switching comes for free.

We go with **(B)**, reusing the proven pattern.

### 2. XLF format for a plugin

Same Xliff 2.0 subset the host uses, with the same reserved `meta.*` units:

```
UserWidgets/analog-clock/
  nwidget.json
  AnalogClock.dll
  langs/
    en.xlf      (source; meta.name = "English", meta.flowdirection = LeftToRight)
    ar.xlf      (target; meta.flowdirection = RightToLeft)
```

```xml
<xliff version="2.0" srcLang="en" trgLang="ar">
  <file id="ar">
    <unit id="meta.flowdirection"><segment><source>RightToLeft</source><target>RightToLeft</target></segment></unit>
    <unit id="Today"><segment><source>Today</source><target>اليوم</target></segment></unit>
  </file>
</xliff>
```

- Lookup: active app language → `en.xlf` (plugin's own English) → `[key]`. A plugin's
  translations are independent of the host's; a missing language simply falls back to the
  plugin's English (or the key).
- **FlowDirection**: if the plugin's `langs/<active>.xlf` declares `meta.flowdirection`,
  it wins; otherwise the widget inherits the **host app language's** direction. A plugin
  that ships no `langs/` at all just follows the host language and shows its built-in
  (untranslated) strings — never blocks loading.
- Plurals + culture-aware formatting reuse `PluralRules` / the current culture, same as
  the host.

### 3. Host wiring (`Maktaby`)

- `NativeWidgetService` gains `IWidgetLocalization LoadLocalization(NativeWidgetInfo info,
  string activeLanguageCode)`:
  - scans `<FolderPath>/langs/*.xlf`, parses them (reuse `XlfDocument` + a tiny per-widget
    resolver — the Core `LocalizationProvider` is host-app-wide, so the widget gets its own
    lightweight instance scoped to its folder),
  - resolves the active language code from the app's current `LanguageInfo.Code`,
  - returns an `IWidgetLocalization` implementation (`WidgetLocalization` in
    `Core/Services`, pure .NET).
- `NativeWidgetWindow.AttachPlugin` (right where it already calls `ApplyThemeToPlugin`)
  calls `plugin` localization injection:
  ```csharp
  if (plugin is NativeWidgetControl nc)
      nc.SetLocalization(_widgetService.LoadLocalization(_info, Loc.Current?.Code));
  ```
  and the host's `Loc.LanguageChanged` re-injects / the widget's own
  `LanguageChanged` re-translates its visual. (Widgets are Containers — text only, no
  FlowDirection at window level; the *plugin's own content* may still flip if its xlf
  declares RTL, via `ContentFlowDirection`, which is the plugin's choice.)
- Expose the loader through `INativeWidgetService` so the window resolves it via DI.

### 4. Built-in widgets

Convert `NativeClock` and `CalendarWidget` to the new API as the reference
implementations (they already ship as the docs' reference plugin):
- add `langs/en.xlf` + `langs/ar.xlf` to each built-in folder,
- replace hardcoded strings (e.g. CalendarWidget's "Go to today") with `L("…")` /
  `{sdk:Loc …}`.
- CalendarWidget's "Go to today" (currently the one hardcoded plugin string) becomes the
  worked example in `docs/native-widgets.md`.

### 5. Docs

Extend `docs/native-widgets.md` with a "Localization" section: folder layout, xlf format,
`L()` / `{sdk:Loc …}` / `ContentFlowDirection`, the reserved `meta.*` units, fallback
rules, and the live-switch contract.

## Work breakdown (in order)

1. SDK: `IWidgetLocalization` + `LocExtension` + `NativeWidgetControl` localization
   members (`SetLocalization`, `L`, `LPlural`, `ContentFlowDirection`, post-parse walk).
2. Core: `WidgetLocalization` (pure .NET, per-folder xlf loader/resolver) +
   `INativeWidgetService.LoadLocalization`.
3. Host: inject in `AttachPlugin`; wire `LanguageChanged` re-translate.
4. `langs/` files + code conversion for `NativeClock` and `CalendarWidget`.
5. `docs/native-widgets.md` localization section.
6. `dotnet build Maktaby.slnx` warning-light; verify: switch app language → a placed
   native widget re-translates its labels live; plugin with no `langs/` still loads and
   follows host direction; RTL plugin content flips when its xlf declares it.

## Open questions for you

1. **Widget content FlowDirection** — should a plugin's *content* be allowed to flip RTL
   (when its xlf says so), or must widget content stay LTR like the host's Containers?
   Default: plugin opts in via `meta.flowdirection`; otherwise follows host language.
2. **Fallback language file** — must a plugin ship `en.xlf`, or is a single `ar.xlf`
   (no English) acceptable? Default: `en.xlf` expected as the reference; a plugin without
   it still loads (keys show `[key]` until it has a matching language).
3. **Built-in widgets now or later** — convert NativeClock/CalendarWidget in this change,
   or land the SDK+host plumbing first and convert them after? Default: include them, they
   are the reference implementation and the docs example.
