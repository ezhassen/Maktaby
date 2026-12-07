---
description: Audit the .ai knowledge base for metadata, links and drift from the code
agent: build
---

1. Run `pwsh .ai/scripts/check-docs.ps1` and fix every reported metadata, index or link issue.
2. Run `git diff --stat` and `git diff` for the current change. For each touched subsystem, check
   whether the matching `.ai/architecture` doc or `.ai/guides` page still describes the old behavior.
3. Update the affected docs, bump `updated`, and change `status`/`qa` if the implementation state
   changed.
4. If a plan moved or its status changed, update `.ai/README.md` and any `AGENTS.md` route.
5. Do not change code to match a doc unless the mismatch is a real code bug; report that case and ask.
6. Report: docs changed, checks run (with exits), and any remaining known drift.
