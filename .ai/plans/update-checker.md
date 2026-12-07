---
status: implemented
qa: pending
updated: 2026-10-02
read-when: "Changing the in-app update checker, update channels, installer download/verification or the update prompt"
---

# Plan: in-app update checker

Status: **implemented 2026-10-01.** Plan is live; the checklist below is the shipping state.

## Decisions (from the user)

1. **Interval: every 6 hours** (plus once at startup, after the loading dialog).
2. **Channel: `Auto` by default** — follows the *installed* version (a beta install tracks
   betas, a stable install tracks stable), and the user can override to Stable or Beta in
   Settings → Updates. **The two channels are a strict partition** (revised after the first
   implementation): `Beta` offers *only* prereleases and never a stable release, so a beta
   tester is not silently moved onto the stable line — promoting is their decision, made by
   switching the channel.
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
2. If it is newer than the running version → notify. Tray balloon first (non-blocking);
   clicking it opens a dialog offering:
   - **Download and install now** (interactive installer wizard)
   - **Download and install silently** (`/VERYSILENT`)
   - **Remind me later**
   - **Skip this version** (records the version so it stops asking)
3. Download to `%LocalAppData%\Maktaby\Updates\`, **verify SHA-256** against the `digest`
   field the API returns per asset (confirmed present: `sha256:<hex>`), then launch it.
4. Write a "pending update" marker *before* launching the installer — the installer kills
   Maktaby.exe (`installer.iss` `PrepareToInstall` taskkills it), so nothing may be written
   after that point.
5. On the next start, if the marker is present → "Updated from **X** to **Y**", then delete it.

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

Channel filter: `Stable` ignores `prerelease: true`; `Beta` accepts both.

## Files

| File | Role |
| --- | --- |
| `Core/Models/UpdateInfo.cs` | `UpdateChannel`, `UpdateInfo`, `UpdateCheckResult` — pure models |
| `Core/Interfaces/IUpdateService.cs` | `Task<UpdateInfo?> CheckAsync(UpdateChannel, CancellationToken)` |
| `Core/Services/SemVersion.cs` | parse + compare. No package — SemVer needs no dependency here |
| `Core/Services/UpdateService.cs` | HTTP call, JSON parse, channel filter, version compare |
| `Core/Services/UpdateInstaller.cs` | download, SHA-256 verify, write marker, launch installer |
| `Helpers/AppVersion.cs` | current version; **extract** the existing logic out of `AboutView.xaml.cs:47-55` so there is one reader |
| `Settings/UserSettings.cs` | `UpdateChannel`, `UpdateSkippedVersion` |
| `ViewModels/UpdateViewModel.cs` | notify/download state, progress |
| `Views/AppWindows/UpdateDialog.xaml(.cs)` | the offer dialog (Wpf.Ui `ContentDialog`, own `AppFluentWindow`) |
| `Views/AppWindows/SettingsView.xaml` | new "Updates" section |
| `Controls/TrayIconUI.xaml.cs` | "Check for updates" menu item + balloon |
| `App.xaml.cs` | start checker, 6 h timer, post-update marker on startup |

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

- [x] `SemVersion` — semver precedence, 28 cases pass (incl. `beta.9 -> beta.10`, no downgrade)
- [x] `UpdateService` — live API, 11/11 pass against the real repo
- [x] SHA-256 gate — verified byte-for-byte on a real downloaded asset
- [x] 6-hour timer + startup check, gated behind the loading dialog
- [x] Channel `Auto`/`Stable`/`Beta`, `Auto` follows the installed build
- [x] Non-blocking prompt with Update later / Update now / Skip this version
- [x] Pending-update marker -> "updated from X to Y" on next launch
- [x] Tray "Check for updates…" + Settings > Updates section with "Check now"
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
