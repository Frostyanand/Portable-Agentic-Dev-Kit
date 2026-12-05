---
description: Resume an ongoing project by reading persistent PLAN.md, TASKS.md, and NOTES.md from portable memory
---
Resume work on the current project:
1. Read `PLAN.md`, `TASKS.md`, and `NOTES.md` inside the persistent memory folder listed in `ACTIVE_WORKSPACE.md` (also available in `$env:PORTABLE_MEMORY_DIR`).
2. Inspect the current workspace status (`glob` or `git status` if a git repo) to confirm what has already been modified.
3. Summarize:
   - What is completed (`[x]`)
   - What was in progress (`[/]`) or pending (`[ ]`)
   - Any key bugs/decisions from `NOTES.md`
4. If the user provided extra instructions (`$ARGUMENTS`), incorporate them into `TASKS.md` and proceed with the next pending step.
