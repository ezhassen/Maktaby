# Project knowledge index

This folder is the **source of truth for how Maktaby works**. `AGENTS.md` is the always-loaded policy
and routing table; this index is the catalog of everything else. Read only the docs whose `read-when`
matches the task.

## How to use it

1. Start at `AGENTS.md` and follow its routing table.
2. If the route is unclear, find the topic below and read the named doc.
3. Do not scan the repository to rediscover architecture. If a doc is wrong or missing, fix it in the
   same change and bump its `updated` date.
4. Run `pwsh .ai/scripts/check-docs.ps1` after adding or moving docs.

## Status legend

| Status | Meaning |
| --- | --- |
| `active` | Current architecture/convention; safe to follow |
| `guide` | A repeatable procedure |
| `proposal` | Not implemented; do not assume the code exists |
| `in-progress` | Partially implemented; read the plan for gaps |
| `implemented` | Code exists; `qa: pending` means manual QA remains |
| `reference` | Useful notes/roadmap, not a contract |
| `superseded` | Historical; do not follow |

## Architecture — how it works now

| Doc | Status | Updated | Read when |
| --- | --- | --- | --- |
| [`architecture/overview.md`](architecture/overview.md) | active | 2026-12-07 | Orienting in the repo, adding a project or service, deciding which layer a file belongs in |
| [`architecture/desktop-and-boxes.md`](architecture/desktop-and-boxes.md) | active | 2026-12-07 | Desktop layering, Box/container behavior, shell item tracking, hide-all |
| [`architecture/native-widgets.md`](architecture/native-widgets.md) | active | 2026-12-07 | Native widgets, WidgetSdk, widget compile/cache/prebuild, widget host window |
| [`architecture/live-wallpaper.md`](architecture/live-wallpaper.md) | active | 2026-12-07 | Wallpaper engine, desktop layer, renderers, pause supervision, post-resume memory |
| [`architecture/windows-and-ui.md`](architecture/windows-and-ui.md) | active | 2026-12-07 | Window/dialog/theme rules, web widget airspace, global exception UI |

## Guides — how to do a procedure

| Doc | Status | Updated | Read when |
| --- | --- | --- | --- |
| [`guides/build-and-verify.md`](guides/build-and-verify.md) | guide | 2026-12-07 | Building, running or verifying a change; installer/asset naming |
| [`guides/add-native-api.md`](guides/add-native-api.md) | guide | 2026-12-07 | Adding or changing a Win32/Shell/COM call, struct, constant or marshaller |
| [`guides/agent-docs-workflow.md`](guides/agent-docs-workflow.md) | guide | 2026-12-07 | Adding docs, wiring OpenCode or another agent, auditing the knowledge base |

## Plans and records — dated intent and status

| Doc | Status | Updated | Read when |
| --- | --- | --- | --- |
| [`plans/localization.md`](plans/localization.md) | proposal | 2026-10-12 | Implementing runtime localization, `{loc:...}`, live language switching, RTL |
| [`plans/native-widget-localization.md`](plans/native-widget-localization.md) | proposal | 2026-10-12 | Localizing native widgets or changing the WidgetSdk localization API |
| [`plans/release-multilang-multiarch.md`](plans/release-multilang-multiarch.md) | implemented (QA pending) | 2026-10-14 | Changing `build.ps1`, `installer.iss`, `release.yml`, asset naming, updater selection, Arabic website |
| [`plans/update-checker.md`](plans/update-checker.md) | implemented (QA pending) | 2026-10-02 | Changing the in-app update checker, channels, download/verification or prompt |
| [`plans/widget-ai-assistant.md`](plans/widget-ai-assistant.md) | in-progress (preview) | 2026-12-07 | Adding or changing the in-app AI widget assistant, provider settings, agent tools or widget drafts |
| [`plans/performance-investigations.md`](plans/performance-investigations.md) | reference | 2026-10-29 | Startup, icon, folder-portal, snapshot or build-size performance; whether an optimization was already measured |
| [`plans/startup-performance.md`](plans/startup-performance.md) | in-progress | 2026-10-23 | Startup time, splash/loading dialog, startup profiling, UI-thread work |
| [`plans/memory-improvements.md`](plans/memory-improvements.md) | reference | 2026-10-24 | Memory usage, icon/preload retention, hidden widget resources, folder-portal virtualization |
| [`plans/work-tracker.md`](plans/work-tracker.md) | reference | 2026-12-19 | Picking up open work, checking whether a task is done, recording a new todo or ticket |
| [`plans/known-issues.md`](plans/known-issues.md) | reference | 2026-12-19 | Checking unresolved known issues or picking up the desktop overlap bug |

## Code-adjacent docs (kept next to the code)

| Doc | Status | Read when |
| --- | --- | --- |
| [`../docs/native-widgets.md`](../docs/native-widgets.md) | reference | Authoring a native widget, using the WidgetSdk, the manifest or the trust model |
| [`../docs/releasing.md`](../docs/releasing.md) | reference | Cutting, versioning, building or publishing a release; tag rules |

## Maintenance rules

- Add a row here when creating a doc; remove it when moving or deleting one.
- Keep `updated` truthful: the date the content was last verified against the code.
- Keep `read-when` as a trigger an agent can match, not a topic label.
- Never present a `proposal` as implemented. If the code and the plan disagree, fix the status first.
- `AGENTS.md` carries only the routes and hard rules; deep explanations live here.
