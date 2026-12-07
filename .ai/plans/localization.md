---
status: proposal
updated: 2026-10-12
read-when: "Implementing runtime localization, the {loc:...} markup extension, live language switching or RTL flow direction"
---

# Plan — Multi-language support (.xlf at runtime, markup extension, Arabic first)

Status: **proposed — awaiting review**
Scope: WPF app in `src/Maktaby` (+ the two Shared dialogs). No resx, no satellite
assemblies, no NuGet additions.

## Decisions (from review)

1. **Xliff 2.0** format (not 1.2).
2. Keys readable hierarchical: `Section.Settings.Appearance`.
3. Missing Arabic key → English fallback text.
4. **Live language switch**: already-open windows re-translate on the fly.
5. **User-supplied translations**: users may drop their own `*.xlf` into a
   `Localizations/` (or `Langs/`) folder next to the exe — both names scanned,
   `Localizations` first. Shipped translations stay in `Languages/` (Content,
   copied to output).
6. **Views/Containers**: text only (tooltips etc.), **no FlowDirection** anywhere in
   those windows.
7. **Views/AppWindows**: full text + **FlowDirection on window content** (never the
   window itself, never the title bar).
8. **Dialogs** (`DialogMessageBox` and the shared `WindowExceptionHandler`) also get
   translated text **and** content-level FlowDirection.

## Design

### 1. Files & folder layout

```
src/Maktaby/Localization/
  Loc.cs                      static facade: Get / Get(format args) / Plural / Current /
                              ApplyFlowDirection / LanguageChanged event / SetLanguage
  XlfDocument.cs              Xliff 2.0 reader (System.Xml.Linq, BCL only)
  Language.cs                 metadata for one language (code, display name, FlowDirection)
  LanguageRegistry.cs         discovers Languages/*.xlf + Localizations|Langs/*.xlf
  PluralRules.cs              CLDR plural categories (one/other/few/many/two/zero)
  LocExtension.cs             markup extension {loc:Key ...} / {loc:Plural ...}
  LocConverter.cs             IValueConverter for ViewModel-bound strings
src/Maktaby/Core/Interfaces/
  ILocalizationProvider.cs    Core contract
src/Maktaby/Core/Services/
  LocalizationProvider.cs     implementation; App-registered singleton (pure .NET)
src/Maktaby/Languages/
  en.xlf                      source language, complete
  ar.xlf                      Arabic, complete, meta.flowdirection = RightToLeft
```

Runtime lookup order for a string:

1. current language XLF, else
2. `en.xlf`, else
3. `[key]` (visible in dev; never crashes a label).

XLF files are **Content → CopyToOutputDirectory=PreserveNewest** (same pattern as
`WebWidgets/**`), so they land in `bin` and the installer's `recursesubdirs` picks
them up with no `.iss` change. `Languages/` ships complete translations; the
user-facing `Localizations/` folder is scanned at startup and can override/extend.

### 2. XLF 2.0 format (subset we read)

```xml
<?xml version="1.0" encoding="utf-8"?>
<xliff version="2.0" xmlns="urn:oasis:names:tc:xliff:document:2.0"
        srcLang="en" trgLang="ar">
  <file id="ar">
    <!-- Reserved unit ids: meta.flowdirection (LeftToRight|RightToLeft), meta.name (display name) -->
    <unit id="meta.flowdirection"><segment><source>RightToLeft</source><target>RightToLeft</target></segment></unit>
    <unit id="meta.name"><segment><source>Arabic</source><target>العربية</target></segment></unit>
    <unit id="Section.Settings.Appearance"><segment><source>Appearance</source><target>المظهر</target></segment></unit>
    <unit id="Tray.ResetConfirm"><segment><source>…</source><target>…</target></segment></unit>
    <!-- Plural: one target per CLDR category, "category|text" segments in source AND target -->
    <unit id="Boxes.Count"><segment>
      <source>one|{0} box|other|{0} boxes</source>
      <target>zero|لا توجد صناديق|one|صندوق واحد|two|صندوقان|few|{0} صناديق|many|{0} صندوق|other|{0} صندوق</target>
    </segment></unit>
  </file>
</xliff>
```

- `id` on `<unit>` is the key (readable, stable, greppable).
- `meta.flowdirection` / `meta.name` reserved.
- Plurals: `Loc.Plural("Boxes.Count", 3)` selects the target segment whose category
  matches `PluralRules.GetCategory(culture, n)`, then formats `{0}` with the current
  culture (Arabic-Indic digits when the culture asks for them).
- Culture-aware formatting is automatic: `string.Format(CultureInfo.CurrentCulture, …)`.
  Existing `IValueConverter`s already receive `culture`, so bindings format natively.

### 3. Live switching — how it actually re-translates

A parse-time `{loc:Key}` caches its string; a live switch must re-run the extension.
The mechanism:

- `LocExtension` resolves the key at parse time **and subscribes to
  `Loc.LanguageChanged`**; on the event it re-resolves and pushes the new string onto
  the target property. The extension instance stays reachable from the property's
  binding scope, so it survives for the window's life. This keeps every XAML author
  point unchanged while making the switch live.
