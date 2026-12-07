---
status: guide
updated: 2026-12-07
read-when: "Adding or updating a plan, architecture note or how-to, wiring project docs into OpenCode or another coding agent, or auditing the .ai knowledge base"
---

# Agent documentation workflow

The goal: an agent should learn the repository from the docs, not by re-exploring it every
session. The system has four layers.

```
Layer 0  AGENTS.md                     always loaded; policy + routing table
Layer 1  .ai/README.md                 the catalog; status, date and read-when for every doc
Layer 2  .ai/architecture|guides|plans the knowledge itself, opened only when needed
Layer 3  .opencode/skills             short procedures advertised on demand
```

## The three document kinds

| Kind | Folder | What belongs there | Lifetime |
| --- | --- | --- | --- |
| Architecture | `.ai/architecture/` | How the system works now: layers, data flow, invariants, key files | Durable; update when behavior changes |
| Guide | `.ai/guides/` | A repeatable procedure: commands, steps, checklist | Durable; update when the procedure changes |
| Plan | `.ai/plans/` | A dated proposal, design decision, investigation or implementation record | Keep status/date; never present a proposal as fact |

Rules:

- One topic, one canonical doc. Do not duplicate a deep explanation in `AGENTS.md`; link to it.
- A plan is **not** proof that the code exists. Check its `status`; `proposal` / `in-progress`
  means verify in code first.
- Code-adjacent docs (for example `docs/native-widgets.md`, `docs/releasing.md`) stay where they
  are and are indexed by `.ai/README.md`.

## Front matter (required)

Every `.ai/**/*.md` except `.ai/README.md` starts with:

```yaml
---
status: active | guide | proposal | in-progress | implemented | reference | superseded
updated: 2026-12-07
read-when: "A short trigger: when should an agent open this file?"
qa: pending            # optional, for implemented plans that still need manual QA
---
```

- `updated` is the date the content was last checked against the code, not the date it was created.
- `read-when` is written as a trigger, not a topic: "Changing pricing math or receipts" is useful;
  "pricing" is not.
- Status vocabulary:
  - `active` — current architecture/convention.
  - `guide` — a procedure.
  - `proposal` — not implemented; do not assume the code exists.
  - `in-progress` — partially implemented; read the plan for what is missing.
  - `implemented` — code exists; check `qa` for remaining manual work.
  - `reference` — notes/roadmap that are useful but not a contract.
  - `superseded` — historical; do not follow.

## How an agent should work

1. Read `AGENTS.md` (auto-loaded) and match the task to its routing table.
2. Read `.ai/README.md` only if the route is unclear or the task spans topics.
3. Open the named doc(s), not the whole `.ai` folder. Grep the code only to confirm a detail the
   doc does not cover.
4. If the doc and the code disagree, **fix the doc in the same change** (or fix the code if the
   doc is the contract). Bump `updated`.
5. If the task changes behavior a plan describes, update the plan's status/notes too.

Do not scan the repository "to understand the architecture". If a route is missing, add it to
`AGENTS.md`/`.ai/README.md` as part of the task.

## Context budget

- `AGENTS.md` is always loaded: keep it to routes and hard rules, not explanations.
- Read one architecture doc plus one guide per task; for a plan over ~10 KB read the status and the
  relevant section (by heading), not the whole file.
- Plans and investigation records are written to be read selectively.
- Skills are advertised by ID + description only; the body loads when the skill is invoked.

## Adding a new doc

1. Choose the folder and copy the front matter.
2. Add a row to `.ai/README.md` with kind, status, date and `read-when`.
3. Link it from `AGENTS.md` only if it changes the routing for a common task.
4. Run the checker:

```powershell
pwsh .ai/scripts/check-docs.ps1
```

The checker validates front matter, dates, statuses, local links, and that every `.ai` doc is
indexed.

## Updating an existing doc

- Change the text, bump `updated`, and update `status`/`qa` if the implementation state changed.
- Keep links relative to the doc; the checker resolves them.
- Do not rewrite a historical plan to match today's code. Mark it `superseded` or add a short
  "Status" note at the top and link to the new doc.

## OpenCode integration

| Path | What it does |
| --- | --- |
| `AGENTS.md` | Always-loaded policy and routing table |
| `.opencode/skills/<id>/SKILL.md` | Skill ID + description are advertised; the body loads on demand |
| `.opencode/commands/*.md` | Slash commands: `/prime <task>`, `/docs-audit` |
| `opencode.jsonc` | Project config: `references.project-docs` points at `.ai` |

Key facts:

- Skills are discovered from `.opencode/skills` by directory name. A directory with `SKILL.md` is
  one skill; the ID is the directory name. Keep descriptions short and trigger-oriented.
- Skills are advertised at every model step by ID + description, not by body. A skill with no
  description is not advertised.
- `opencode.jsonc` deliberately does **not** put `.ai/**` in `instructions`: instructions are
  always loaded, which would defeat progressive disclosure. `AGENTS.md` is the only always-loaded
  policy file.
- Add a skill only for a procedure that is repeated and error-prone. The body should be a short
  checklist, not a copy of the guide.

### Other coding agents

- **Codex** reads `AGENTS.md` at the repo root; the routing table works unchanged.
- **Claude Code** reads `CLAUDE.md`. Add a one-line `CLAUDE.md` containing `@AGENTS.md` (or a
  symlink), and copy the skills to `.claude/skills` if you want them discovered.
- **Generic agents** can be pointed at `AGENTS.md` + `.ai/README.md`; no OpenCode-specific feature
  is required for the docs themselves.

## Keeping the docs alive

- Update docs in the same change as the code. A stale doc is worse than no doc because the next
  agent trusts it.
- Prefer names and paths over line numbers. Line numbers rot immediately.
- Cross-link the architecture doc, the guide and the plan for a subsystem.
- When a plan is fully done and no longer referenced, set `status: implemented` (or `superseded`)
  and keep the rationale.
- Run `/docs-audit` before a release or after a large refactor.

## AI working files

- The `.ai` knowledge base (`README.md`, `architecture/`, `guides/`, `plans/`, `scripts/`) is
  committed.
- `.ai/probe/` and `.ai/verify/` are throwaway harnesses and are git-ignored, along with anything
  else at the `.ai` root (scratch notes, backups, one-off scripts).
- `.ai/plans/work-tracker.md` is a forward-looking list only: open todos, tickets and verification
  steps. Mark finished items `[x]` with a one-line how — never log completed-work narratives.

## Related

- Catalog: [`../README.md`](../README.md)
- Build and verify: [`build-and-verify.md`](build-and-verify.md)
