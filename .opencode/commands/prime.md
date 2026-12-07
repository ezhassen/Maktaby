---
description: Load the minimum project context for a task from the docs map
agent: build
---

Task: $ARGUMENTS

1. Read `AGENTS.md` (already loaded) and `.ai/README.md`.
2. Match the task to the routing table and read only the docs named for it.
3. Summarize, before editing:
   - the subsystem and the invariants that apply;
   - the files likely to change;
   - the commands that will verify the change.
4. Stop and ask if the task is ambiguous or destructive. Otherwise proceed with the docs-first plan.
