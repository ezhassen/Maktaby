---
status: implemented
qa: pending
updated: 2026-12-26
read-when: "Changing the in-app update checker, update channels, installer download/verification or the update prompt"
---

# Plan: in-app update checker

Status: **implemented 2026-10-01.** Plan is live; the remaining open items are below.

## Decisions (from the user)

1. **Interval: every 6 hours** (plus once at startup, after the loading dialog).
2. **Channel: `Auto` by default** — follows the *installed* version (a beta install tracks
   the beta line, a stable install tracks stable only), and the user can override to Stable or
   Beta in Settings → Updates. Revised 2026-12-26: `Beta` (and `Auto` on a prerelease build)
   now considers **both prereleases and stable releases** and offers the highest SemVer newer
   than the running build. If the beta series has no newer release but a newer stable exists,
   that stable release is offered as a fallback; if a newer beta exists too, the highest
   overall version wins. `Stable` remains stable-only. When `Auto` is active on a prerelease
   build and an update is offered, the updater **persists `UpdateChannel` as `Beta`** (via
   `ISettingsService.Save`, refreshing an open Settings window or the next one) so installing
   a stable fallback does not leave Auto tracking stable-only and future beta releases keep
   appearing. Explicit `Stable`/`Beta` choices are never rewritten.
3. **Announcement: a non-blocking window** showing the current version and the new version's
   info, with exactly three actions — **Update Later**, **Update Now**, **Skip this Version**.
   Skipping confirms with an info dialog, records the version, and the checker stops offering it.
4. **Verify SHA-256 *and* Authenticode**, where the signature check is skipped (not failed) when
   the installer is unsigned — so this ships before signing is configured and tightens later.


## Blocker to resolve first

**RESOLVED 2026-10-01** — the repo is now public, so the unauthenticated API works. Verified
live: 11/11 assertions pass against the real `ezhassen/Maktaby` releases, and the published
`sha256` digest matches the downloaded asset byte-for-byte.

**The repo must stay public.** A shipped desktop app cannot embed a GitHub token, so a private
repo answers 404 and every check returns `Unavailable`.

## Behaviour

1. On startup (after the loading dialog) and every **6 h**, query the GitHub Releases API
   for the newest release on the user's chosen channel.
2. If it is newer than the running version → notify. A Windows toast notification first
   (non-blocking; disabled notifications stay silent, unavailable toasts fall back to the
   prompt); clicking it opens a non-blocking prompt offering:
   - **Update now** (downloads, verifies and runs the installer silently)
   - **Later**
   - **Skip this version** (records the version so it stops asking)
