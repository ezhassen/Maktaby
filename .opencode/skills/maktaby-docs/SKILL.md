---
name: Maktaby docs
description: Add, update or audit Maktaby's .ai knowledge base, AGENTS.md routes, plans and OpenCode skills so agents do not re-explore the repo.
---

# Maktaby docs

Paths are relative to the repository root.

1. Read `.ai/guides/agent-docs-workflow.md` and `.ai/README.md`.
2. Choose the kind: `.ai/architecture/` (how it works now), `.ai/guides/` (a procedure), `.ai/plans/`
   (dated intent/status). Do not duplicate a deep explanation in `AGENTS.md`.
3. Add front matter with `status`, `updated` (yyyy-MM-dd) and `read-when` (a trigger sentence).
4. Add/update the row in `.ai/README.md`. Add a route in `AGENTS.md` only for a common task.
5. Keep links relative; use names/paths, not line numbers. Never present a proposal as implemented.
6. Run `pwsh .ai/scripts/check-docs.ps1` and fix every reported issue.
7. If the change alters a procedure covered by a skill in `.opencode/skills/`, update the skill body
   too.
