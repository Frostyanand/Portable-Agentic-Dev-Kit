---
description: Staged full-stack TDD workflow (plan -> sqlite fixtures -> backend+tests -> frontend -> qa-env+browser QA -> fix)
---
Design, build, test, and QA the requested full-stack feature or application: $ARGUMENTS

Execute in strict verified stages (do NOT skip tests or hang `shell` with foreground servers):
1. **Plan & Store Fixtures (`PLAN.md` + `qa.db`)**:
   - Inspect workspace (`glob`, `read`). Keep stack simple, reliable, and offline-runnable (e.g., Python stdlib/FastAPI/Flask or Node/Express + SQLite + clean HTML/CSS/JS frontend).
   - Write `PLAN.md` and `TASKS.md` in `$env:PORTABLE_MEMORY_DIR`.
   - Seed dev auth credentials (`qa-db set-account`) and test payloads (`qa-db set-fixture`) into `$env:PORTABLE_QA_DB`.
2. **Backend + Exhaustive Unit/Integration Tests (Red -> Green)**:
   - Implement database schema, auth routes, and API endpoints cleanly.
   - Write comprehensive unit & API edge-case tests (`unittest`/`pytest` or Node test) covering valid CRUD, invalid payloads (`400`/`422`), unauthorized access (`401`), and missing IDs (`404`). Run tests via `shell` until 100% pass.
   - Register REST checks in `qa.db` using `qa-db add-api-case`.
3. **Frontend UI**:
   - Implement clean login + app views with explicit labels, semantic HTML/ARIA roles, error feedback states, and zero runtime console errors.
4. **End-to-End API + Browser Verification (`/qa`)**:
   - Launch background server with `qa-env start --cmd "..." --port <port> --health-path "/"`.
   - Verify REST endpoints with `qa-api call` / `qa-api suite`.
   - Drive real Chrome with `agent-browser` (log in using `qa.db` creds, test happy paths + bad input paths via DOM/forms, inspect `errors`, `console`, `network requests --status 400-599`, and `qa-env logs`).
   - Fix any discovered bugs, re-run ALL unit, API, and browser checks until zero failures, then run `qa-env stop` and `agent-browser close`.
   - Mark `TASKS.md` `[x]` and summarize verified test counts & logs.