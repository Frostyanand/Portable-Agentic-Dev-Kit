---
description: End-to-end localhost QA loop (qa-env server + qa-api endpoints + agent-browser auth/DOM/console/network -> fix bugs)
---
Run a thorough end-to-end QA & bug-fix sweep for this project: $ARGUMENTS

Follow this exact loop using `shell`, `read`, and `edit`:
1. **Inspect Project & QA Store**:
   - Check `qa-db list-accounts` and `qa-db query --sql "SELECT name, method, path, expect_status FROM api_cases;"` (plus `PLAN.md` / `package.json` / `app.py` / `server.js`) to determine the start command, port, routes, and dev login creds.
2. **Start Background App Cleanly (`qa-env`)**:
   - `qa-env start --cmd "<start command>" --port <port> --health-path "/"`
   - If startup fails, read `stderr_tail`, fix the startup bug, and re-start.
3. **Run Exhaustive REST API Suite (`qa-api`)**:
   - Ensure `api_cases` in `qa.db` covers health/status, auth login, CRUD, and validation (`400`/`422`). Pass JSON via `--body-file`, `--body-b64`, or `--login-role <role>` (to automatically post stored credentials from `qa.db`).
   - Run `qa-api suite --base-url "http://127.0.0.1:<port>"`.
4. **Run Browser UI + Auth + Console/Network QA (`agent-browser`)**:
   - `agent-browser open "http://127.0.0.1:<port>"`
   - `agent-browser snapshot -i` -> log in via auth screen using creds from `qa-db get-account` (or form fixtures from `qa-db get-fixture`), fill/click key flows via `batch`, and verify DOM updates (`agent-browser diff snapshot` / `agent-browser eval`).
   - Capture telemetry cleanly after flows:
     - `agent-browser errors`
     - `agent-browser console`
     - `agent-browser network requests --status 400-599`
     - `qa-env logs --tail 40 --errors-only`
   - `agent-browser close`
5. **Debug, Fix & Re-Verify**:
   - If ANY API test fails, server logs show tracebacks, or browser `errors`/`console`/`network` shows 4xx/5xx or JS exceptions: log the root cause in `NOTES.md`, patch the source files cleanly, restart `qa-env` if needed, and re-run Steps 3–4 until all checks pass (`0` uncaught JS errors, `0` failed API cases).
   - Record final summary via `qa-db log-run` and stop the dev server cleanly with `qa-env stop`.