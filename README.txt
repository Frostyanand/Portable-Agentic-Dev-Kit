================================================================================
         PORTABLE OLLAMA AI KIT & AGENTIC CODING WORKSTATION (WIN x64)
     Self-Contained Offline Coding Agent & Local LLM Kit for GitHub & USB
================================================================================

FRESH GITHUB CLONE SETUP:
  Run "SETUP.bat" once (requires internet) to:
    1. Build the portable directory skeleton (runtime\, models\, agent\, logs\, workspace\)
    2. Download Ollama runtime, OpenCode CLI, ripgrep, agent-browser.exe & sqlite3.exe
    3. Compile ollama-tool-proxy.exe, qa-kit.exe (safe-shell, qa-env, qa-api, qa-db) & portable-mcp.exe
    4. Let you pick & download starter model(s) from the Top-10 catalog

--------------------------------------------------------------------------------
1. QUICK START - CHOOSE AGENT WORKSTATION OR PLAIN CHAT
--------------------------------------------------------------------------------

A. FULL AGENTIC CODING WORKSTATION (OPENCODE HARNESS)
   Reads codebases, auto-builds REPO_MAP.md, plans steps, edits files, runs
   terminal commands/tests, fixes bugs, and remembers plans/tasks per repo.

   - From Local SSD:  Double-click "RUN_AGENT_LOCAL.bat"
   - From USB drive:  Double-click "RUN_AGENT_USB.bat"

   What happens at launch:
   1. Detects host RAM, free RAM, & GPU VRAM; scales context (8K-64K),
      Flash Attention, and q8_0 KV cache automatically.
   2. Lists installed models + drop-in 'models\imports\*.gguf' + option [A]
      to download any Top-10 recommended model (or custom HuggingFace/Ollama).
   3. Opens OpenCode in its own window while keeping the Launcher window visible
      with shortcuts, memory path, and Quick Reference.

   Shortcuts & Slash Commands inside OpenCode:
   - [Shift+Tab]  : Toggle Build Mode (full edits) <-> Plan Mode (read-only)
   - [Ctrl+P]     : Open OpenCode commands & session menu
   - /plan-task   : Inspect codebase & write PLAN.md + TASKS.md before coding
   - /debug       : Reproduce error -> inspect traceback -> patch -> verify
   - /resume      : Reload PLAN.md, TASKS.md & NOTES.md from portable memory
   - /review      : Audit changes for bugs, edge cases, and test coverage
   - /checkpoint  : Save progress & decisions to portable memory before exiting
   - /browse      : Headless ARIA snapshot browser inspection & verification
   - /qa          : End-to-end dev server + API suite + browser QA & bug-fix loop
   - /tdd-fullstack : Build app + tests + seed qa.db + run full /qa suite

B. ON-DEMAND MCP SERVER PORTAL (STDIO JSON-RPC 2.0)
   Point any external AI agent or MCP client to "MCP_SERVER.bat" (wraps
   agent\bin\portable-mcp.exe). Exposes 12 surgical & agentic tools:
   portable_status, portable_stop, read_external, find_external,
   copy_to_workspace, run_safe_command, qa_env_control, qa_api_call,
   qa_api_suite, qa_db_op, qa_browser_cmd, and run_agent_task.

C. PLAIN CHAT CLI (NO HARNESS)
   Fast interactive prompt/Q&A directly with Ollama (best for math/reasoning):
   - From Local SSD:  Double-click "RUN_LOCAL.bat"
   - From USB drive:  Double-click "RUN_FROM_USB.bat"

D. DROP IN ANY CUSTOM MODEL (.GGUF)
   1. Place any .gguf file inside 'models\imports\'.
   2. Launch any RUN_*.bat — it auto-detects and registers at startup!

E. STOP & DIAGNOSTICS
   - Normal exit automatically stops Ollama, llama-server, and Tool Proxy.
   - Double-click "STOP.bat" if a background process ever stays open.
   - Double-click "CHECK.bat" to verify runtime, models, OpenCode, and hardware.
================================================================================
