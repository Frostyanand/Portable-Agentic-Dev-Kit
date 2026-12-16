---
description: Systematically reproduce, diagnose, fix, and verify runtime errors, bugs, lints, or build failures
---
Debug and fix the issue described by the user: $ARGUMENTS

Follow this strict loop:
1. **Reproduce**: Run the failing script, test suite, build, or linter via `shell` to observe the exact error output, exit code, and stack trace.
2. **Locate & Read**: Read the exact files and line ranges referenced in the error/traceback.
3. **Root Cause**: State the exact root cause clearly (do not guess). Log it briefly in `NOTES.md` inside `PORTABLE_MEMORY_DIR`.
4. **Fix**: Apply a minimal, clean patch using `edit`.
5. **Verify**: Re-run the failing command (plus any related lint/type/unit checks) via `shell` to prove the error is resolved with zero regressions.
