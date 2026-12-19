---
status: implemented
qa: pending
updated: 2026-12-19
read-when: "Changing build.ps1, installer.iss, release.yml, asset naming, the updater's installer selection or the Arabic website"
---

# Plan — Multilingual installer, self-contained "full" build, ARM64, Arabic website

Status: **proposed — awaiting review**
Scope: `build.ps1`, `installer.iss`, `.github/workflows/release.yml`, `ci.yml`, the in-app
updater (`Core/Services/UpdateService.cs`), `website/`, `docs/releasing.md`, `README.md`,
`AGENTS.md`. No new NuGet packages, no new projects, no changes to the WPF localization
runtime (`.xlf` plumbing already ships complete `en` + `ar`).

## Goal

One tag publishes **four** installers, and the app, the installer, the release page and the
website all agree on their names, languages and architectures.

| Asset | Size (est.) | Needs .NET 10 Desktop Runtime? | Runs on |
| --- | --- | --- | --- |
| `Maktaby-{version}-x64-setup.exe` | ~15 MB | yes | x64 (and ARM64 via emulation) |
| `Maktaby-{version}-x64-setup-full.exe` | ~80 MB | **no** | x64 |
| `Maktaby-{version}-arm64-setup.exe` | ~15 MB | yes (ARM64 build) | ARM64 |
| `Maktaby-{version}-arm64-setup-full.exe` | ~80 MB | **no** | ARM64 |

Plus: installer wizard speaks English **and Arabic**; `Maktaby-latest-x64-setup.exe` is
**no longer published**; `https://ezhassen.github.io/Maktaby/?lang=ar` serves the full RTL
Arabic translation on the same single site page (English is the default).

## Decisions (confirmed)

1. **Both flavors ship.** Lean keeps the current asset name byte-for-byte
   (`Maktaby-{version}-x64-setup.exe`) so existing links, the winget manifest and the
   updater's exact-match path keep working. Full is additive and carries `-full`.
2. **Not single-file.** `--self-contained true` with the ordinary directory layout. Single-file
   would fight the collectible-ALC plugin loading and WebView2's native loader for no user
   benefit; the size problem is solved by trimming `runtimes/` (Phase 3).
3. **ARM64 is first-class**, not experimental. Same features, same self-contained option.
4. **One `AppId`** for all four assets, so an ARM64 setup replaces an x64 install in place.
   (Must be verified — see Risk R3.)
5. **Installer language comes from Inno's official Arabic translation**
   (`compiler:Languages\Arabic.isl`), auto-detected from the OS UI language, overridable via
   the existing `ShowLanguageDialog=auto`.
6. **Arabic website = one page with `?lang=ar`** — `index.html` holds the English markup by
   default; `assets/js/locale.js` fetches `assets/lang/ar.html` and swaps the body, `lang`,
   `dir="rtl"` and head metadata before `main.js` boots. A plain `<a>` language switcher
   links `?lang=ar` / `?lang=en` (a shareable URL), with reciprocal `hreflang` and one sitemap
   entry. The old `index.ar.html` URL remains as a redirect to `?lang=ar`.
7. **The updater becomes flavor-aware** and must land *before* the asset matrix ships
   (Phase 1 is first for a reason — see Risk R1).

---

# Phase 1 — Asset naming contract + flavor-aware updater (no build changes yet)

Everything else depends on the app agreeing on what a "full" install is.

### 1.1 Define the flavor at runtime
New `src/Maktaby/Core/Services/InstallFlavor.cs` (pure .NET, no UI):

```csharp
public enum InstallFlavor { Lean, Full }
public static class InstallFlavorInfo
{
    public static InstallFlavor Current { get; }        // Full when self-contained
    public static string AssetSuffix(InstallFlavor f);  // "-setup.exe" / "-setup-full.exe"
}
```

Detection: `RuntimeInformation.FrameworkDescription` starts with `.NET ` → framework-dependent
(Lean); it equals `.NET Framework` / carries an OS version string → Full. Cheap, allocation-free,
computed once (`static readonly`), and it is exactly the difference the two publishes make.
Cross-check with `AppContext.GetData("APP_CONTEXT_DEPS_FILES")` being non-empty.