- `Loc.LanguageChanged` fires after `SetLanguage` completes; handlers re-translate:
  - markup extensions (self-service, above),
  - ViewModel strings bound through `LocConverter` re-evaluate on the event,
  - code-side labels (tray menu `Header`s, box context menu headers, dialog button
    text set in constructors) are re-applied by small `LanguageChanged` handlers at
    the few code sites.
- New windows opened after the switch pick up the current language at parse time.

### 4. FlowDirection — per surface, never Window-level

`Language.FlowDirection` comes from `meta.flowdirection` (default `LeftToRight`).
One implementation, `Loc.ApplyFlowDirection(DependencyObject root)`, walks the
**content subtree** and sets `FlowDirection` on content elements. It **never** sets
it on the Window, never on `Window.Content` root chrome the desktop-band glue depends
on, and never on layout/drag elements (box header strip, snap grips, resize border,
tab strip — drag math is coordinate-based).

Applied per surface:

| Surface | Text | FlowDirection |
|---|---|---|
| `Views/AppWindows/*` (Settings, About, WidgetsList, WidgetSettings, WidgetData, UpdatePrompt, LogViewer, PerformanceMonitor) | yes | yes — content only, in `OnLoaded` + on `LanguageChanged` |
| `Views/Containers/*` (BoxContainerWindow, WebWidgetWindow, NativeWidgetWindow, WidgetChromeOverlay) | yes (tooltips etc.) | **never** |
| `Views/Dialogs/*` + `Maktaby.Shared` dialogs (`DialogMessageBox`, `WindowExceptionHandler`) | yes | yes — content only |
| Tray menu (`Controls/TrayIconUI.xaml`) + box context menu | yes | no (shell chrome) |

The Shared dialogs (Maktaby.Shared does not reference Maktaby) get text + flow
direction through the same provider: they resolve the `ILocalizationProvider` from
`App.Services` (Maktaby registers the singleton in `App.xaml.cs ConfigureServices`),
or fall back to English when the host has not registered it (Shared is also usable
standalone). Wired in `DialogService`/`DialogMessageBox` and the exception window.

### 5. Settings & persistence

- `UserSettings.Language` (`string?`, `[Category("General"), DefaultValue(null)]`;
  null = follow OS UI culture, `en` when it has no translation).
- New **Language** row in Settings → **Appearance** (existing section, no new
  category): ComboBox bound to `Loc.AvailableLanguages` (display names from
  `meta.name`), **applies live** on selection and persists through the existing
  `Save()` path.
- Reset-to-default wiring follows the existing `ResetToDefaultCommand` +
  `DefaultValueAttribute` pattern; VM property named `Language` (same rule as
  `UpdateChannel` — the name must match the model).
- `App.ApplyLanguage(string?)` mirrors `App.ApplyTheme`: sets
  `CultureInfo.CurrentCulture/CurrentUICulture`, loads the language, raises
  `Loc.LanguageChanged`. Called at startup after `ISettingsService.Load()` and from
  the Settings VM (live).

### 6. Layering (per AGENTS.md)

- `Core/Interfaces/ILocalizationProvider.cs` + `Core/Services/LocalizationProvider.cs`
  (pure .NET: XLF parse, string resolve, plural rules, culture, flow-direction
  metadata). No WPF types in Core.
- `Localization/Loc.cs` (Maktaby, WPF): thin static facade over the injected
  provider + FlowDirection walk + markup extension. Registered in
  `App.xaml.cs ConfigureServices` behind the Core interface.
- `LocExtension` / `LocConverter` in `Maktaby.Localization` (WPF).

## Work breakdown (in order)

1. `ILocalizationProvider` (Core) + `LocalizationProvider`, `XlfDocument` (2.0),
   `Language`, `LanguageRegistry`, `PluralRules` — pure .NET.
2. `Maktaby.Localization`: `Loc` facade, `LocExtension` (with live re-translate),
   `LocConverter`, `ApplyFlowDirection`.
3. `Languages/en.xlf` — complete key inventory (all shipped XAML strings + code-side
   dialog/tray strings).
4. `Languages/ar.xlf` — full Arabic translation, `meta.flowdirection=RightToLeft`.
5. DI + `App.ApplyLanguage` at startup; `UserSettings.Language`.
6. Settings UI: Language ComboBox (live apply + persisted), VM property.
7. Convert shipped XAML + code strings to `{loc:Key}` / `Loc.Get`:
   - ~330 literal strings across 18 XAML files (SettingsView 68, PerformanceMonitor 60,
     BoxContainerWindow 31, TrayIconUI 31, WidgetDataWindow 33, WidgetsList 13,
     ColorPicker 12, LogViewer 10, others),
   - ~30 code sites: dialog titles/contents (`SettingsView.xaml.cs`, `BoxContainerWindow.xaml.cs`,
     `App.xaml.cs` tray actions, `WpfUpdateUi`, `WidgetDataWindow`, `WidgetsListWindow`,
     `ContainerHideHint`),
   - dialog button defaults ("OK", "Cancel", "Delete", "Reset", "Yes") in
     `DialogService` + `DialogMessageBox`, and the exception window's buttons.
8. FlowDirection: AppWindows content roots + both Shared dialogs; Containers get
   none (text only).
9. `dotnet build` warning-light; verify with Arabic selected: strings translated,
   live switch re-translates an open Settings window, RTL content, box drag/snap
   unaffected, missing key shows `[key]`, user xlf in `Localizations/` picked up.
