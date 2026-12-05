---
description: Inspect codebase and create a step-by-step PLAN.md and TASKS.md in persistent portable memory before editing
---
Analyze the task: $ARGUMENTS

Follow these steps strictly without making code edits yet:
1. Check `ACTIVE_WORKSPACE.md` (or `$env:PORTABLE_MEMORY_DIR`) to locate your persistent memory folder (`PLAN.md`, `TASKS.md`, `NOTES.md`). Read existing files there if non-empty.
2. Use `glob`, `grep`, and `read` to explore the current project structure, entry points, dependencies, and test/build setup.
3. Think through edge cases, runtime risks, and verification commands.
4. Write or update `PLAN.md` (goal, architecture, exact files to change, verification strategy) and `TASKS.md` (ordered `- [ ]` checklist) inside your `PORTABLE_MEMORY_DIR`.
5. Present the concise plan to the user and ask if you should switch to Build mode / begin executing Step 1.