### 1.2 Teach `UpdateService` to parse `<arch>` + `<flavor>` out of an asset name
`src/Maktaby/Core/Services/UpdateService.cs`:

- Replace the single `InstallerAssetSuffix = "-setup.exe"` constant with the pair from 1.1 and a
  small parser producing `(Architecture?, InstallFlavor?)` — reuse the existing `TokenFor`
  separator logic (`UpdateService.cs:258-270`) so `1.0.3` is never read as an arch.
- New selection order in `SelectInstaller` (`UpdateService.cs:216-242`):
  1. exact `{arch} + {flavor}` — what this install needs;
  2. exact `{arch}`, other flavor — a lean install may be offered the full one and vice versa;
  3. any arch-tagged `.exe` for this architecture — the legacy `Maktaby.1.0.32-beta-x64.exe`
     naming, unchanged;
  4. a single un-tagged `.exe`, only when it is unambiguously the only one;
  5. nothing.
- Keep the existing doc-comment ordering rationale ("picking the wrong one is worse than picking
  none") and extend it with the flavor rule: **never silently flip a user's flavor** when an
  exact match exists.
- Update the `CheckAsync` diagnostic at `:152` to name the flavor it wanted.

### 1.3 Silent-install language (optional, do it — one line)
`Helpers/UpdateInstaller.cs:255-271` `Launch` appends `/LANG=ar` when
`Loc.CurrentFlowDirection == FlowDirection.RightToLeft`. Inno accepts `/LANG=<name>`; it only
matters if the update path ever shows UI (it currently does not), so this is belt-and-braces.

### 1.4 Verify
- `dotnet build src/Maktaby/Maktaby.csproj`.
- Manual: point `SelectInstaller` at a fake asset array (add a temporary xunit-free check, or
  exercise it through the existing design-time data in `Views/AppWindows/DesignTimeData.cs:106`
  and `WPFServices/UpdateManager.cs:744` — update those two fixture names to the new convention).
- Confirm a lean x64 install does **not** pick `-setup-full.exe` when both are on the release.

---

# Phase 2 — `build.ps1` + `installer.iss` parameterization

### 2.1 Rename and widen the generated include
`BuildVersion.inc` (git-ignored, `.gitignore:367`) currently carries only the version and is
written by `build.ps1:214-215`. Rename to **`BuildTarget.inc`** and have it carry the whole
target contract (still generated, still git-ignored, still ASCII):

```cpp
#define MyAppVersion  "1.0.33-beta.1"
#define MyRuntime     "win-x64"      // full RID
#define MyArch        "x64"          // asset-name token
#define MyFlavor      "lean"         // lean | full
#define MyAssetName   "Maktaby-1.0.33-beta.1-x64-setup.exe"
#define MyOutputDir   "D:\...\Maktaby\Installer"   // absolute, machine-generated
#define MyPublishDir  "src\Maktaby\bin\Publish\win-x64-lean"
```

Call sites to update: `build.ps1:214-215` (writer), `installer.iss:6` (`#include`),
`.gitignore:367`.

> **Why absolute `MyOutputDir`:** `OutputDir=..\..\..\..\Installer` (`installer.iss:47`) is four
> levels up from `SourceDir`, which is why it lands in the repo folder only by Inno's resolution
> rule. Once `SourceDir` gains a `{rid}-{flavor}` segment the count changes, and CI's installer
> discovery searches only `$GITHUB_WORKSPACE` (`release.yml:153-157`). Make it absolute and the
> trap disappears.

### 2.2 `build.ps1`
- Add `[ValidateSet('lean','full')] [string]$Flavor = 'lean'`; derive `-SelfContained` from it
  and keep `-SelfContained` as an override (error if both contradict — or just drop
  `-SelfContained` and make `-Flavor` the only switch; cleaner).
- Publish dir becomes `src\Maktaby\bin\Publish\$Runtime-$Flavor` (`build.ps1:54, 104`), so the
  four targets never clobber each other and a local publish can't leak into another target's
  installer.
- `Publish-Project` (`:144-242`): pass `--self-contained true|false` from `$Flavor`; keep
  `--runtime $Runtime`.
- Post-publish **trim** step (Phase 3's rule) lives here, before `iscc` runs.
- Write `BuildTarget.inc` after the publish, when `Get-BuiltExeVersion` (`:108-119`, retargeted
  to the new publish dir) has read the real `ProductVersion`.
- **Flavor assertion** for `full`: read `Maktaby.runtimeconfig.json` and fail unless
  `includedFrameworks` is present. This makes a fat-fingered `--self-contained false`
  impossible to ship silently.
- Update the success message to print the exact `MyAssetName` that will be produced.

### 2.3 `installer.iss`
- `SourceDir=src\Maktaby\bin\Publish\{#MyRuntime}-{#MyFlavor}` (`:59`).
- `OutputDir={#MyOutputDir}` (`:47`).
- `OutputBaseFilename={#MyAssetBase}` (`:48`) — the name already contains `.exe`-less base, e.g.
  `Maktaby-1.0.33-beta.1-x64-setup`. **No spaces**, so the release workflow no longer renames
  anything (removes the `%20` reasoning in `release.yml:175-177`).
- `VersionInfoDescription={#MyAppName} setup` is fine as-is; consider appending the flavor
  (`... setup (self-contained)`) so `Programs and Features` distinguishes two installs of the
  same AppId on one machine.
- **Architecture gating** (new `ArchitecturesAllowed`):
  - `win-x64` → `ArchitecturesAllowed=x64compatible`, `ArchitecturesInstallIn64BitMode=x64compatible`
  - `win-arm64` → `ArchitecturesAllowed=arm64`, `ArchitecturesInstallIn64BitMode=arm64`
  Drive both from `#define`s in `BuildTarget.inc`. Note `x64` alone is **deprecated** in Inno
  6.3+ (compiler warning, silently becomes `x64os` = "x64 Windows only"); `x64compatible` is
  the identifier that also matches ARM64 Windows 11 emulation, which is what we want for the
  x64 asset. Adding `ArchitecturesAllowed` where there was none is a deliberate behaviour change:
  a wrong-arch setup now refuses with Inno's own message instead of installing an app that
  cannot start.
- **`[Languages]`** (new section, after `[Setup]`):
  ```ini
  [Languages]
  Name: "en"; MessagesFile: "compiler:Default.isl"
  Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
  ```
  `Arabic.isl` is an official Inno Setup translation (added in 6.5.0) — confirmed present at
  `C:\Program Files (x86)\Inno Setup 6\Languages\Arabic.isl`, and it already declares
  `RightToLeft=yes` + `LanguageID=$0401`, so the whole wizard mirrors. The existing
  `ShowLanguageDialog=auto` (`:52`) becomes live with no further change.
- **`[CustomMessages]`** (new section) for the two hardcoded English checkbox captions at
  `installer.iss:185` and `:195`:
  ```ini
  [CustomMessages]
  en.LaunchMaktaby=Launch Maktaby
  en.StartupMaktaby=Start Maktaby on Windows startup
  ar.LaunchMaktaby=تشغيل مكتبي
  ar.StartupMaktaby=بدء تشغيل مكتبي مع بدء تشغيل ويندوز
  ```
  and in `[Code]`:
  ```pascal
  LaunchCheckBox.Caption := ExpandConstant('{cm:LaunchMaktaby}');
  StartupCheckBox.Caption := ExpandConstant('{cm:StartupMaktaby}');
  ```
  Everything else on the wizard (Welcome, Ready, Installing, Finish, prompts) comes from the
  `.isl` automatically. Keep `AppName`, `DefaultGroupName` and the shortcut names Latin —
  "Maktaby" is a brand, not a word to translate.
- `[Files]` `Excludes` (`:73`) gains nothing; keep `createdump.exe` (self-contained ships it).

### 2.4 Verify (all on this machine, `iscc` is at `C:\Program Files (x86)\Inno Setup 6\`)
```powershell
.\build.ps1 -Action Publish -Runtime win-x64  -Flavor lean
.\build.ps1 -Action Publish -Runtime win-arm64 -Flavor full
```
- Both produce exactly `Installer\Maktaby-<version>-x64-setup.exe` and
  `Installer\Maktaby-<version>-arm64-setup-full.exe`.
- Launch each and step through the wizard in English and (via the language dialog) Arabic —
  confirm the RTL mirroring, the checkbox captions, and that Install/Finish work.
- Run `Setup uninstaller` from each and confirm the app is removed and the HKCU Run value
  cleaned up (`CurUninstallStepChanged`, `:275-281`).

---

# Phase 3 — Make "full" actually mean full (size + correctness)

The whole point of `-full` is "no .NET prerequisite", and the naive self-contained publish is
both too big and full of dead weight.

### 3.1 Measure first
```powershell
dotnet publish src/Maktaby/Maktaby.csproj -c Release -r win-x64 --self-contained true `
  -o .\bin\probe-full
```
Record the tree: root size vs `runtimes/**` size, and which files under `runtimes/` exist. Expect
the runtime-specific `runtimes\win-x64\lib\**` managed assemblies and
`runtimes\{win-x86,win-x64,win-arm64}\native\WebView2Loader.dll` to dominate. (Today's
framework-dependent installer already ships **all four** loader copies — `installer.iss:73`
packs the tree recursively with no exclusion.)

### 3.2 Trim rule in `build.ps1` (post-publish, before `iscc`)
- **full**: delete `runtimes\` wholesale, then assert the root still has `Maktaby.exe`,
  `Maktaby.dll`, `*.runtimeconfig.json` (with `includedFrameworks`) and every native DLL the
  publish listed. If the SDK ever does flatten into root but keeps `runtimes\<rid>\lib`, only
  delete the foreign-RID subfolders — the rule is *delete what the root already has*, not
  *delete everything*.
- **lean**: delete `runtimes\` except `runtimes\<rid>\native\WebView2Loader.dll`; the root copy
  of `WebView2Loader.dll` is what the apphost loads, the folder copy is dead weight.
- Print before/after sizes so the number is visible in CI logs.

### 3.3 Optional size trims (decide after measuring 3.1)
- `<SatelliteResourceLanguages>en;ar</SatelliteResourceLanguages>` in `Maktaby.csproj` drops
  the `cs de es fr it ja ko pl pt-BR ru tr zh-Hans zh-Hant` satellite folders that ship today
  (Roslyn + ServiceModel). Keeping `ar` makes .NET's own exception text follow the app language.
  Verify the Roslyn collectible-ALC plugin compilation still works after the trim.
- No `PublishReadyToRun` (adds ~30 MB for a few seconds of startup).

### 3.4 Verify
- Copy each trimmed publish folder to a clean machine (or a VM without .NET) and launch
  `Maktaby.exe` for the **full** build: it must start with no runtime installed, create a Box,
  and load a native widget (proves the collectible ALC + Roslyn path survived the trim) and a
  web widget (proves `WebView2Loader.dll` survived).
- The **lean** build must still start on a machine with the .NET 10 Desktop Runtime.

---

# Phase 4 — `release.yml`: four assets, no alias

### 4.1 Restructure the job
Single `release` job today (`:40-302`) → three jobs:

| Job | Runs on | Does |
| --- | --- | --- |
| `validate` | windows-latest | existing "Classify version" (`:46-70`) + checkout + "Enforce branch policy" (`:85-102`); outputs `tag`, `version`, `prerelease`, `channel`, `branch` |
| `build` (matrix) | windows-latest ×4 | checkout `fetch-depth: 0`, setup-dotnet, Inno, `build.ps1 -Action Publish -Runtime … -Flavor …`, hash, upload artifact |
| `release` | ubuntu-latest | compose notes, `gh release create` with 4 assets |

Matrix:
```yaml
strategy:
  fail-fast: false
  matrix:
    include:
      - { rid: win-x64,  arch: x64,  flavor: lean }
      - { rid: win-x64,  arch: x64,  flavor: full }
      - { rid: win-arm64, arch: arm64, flavor: lean }
      - { rid: win-arm64, arch: arm64, flavor: full }
```
`fail-fast: false` so one failing target still tells you about the other three. Per-leg
`timeout-minutes: 45` (a self-contained publish plus `lzma2/max` solid compression of ~80 MB is
the slow leg).

Classification lives in exactly one place now, so the version string used by the notes, the
filenames and MinVer cannot drift.

### 4.2 Per-leg collect (replaces `:144-196`)
The installer name is now deterministic, so discovery becomes an exact-path lookup:
```powershell
$name = "Maktaby-$env:VERSION-${{ matrix.arch }}-setup${{ matrix.flavor == 'full' && '-full' || '' }}.exe"
$installer = Join-Path $env:GITHUB_WORKSPACE "Installer\$name"
```
Keep the loud-failure safeguard (`release.yml:159-168`) — reword it: "iscc ran but produced a
differently-named exe" vs "iscc was never on PATH". Emit `size_mb`, `sha256`, `path` per leg.

### 4.3 Delete the `latest` alias completely
- `:184-189` — the `$stableName` byte-identical copy.
- `:210-212` — the `stable` path normalisation.
- `:250-255` — the notes paragraph and the `/releases/latest/download/…` URL.
- `:285-293` — the conditional `assets+=("${{ steps.paths.outputs.stable }}")`.
- The comment blocks at `:175-177` and `:285-289` that explain them (they would otherwise
  describe a mechanism that no longer exists).

> **Consumer check:** `/releases/latest/download/Maktaby-latest-x64-setup.exe` is referenced
> only in `docs/releasing.md:97,100` (Phase 7). The website never used it — `main.js` builds
> links from the API. The winget workflow downloads the *versioned*
> name, so it is unaffected.

### 4.4 Release notes (replaces `:223-271`)
- A **download table**: 4 rows (`asset`, size, architecture, prerequisites), markdown table
  generated in bash from the four legs' outputs.
- One **SHA-256 block** listing all four.
- Requirements paragraph rewritten: Windows 10 2004 (19041)+ / Windows 11, **x64 or ARM64**;
  *full* needs nothing extra, *lean* needs the .NET 10 Desktop Runtime **matching the
  architecture**; WebView2 Evergreen for web widgets/wallpapers on both.
- A **Languages** line: "The installer is available in English and Arabic."
- Keep the UAC/tray note and the `### Changes` + `generate-notes` merge unchanged.

### 4.5 Artifact upload (`:215-221`)
`name: maktaby-installer-${{ matrix.arch }}-${{ matrix.flavor }}`, 30-day retention,
`if-no-files-found: error`.

### 4.6 `ci.yml`: keep ARM64 from rotting
Add a second lightweight job so an ARM64-specific break is caught on every PR, not at tag time:
```yaml
build-arm64:
  runs-on: windows-latest
  steps: checkout(fetch-depth 0) → setup-dotnet → dotnet build src/Maktaby/Maktaby.csproj -r win-arm64 -c Release
```
(A full 4-way publish matrix on PRs would cost more CI minutes than it is worth; the release
matrix is where the real publish happens.)

### 4.7 Verify
Tag a `-beta.1` from `develop`, confirm: 4 assets on the release with correct names/sizes/hashes,
no `Maktaby-latest-*` anywhere, notes table correct, beta published as pre-release, and
`docs/releasing.md`'s tag table still matches.

---

# Phase 5 — Website: Arabic locale, RTL, and honest downloads

The site is one hand-written `website/index.html` + `main.js` + `styles.css`, no bundler. Keep it
that way.

### 5.1 `website/assets/lang/ar.html` + `website/assets/js/locale.js`
Full Arabic translation of the site: hero, 9 feature cards, 6 screenshots + captions,
"how it works" + gestures table, install section, 7 FAQ entries, CTA, footer. Reuse the existing
Arabic glossary from `src/Maktaby/Langs/ar.xlf` (`Tray.*`, `Section.Settings.*`, `Dialog.*`) so
the site and the app speak identically.

`index.html` stays the single page and the English default. When `?lang=ar` is present,
`locale.js` (loaded before `main.js`) fetches `assets/lang/ar.html`, parses it, and swaps:
- `html` `lang="ar"` + `dir="rtl"`.
- `<title>`, `meta description`, `og:title` / `og:description` / `og:image:alt` / `og:locale`,
  `og:locale:alternate` → `en_US`.
- `canonical` and `og:url` → `https://ezhassen.github.io/Maktaby/?lang=ar`.
- JSON-LD (`application/ld+json`) with Arabic `description` / `featureList`, `inLanguage: "ar"`
  and URL `?lang=ar`.
- The body (excluding scripts; `main.js` boots only after the locale promise resolves).
`html.locale-loading` hides the English body during the fetch (no flash), with a 5 s inline
failsafe. Arabic requires JS; old `website/index.ar.html` is a meta-refresh/JS redirect to
`./?lang=ar` so previously shared links keep working. Browsers block `fetch()` on `file://`
pages, so there `locale.js` redirects to the standalone `assets/lang/ar.html`. That file
uses `<base href="../../">` so its CSS/JS/images resolve from the site root, and `main.js`
pins its `#anchor` links and the language switch to absolute file URLs (the base would
otherwise make them point at the site root / repo directory).

### 5.2 `hreflang` cluster
```html
<link rel="alternate" hreflang="en" href="https://ezhassen.github.io/Maktaby/">
<link rel="alternate" hreflang="ar" href="https://ezhassen.github.io/Maktaby/?lang=ar">
<link rel="alternate" hreflang="x-default" href="https://ezhassen.github.io/Maktaby/">
```
Note `index.html` already has a `rel="alternate"` (RSS) — add, don't replace.

### 5.3 `website/sitemap.xml`
One `<url>` for the English canonical page, with `<xhtml:link rel="alternate" hreflang="…">`
alternates for `en`, `ar` (`?lang=ar`) and `x-default`; declare the `xhtml` namespace on
`<urlset>` (currently only the plain sitemaps.org one).

### 5.4 `styles.css` — make it direction-safe
Convert the physical properties to logical ones, and add `[dir="rtl"]` overrides for the rest:

| Line | Rule | Fix |
| --- | --- | --- |
| 132 | `.skip-link { top:10px; left:10px }` | `inset-inline-start` |
| 186, 197, 873 | `.site-nav`/`.header-actions { margin-left: auto }` | `margin-inline-start` |
| 382 | `.shot-zoom { right:12px; bottom:12px }` | `inset-inline-end` |
| 481, 488 | `.ticks { padding-left:24px }`, `::before { left:3px }` | `padding-inline-start`, `inset-inline-start` |
| 582 | `th, td { text-align: left }` | `text-align: start` |
| 621 | `.faq summary { padding-left:40px }` | `padding-inline-start` |
| 628 | `.step-num { left:0; top:0 }` | `inset-inline-start` |
| 642 | `.install-aside { border-left: 3px solid … }` | `border-inline-start` |
| 698-700 | FAQ chevron `rotate(45deg)` on `border-right/bottom` | `[dir="rtl"] … { transform: rotate(-135deg) }` |
| 835 | `.lightbox-close { right:16px }` | `inset-inline-end` |
| 845-846 | lightbox prev/next | `inset-inline-start/end` + mirrored icons |
| 158-159 | decorative bg glows | leave (symmetric enough) |

Directional SVG icons to mirror under `[dir="rtl"]` (hero download icon `:160/:167`, lightbox
chevrons `:657-662`): `transform: scaleX(-1)`. Force LTR on code/filenames/keys:
`code, kbd, pre { direction: ltr; unicode-bidi: embed; text-align: start }` — essential, the
install section is full of `Maktaby-1.0.33-x64-setup-full.exe`.

### 5.5 `main.js`
- `:54` `n.toLocaleString('en-US')` → `n.toLocaleString(document.documentElement.lang)` so
  Arabic pages format with Arabic conventions (and the size stays a Western numeral).
- JS-generated strings become `data-i18n`-driven so the translator only edits HTML:
  theme-toggle aria-labels (`:27`), mobile menu (`:293`), the "No stable release yet" family
  (`:118`, `:129`, `:170`), the lightbox hint (`:653-670`).
- Lightbox keyboard/swipe direction (`:412-428`) mirrors under RTL.
- **Download resolution** — the substantive change (`:59-68`, `:84-181`):
  1. Detect the architecture: `navigator.userAgentData.getHighEntropyValues(['architecture','bitness'])`
     where available; treat `x86` on a Win64/MacIntel platform as **x64** (that is x64-under-emulation
     on ARM64, and the x64 installer still runs there); fall back to UA-string sniffing.
  2. Replace `/-x64-setup\.exe$/i` with a matcher over the four `Maktaby-{v}-{x64|arm64}-setup[-full].exe`
     names; the "any `.exe`" fallback (`:65`) stays but is now only a last resort.
  3. Render **all four** assets in the install section with real sizes from
     `browser_download_url`, so the page states plainly: lean ≈ 15 MB + .NET 10 required,
     full ≈ 80 MB + nothing required.
  4. Hero "Download for Windows" (`index.html:156-162`) resolves to `{detected arch}-{lean|full}`,
     lean by default, with a visible full/lean toggle next to it.
- Copy updates: eyebrow "Windows 10 / 11 · **x64 · ARM64** · Apache-2.0" (`:141`), the asset
  name in the install steps (`:466`), the requirements list (`:480-508`).

### 5.6 `website/build.ps1`
The allow-list publishes `index.html`, the legacy `index.ar.html` redirect, `robots.txt` and
`sitemap.xml`; `assets/lang/ar.html` ships through the `assets/**` copy. `.nojekyll` generation,
the `.github/assets` flatten and the print report need no change. A new
`website/assets/img/social-card-ar.*` is copied automatically by the `assets/**` rule.

### 5.7 Arabic OG card (optional)
`assets/img/social-card.svg:84-91` has English text baked in. Author `social-card-ar.svg` and
rasterize to PNG (Arabic shaping is unreliable with the repo's `System.Drawing` icon script — use
Inkscape/ImageMagick). If no rasterizer is available, keep the English PNG as `og:image` and ship
the Arabic card as SVG only; note it rather than shipping a broken PNG.

### 5.8 Verify
```powershell
pwsh -File website/build.ps1      # → website/dist, single page + assets/lang/ar.html
```
`pages.yml` validates every local `src`/`href` in `dist` recursively, so a broken Arabic asset
reference fails CI. Then click through: `?lang=ar` URL and switcher, legacy redirect, RTL layout,
keyboard lightbox, dark/light, mobile menu, download buttons resolving to the right asset on an
emulated ARM64 UA.

---

# Phase 6 — In-app polish that the release makes visible

- `README.md`: prerequisites table (`:142-148`) — architecture row becomes **x64 and ARM64**, the
  .NET runtime row becomes "lean builds only", add a *Full build* row; install section (`:152`)
  asset names; the self-update paragraph (`:159`) gains "the app downloads the installer matching
  your architecture **and** your build type (lean/full)"; build-from-source ARM64 note.
- `AGENTS.md`: new **Release artifacts** section — the four-asset contract, the flavor concept,
  `InstallFlavor` as the single source of truth, and the rule that `installer.iss` is
  parameterised by the generated `BuildTarget.inc` (never hard-code a name).
- `.gitignore`: `BuildVersion.inc` → `BuildTarget.inc`.

---

# Phase 7 — Documentation

`docs/releasing.md`:
- §3 "What the release workflow does" (`:82-103`) — the 7 steps become validate → matrix build →
  release; add the asset table.
- Delete/rewrite the "stable releases carry the version-less alias" safeguard (`:98-103`) and the
  `/releases/latest/download/…` URL (`:100`) — the alias is gone by user request.
- Add: the Inno Setup **6.5.0+** requirement for `Arabic.isl`, and what to do if the runner's
  compiler lacks it.
- Add a **troubleshooting** entry for the matrix (one leg fails, `fail-fast: false`, re-run with
  `workflow_dispatch` + `tag`).

---

# Risks and gotchas (read before starting)

| # | Risk | Mitigation |
| --- | --- | --- |
| **R1** | **The updater breaks silently the moment `-full` assets appear.** Today `SelectInstaller` matches `EndsWith("x64-setup.exe")`; a `-setup-full.exe` asset falls through to the "any arch-tagged exe" branch (`UpdateService.cs:233`), so a lean install gets offered a 80 MB self-contained one — or nothing at all. | Phase 1 lands first and is verified independently. Never ship the asset matrix without it. |
| **R2** | Self-contained publish ships a duplicated runtime tree (today's installer already ships four `WebView2Loader.dll` copies). | Phase 3 trim + assert + smoke test on a machine without .NET. Fall back to keeping `runtimes/` if the trim breaks startup. |
| **R3** | Inno 6.3+ may suffix the uninstall registry key per architecture. If x64 and arm64 setups do **not** collapse onto one `AppId`, ARM64 users get two Add/Remove Programs entries. | Verify empirically in Phase 2.4 (install x64, then arm64, check Apps & Features). If they don't collapse, either accept two entries with distinct `DefaultDirName`, or make `AppId` arch-specific via `{#MyArch}`. Decide from the measurement, not from the docs. |
| **R4** | `compiler:Languages\Arabic.isl` needs Inno Setup **6.5.0+** (older compilers ship neither Arabic nor the `[LangOptions] RightToLeft` key). GitHub runners get Inno from the image or Chocolatey. | Add an explicit `Test-Path "$isccDir\Languages\Arabic.isl"` check in the Inno install step with a clear error; document the vendored-copy escape hatch (`installer/languages/Arabic.isl` + a relative `MessagesFile`). |
| **R5** | `ArchitecturesAllowed` is new — a wrong-arch setup now refuses instead of installing. Correct behaviour, but it is a user-visible change. | Ship it in the same beta as the ARM64 assets and mention it in the notes. |
| **R6** | A 4-leg matrix roughly quadruples release wall-clock; `lzma2/max` solid compression of an 80 MB tree is the slow leg. | `fail-fast: false` + per-leg artifacts; bump the leg timeout to 45 min. If it becomes painful, build all four in one job sequentially with a 60-min timeout. |
| **R7** | The website's "latest" logic breaks if a release ever carries 0 or 2 x64 assets. | `findInstaller` is exact-name based with an ordered fallback and a visible "no installer for your machine" state — no silent wrong download. |
| **R8** | `webpage` arch detection misreads ARM64 (UA-CH reports `x86` under emulation). | Test the detection against real ARM64 + emulated-x64 UAs; prefer "show all four with sizes" over "guess one button" for the hero. |

# Execution order

1. **Phase 1** (updater flavor) — independent, no build changes, testable today.
2. **Phase 2** (build.ps1 + installer.iss, incl. `[Languages]`/Arabic) — produces the new names.
3. **Phase 3** (full-build size + smoke test) — depends on 2's `-Flavor full`.
4. **Phase 4** (release.yml matrix, drop alias, ci.yml arm64 job) — depends on 2 + 3.
5. **Phase 5** (website) — independent of 1-4, can run in parallel.
6. **Phase 6 + 7** (docs) — last, so they describe what actually shipped.

Each phase ends green on `dotnet build` + the verification listed in it, and lands as its own
PR on `develop`. Cut `.ai/plans/work-tracker.md` tickets per phase when work starts.