3. Download to `%LocalAppData%\Maktaby\Updates\`, **verify SHA-256** against the `digest`
   field the API returns per asset (confirmed present: `sha256:<hex>`), then launch it.
4. Write a "pending update" marker *before* launching the installer — the installer kills
   Maktaby.exe (`installer.iss` `PrepareToInstall` taskkills it), so nothing may be written
   after that point.
5. On the next start, if the marker is present → delete it and show a **toast notification**
   ("Maktaby updated" / "Updated from **X** to **Y**") through `IToastNotificationService`
   instead of a modal message box. If notifications are deliberately disabled, stay silent
   and log; if toasts are unavailable or the service throws, fall back to the existing dialog
   and still delete the marker.
6. Release notes in the prompt show the **complete changelog** of the offered release
   (`ReleaseNotesParser` has no per-section item cap, keeps all headings/sections and links,
   and parses the whole body when no "Changes" heading exists). The prompt renders it in a
   height-capped, focusable scrollable read-only area with scrollbar, mouse-wheel and keyboard
   scrolling so long text is never clipped.

The installer already relaunches the app after install (`ShouldLaunchApp` returns
`WasRunning`), so step 5 lands in a fresh process without extra plumbing.

## Semantics that must be right

Version comparison is **SemVer with prerelease ordering**, not string compare:

| Running | Latest on channel | Result |
| --- | --- | --- |
| `1.0.32-beta.5` | `1.0.32-beta.6` | update |
| `1.0.32-beta.5` | `1.0.32` | update (prerelease < release) |
| `1.0.33` | `1.0.32-beta.6` | no update (beta channel must not downgrade) |
| `1.0.32-beta.9` | `1.0.32-beta.10` | update (numeric, not lexicographic) |

Channel selection (revised 2026-12-26): `Stable` ignores `prerelease: true` and offers the
highest SemVer stable release newer than current. `Beta` (and `Auto` resolving to Beta for a
prerelease build) accepts **both** `prerelease: true` and stable releases and picks the highest
SemVer version strictly newer than current, regardless of API publication order. Examples:

| Running | Available | Result |
| --- | --- | --- |
| `1.0.42-beta.3` | `1.0.42-beta.2`, `1.0.42` | offer `1.0.42` (stable fallback) |
| `1.0.42-beta.3` | `1.0.42-beta.4`, `1.0.43` | offer `1.0.43` (highest SemVer) |
| `1.0.42-beta.3` | `1.0.42-beta.4`, `1.0.42` | offer `1.0.42` (stable > same-version beta) |
| `1.0.43` (stable) on Auto/Stable | `1.0.44-beta.1` | no update (stable-only channel) |

The offered `UpdateInfo` always carries the metrics (version, tag, URL, SHA-256, size,
`IsPreRelease`, notes) of the release actually selected.

## Files

| File | Role |
| --- | --- |
| `Core/Models/UpdateInfo.cs` | `UpdateChannel`, `UpdateInfo`, `UpdateCheckResult` — pure models |
| `Core/Interfaces/IUpdateService.cs` | `Task<UpdateInfo?> CheckAsync(UpdateChannel, CancellationToken)` |
| `Core/Services/SemVersion.cs` | parse + compare. No package — SemVer needs no dependency here |
| `Core/Services/UpdateService.cs` | HTTP call, JSON parse, highest-SemVer channel selection, version compare |
| `Core/Services/ReleaseNotesParser.cs` | full release-notes parse: all sections/bullets/links, no cap |
| `Helpers/UpdateInstaller.cs` | download, SHA-256 verify, write/consume marker, launch installer |
| `WPFServices/UpdateManager.cs` | checks, Auto→Beta persistence, install flow, startup report |
| `WPFServices/WpfUpdateUi.cs` | prompt window, results dialogs, post-update toast notification |
| `Helpers/AppVersion.cs` | current version; **extract** the existing logic out of `AboutView.xaml.cs:47-55` so there is one reader |
| `Settings/UserSettings.cs` | `UpdateChannel`, `UpdateSkippedVersion` |
| `ViewModels/UpdatePromptViewModel.cs` | prompt state, progress, release-note sections |
| `Views/AppWindows/UpdatePromptView.xaml(.cs)` | the non-blocking offer prompt with scrollable full changelog |
| `Views/AppWindows/SettingsView.xaml` | "Updates" section |
| `Controls/TrayIconUI.xaml.cs` | "Check for updates" menu item (plus debug background check) |
| `App.xaml.cs` | service registration, start checker after loading dialog |

New NuGet: **none.** `System.Net.Http` + `System.Text.Json` are in the framework.
Keeps the package surface as `AGENTS.md` requires.

## Notes / risks

- **AGENTS.md forbids polling.** A 6-hourly `DispatcherTimer` is a deliberate, documented
  exception, gated so it never overlaps the loading dialog. Alternative if you dislike the
  exception: check on startup + on `SystemEvents.PowerModeChanged` resume only.
- **Unauthenticated GitHub API is 60 req/hour per IP.** 4 checks/day is nothing, but the
  handler must treat `403` rate-limit as "try again later", not as an error, and must send
  a `User-Agent` (GitHub rejects requests without one).
- **Installers are currently unsigned.** Verifying SHA-256 proves the bytes match what the
  API served over TLS, which is reasonable but not proof of authorship. **Authenticode
  verification should be added once `installer.iss` `SignTool` is enabled** — it is the
  only real defence against a compromised release asset.
- The update `.exe` comes from the internet and is executed. Download into a dedicated
  folder, verify, and never run a file that fails verification.

## Open questions

All four resolved — see Decisions above.

## Shipping state

Shipped: `SemVersion` precedence, `UpdateService` API flow, SHA-256 gate, 6-hour/startup checks
gated behind the loading dialog, `Auto`/`Stable`/`Beta` channels (Beta/Auto-beta picks the
highest release across prereleases and stable, with Auto→Beta persistence for prerelease
builds), non-blocking prompt with the full scrollable changelog (Update later / Update now /
Skip this version), pending-update marker reported as a toast notification on next launch,
and tray/Settings update entry points.

- [ ] **Authenticode verification — deliberately NOT implemented.** See below.
- [ ] Manual pass in the running app (window, buttons, install flow) — user's call

### Why Authenticode is not implemented

Decision 4 was "ship now, include Authenticode, skipped when unsigned". SHA-256 is shipped and
verified. The signature check is **not**, and the code says so explicitly instead of guessing:

- Managed APIs are obsolete in .NET 10 (`X509Certificate2(string)`, `CreateFromSignedFile`).
- A PE data-directory parse is provably wrong here: it reports `notepad.exe`, `cmd.exe` and
  `powershell.exe` unsigned while `Get-AuthenticodeSignature` calls all three Valid.
- `WinVerifyTrust` is correct but the hand-rolled `wintrust.dll` binding's
  `WINTRUST_ACTION_GENERIC_VERIFY_V2` union layout could not be validated on this machine —
  every attempt access-violated. There is no signed installer to test against.

A signature gate that is wrong in the UNTRUSTED direction would block **every** future update
the moment signing is switched on, so it is better absent than wrong. Add it in
`UpdateInstaller.VerifySignature` once `installer.iss` has `SignTool` enabled, verified against
a real signed installer. `Maktaby.Native` is the right home for the binding (AGENTS.md).
