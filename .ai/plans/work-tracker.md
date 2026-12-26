---
status: reference
updated: 2026-12-26
read-when: "Picking up open work or recording a new todo or ticket"
---

# Maktaby - work tracker

Open work only. Paths are repo-relative. Design rationale lives in `.ai/architecture/`; unresolved
reported bugs live in [`known-issues.md`](known-issues.md).

## Winget automation

`.github/workflows/winget.yml` and `winget/` are on `develop`; the Action copies the newest
committed manifest and stamps version, per-architecture hashes and release date onto it
(`winget/new-manifest.ps1`). It runs only for stable tags and opens an upstream PR from
`ezhassen/winget-pkgs`.

- [ ] Promote `develop` -> `main` before the next stable tag: `workflow_run` only fires for
  workflows on the default branch and the run checks out the tag commit.
- [ ] Configure **Secret** `WINGET_PKGS_TOKEN` (classic PAT, `public_repo` scope) and optional
  **Variable** `WINGET_PKGS_FORK` (`ezhassen/winget-pkgs`, the default).
- [ ] Verify the first automated run: both x64/arm64 hashes match the release notes, one new version
  folder is generated, and an upstream PR titled `Update: EzzHassan.Maktaby to <version>` is opened.
- [ ] On failure: delete the fork branch `winget/<version>` or ask `@wingetbot run`, then commit the
  new version folder into `winget/manifests/` so the template stays current.
- Package approval and CDN propagation are manual and outside the repo.

## Idle CPU

- [ ] Hands-off A/B, engine off: hide the clock widget, leave the mouse alone 60 s, read Task
  Manager -> Details -> `Maktaby` CPU.

## Win11 context menu migration

- [x] Migrate all remaining app menus and the tray menu to the custom `Controls/Win11ContextMenu`
  host (tray, BoxContainerWindow, Box/FolderPortal empty space + FolderPortal header, widget
  windows, WidgetDataWindow editors, Performance Monitor grid, DesktopSurface marquee); details and
  the intentionally-left OS/standard-text menus are listed in `architecture/windows-and-ui.md`.

## TICKET

- [ ] **App windows open behind Boxes when the desktop surface or a Box is clicked during launch** -
  all launch sources; no working fix yet. Details and failed attempts:
  [`known-issues.md`](known-issues.md).
- [ ] **Weather hero icon: the crescent moon is mirrored under an Arabic session.** Reproduced after
  deleting the obj cache. Only asymmetric glyphs expose it; `WeatherWidget`/`NativeWidgetControl`
  have no mirroring transform. Render the clear-night glyph under `FlowDirection=RightToLeft` and
  diff pixels against LTR; check whether the SDK host or chrome overlay mirrors content.

## Multi-arch / self-contained / Arabic release pipeline

- [ ] Verify the ARM64 installer end-to-end on real ARM64 hardware. WebView2 Evergreen, the
  D3D11/Vortice wallpaper path and the collectible-ALC plugin compile are the risky parts.
- [ ] Verify one `AppId` for x64 + arm64 on an ARM64 machine; if Inno does not collapse the two
  architectures onto one uninstall entry, decide whether `AppId` needs a `{#MyArch}` suffix.
- [ ] Re-check the winget manifest script against the two-installer shape (x64/arm64, `-full`): it
  must pick the asset by arch and flavor, not the first hash line.
- [ ] Arabic OG card: author `assets/img/social-card-ar.svg` and rasterize it; until then
  `?lang=ar` points at the English card (static crawlers also see the English head, since
  GitHub Pages cannot vary metadata by query string).
- [ ] Self-contained size: decide whether `SatelliteResourceLanguages` should trim framework
  satellite assemblies and whether .NET exception text should keep following the app language.
