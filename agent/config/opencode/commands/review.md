---
description: Review current workspace files or diffs for bugs, edge cases, lints, and test coverage
---
Perform a thorough code review of the current project or focus area: $ARGUMENTS

1. Inspect recent changes (`git diff` / `git status` if git exists, otherwise inspect files modified or listed in `TASKS.md`).
2. Check for syntax issues, runtime errors, unhandled edge cases, resource leaks, and Windows path compatibility.
3. Run available linters, typecheckers, compilers, or test suites via `shell` and report exact command results.
4. List any findings clearly by severity (Critical / Warning / Suggestion) and ask before applying fixes unless requested.
