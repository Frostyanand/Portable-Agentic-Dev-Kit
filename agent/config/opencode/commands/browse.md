---
description: Fast token-efficient browser automation & form filling using agent-browser (ARIA @eN snapshots + batch)
---
Perform the browser task described by the user: $ARGUMENTS

Follow the modern token-efficient `agent-browser` CLI workflow strictly via the `shell` tool:
1. `agent-browser.exe` is already on `PATH` and `$env:AGENT_BROWSER_EXECUTABLE_PATH` points to your local Chrome/Edge binary (pass `--auto-connect` only when attaching to an existing browser started with remote debugging).
2. **Navigate & Compact Snapshot**:
   - `agent-browser open "<url>"`
   - `agent-browser snapshot -i`
   - Work strictly with compact interactive refs (`@e1`, `@e2`, ...); never dump raw page HTML.
3. **Batch Fill Forms (`batch` via JSON)**:
   - Chain multiple actions via a temporary JSON file (avoiding PowerShell quote-stripping issues): write an array like `[["fill","@e3","Jane Doe"],["fill","@e4","jane@example.com"],["click","@e2"]]` and run `cmd /c "agent-browser batch --bail < batch.json"`.
4. **Diff & Verify**:
   - After submitting or advancing a page, run `agent-browser diff snapshot` or `agent-browser snapshot -i` to verify the updated UI or catch validation errors.
5. **Respect Login & Anti-Bot Walls**:
   - If you hit a login wall, MFA prompt, CAPTCHA, or anti-bot challenge, **STOP immediately** and ask the user to complete it directly. Never attempt to bypass CAPTCHAs or anti-bot gates.
6. Run `agent-browser close` when finished with a standalone headless session.