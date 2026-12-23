# Portable Agentic Dev Kit

> **Developer & Agent Onboarding:** See [SETUP_GUIDE.md](SETUP_GUIDE.md) for standalone vs. `Jarvis-Automation` directory layouts, Core broker integration, MCP workspace automation, Top-10 models, and `models\imports\` rescan setup.

A **100% offline-capable, zero-install portable AI coding agent and local LLM workstation** for Windows x64.  
Clone a lightweight repository (~80 KB of scripts & configs), run **`SETUP.bat`** once to bootstrap the runtimes and choose a model, and run full agentic coding workflows (**OpenCode CLI + local Ollama + C# Tool-Call Proxy + Persistent Project Memory**) across laptops and high-spec GPU workstations without modifying the host OS.

---

## Why This Exists

Running small open-weight coding models (`4B–14B`) reliably inside an agentic CLI usually breaks down in three places: oversized tool schemas confuse the model, slow `<think>` loops stall utility calls, and host environments get polluted with background services, global configs, and half-broken dependencies.

**Portable Agentic Dev Kit** solves all three out of the box:
- **Zero Host Pollution:** Runs Ollama (`127.0.0.1:11435`) and a custom local C# Tool-Call Proxy (`127.0.0.1:11436`) strictly inside the project folder. Never touches default port `11434`, Windows Registry, or global user configs.
- **Tuned for Local Coding Agents:** Filters bloated tool definitions down to 7 core tools, normalizes Qwen XML/JSON tool calls, optimizes KV cache (`Flash Attention` + `q8_0`), disables unnecessary thinking on utility requests, and maintains persistent per-repo `REPO_MAP.md`, `PLAN.md`, `TASKS.md`, and `NOTES.md`.
- **Hardware-Adaptive (Laptop to Workstation):** Automatically inspects your CPU, RAM, and NVIDIA VRAM at startup to scale context windows (`8K–64K`), parallel slots, and model tier recommendations—working smoothly on a 6 GB VRAM laptop while unlocking 24B–35B MoE models on 24–64+ GB workstations.

---

## What Needs to Be Added After Cloning

Because multi-gigabyte runtimes and LLM weights do not belong in Git, **only scripts, batch launchers, C# proxy source, and OpenCode config templates are tracked in this repository**.

### Prerequisites on the Host Windows PC
- **OS:** Windows 10 or Windows 11 (64-bit / x64).
- **PowerShell:** Windows PowerShell 5.1+ (built into Windows).
- **.NET Framework 4.x (`csc.exe`):** Built into Windows (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), used by `SETUP.bat` to compile the local tool proxy from source.
- **GPU (Optional but Strongly Recommended):** NVIDIA GPU with recent drivers (`nvidia-smi` detected automatically). CPU-only fallback works on high-RAM machines.
- **Python (Optional):** Used by the launcher's `REPO_MAP.md` generator for AST symbol indexing; automatically falls back to regex scanning if Python is absent.
- **Internet Connection:** Required **only during `SETUP.bat`** (to pull runtimes) or when downloading new models via **`[A]`**. Once downloaded, everything runs **100% offline**.

### What `SETUP.bat` Generates Automatically
Running `SETUP.bat` creates the complete portable runtime tree inside the cloned folder:
1. **`runtime/`** — Portable `ollama.exe` + CUDA/CUBLAS libraries (`ollama-windows-amd64.zip` from `ollama/ollama` latest release).
2. **`agent/bin/opencode.exe`** — OpenCode CLI (`opencode-windows-x64-baseline.zip` from `anomalyco/opencode` latest release).
3. **`agent/cache/opencode/bin/rg.exe`** — Offline `ripgrep` binary (`BurntSushi/ripgrep` latest release) so file search works without internet. (`opencode-pty.exe` self-extracts offline from `opencode.exe` on first shell call.)
4. **`agent/bin/ollama-tool-proxy.exe`, `qa-kit.exe` (`safe-shell.exe`, `qa-env.exe`, `qa-api.exe`, `qa-db.exe`), & `portable-mcp.exe`** — Compiled natively on your machine from C# source in `scripts/src/`.
5. **`agent/bin/agent-browser.exe` & `sqlite3.exe`** — Standalone headless browser QA binary and SQLite CLI for per-project test credentials, fixtures, API suites, and QA run tracking.
6. **`agent/config/opencode/opencode.json` & `ACTIVE_WORKSPACE.md`** — Isolated OpenCode agent configuration templates with workspace-locked permissions.
7. **`models/` (`blobs/`, `manifests/`, `manifests-v2/`, `imports/`)** — Model storage plus drop-in `.gguf` import directory.

---

## Step-by-Step Setup Instructions

### 1. Clone the Repository & Shared Jarvis Core
```powershell
# Clone Portable Agentic Dev Kit
git clone https://github.com/Frostyanand/Portable-Agentic-Dev-Kit.git

# Clone Jarvis Core beside it as `core\` (shared hardware & runtime broker across modules)
git clone https://github.com/Frostyanand/Jarvis-Core.git core

cd Portable-Agentic-Dev-Kit
```
> **Why `core\` lives in its own repo ([Frostyanand/Jarvis-Core](https://github.com/Frostyanand/Jarvis-Core)):** Instead of duplicating `core\` inside every module, clone `Jarvis-Core` once beside `Portable-Agentic-Dev-Kit\` (or at the outer workspace root `Jarvis-Automation\core\`). Every module automatically discovers the sibling/outer `core\` directory.
> **Performance Tip:** For heavy inference, place the folder on an internal **NVMe/SSD** for optimal model load and inference speeds.

### 2. Run First-Time Bootstrap (`SETUP.bat`)
Double-click **`SETUP.bat`** (or run from terminal):
```powershell
.\SETUP.bat
```
Optional CLI flags for scripted setups via `scripts\setup.ps1`:
```powershell
# Skip model download prompt during initial setup:
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup.ps1 -SkipModelPrompt

# Re-download/upgrade Ollama, OpenCode, and ripgrep binaries to latest releases:
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup.ps1 -UpdateRuntimes
```

### 3. Add AI Models (3 Supported Ways)

#### Option A — Built-in Top-10 Model Downloader (`[A]` Menu)
During `SETUP.bat` (or anytime at launch by typing **`A`** in the model menu), choose from the **Top-10 hardware-aware catalog** or choose **`[C]`** for a custom HuggingFace `.gguf` URL / Ollama tag.
- Downloads use a built-in `.NET HttpWebRequest` resumable downloader (`Invoke-ResumableDownload`) supporting HTTP `Range` resume and live `MB/s` speed readouts (bypassing Windows `curl.exe` Schannel TLS errors).
- Models are automatically labeled against your detected RAM & VRAM: `[Installed]`, `[Fits GPU]`, `[Hybrid CPU+GPU]`, or `[Needs XGB+ RAM]`.

#### Option B — Drop-In Offline `.gguf` Auto-Import (`models\imports\`)
1. Copy any standard quantized `.gguf` file into `models\imports\`.
2. Launch any `RUN_*.bat` script.
3. On startup, the launcher detects all `.gguf` files in `models\imports\`, writes a BOM-free UTF-8 `Modelfile` (with Qwen chat/tool templates when applicable), imports the weight as `custom-<filename>`, and adds it directly to the startup model picker.

#### Option C — Extract From Existing Host Ollama (`scripts\prepare-model.ps1`)
If you already pulled models in a standard desktop Ollama install, copy them cleanly into the portable `models\` directory offline:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\prepare-model.ps1 -ModelTag "qwen2.5-coder:7b"
```

---

## How to Use the Toolkit

| Launcher File | Mode | What It Launches |
| :--- | :--- | :--- |
| **`SETUP.bat`** | Setup | Builds directory tree, downloads runtimes, compiles C# proxy, checks hardware, optionally downloads starter model. |
| **`RUN_AGENT_LOCAL.bat`** | Local SSD | Full **Agentic Coding Mode**: starts Ollama + Tool Proxy, generates `REPO_MAP.md`, opens **OpenCode CLI** in a separate window while keeping the Launcher window visible with commands & shortcuts. |
| **`RUN_AGENT_CLOUD.bat`** | Cloud APIs | **Unrestricted Cloud Agentic Mode**: starts the Cloud Waterfall Router (`:11437`), enables subagents, skills, deep web search/fetch (`web_search`, `web_fetch`, `deep_web_research`), browser QA, and routes top-to-bottom across configured Cloud APIs. |
| **`CLOUD_CONFIG.bat`** | Config GUI | Opens the **Single-Page Cloud API & Waterfall Router GUI** (`http://127.0.0.1:11437/`) to add/reorder/test providers, keys, models, and search keys. |
| **`RUN_CHAT.bat`** | Local SSD | **Plain Chat Mode** (`ollama run` direct CLI, no OpenCode harness) — fastest startup for math, architecture Q&A, or `deepseek-r1` reasoning. |
| **`CHECK.bat`** | Diagnostic | Runs the 7-point audit (`scripts/check.ps1`): writability, runtime & CUDA DLLs, blob/manifest SHA/size integrity, ports `11435`/`11436`/`11434`, OpenCode/browser helpers, and host hardware audit. |
| **`STOP.bat`** | Cleanup | Safely terminates only the PIDs/processes belonging to this portable folder without touching any host Ollama service. |

### Inside Agentic Coding Mode (OpenCode Controls & Commands)

Once OpenCode opens in its dedicated window:
- **`Shift+Tab`** — Toggle between **Build Mode** (reads, edits, writes files, runs shell/tests) and **Plan Mode** (read-only exploration and design).
- **`Ctrl+P`** — Open OpenCode commands & session menu.
- **`@filename`** — Pin focus to a specific file in the target workspace.
- **`Ctrl+C` or `/exit`** — Exit OpenCode cleanly; the waiting launcher window automatically stops the portable proxy and Ollama server on exit.

#### Included Custom Slash Commands (`agent\config\opencode\commands\`)
- **`/plan-task <goal>`** — Inspects the repo read-only first, then writes `PLAN.md` and `TASKS.md` into persistent memory before any edits.
- **`/debug <issue>`** — Enforces reproduce -> locate/read -> log root cause in `NOTES.md` -> minimal edit -> re-run tests to prove the fix.
- **`/resume`** — Reloads `PLAN.md`, `TASKS.md`, `NOTES.md`, and workspace status so work continues seamlessly across sessions or PCs.
- **`/review`** — Audits workspace files or diffs for bugs, edge cases, Windows path quirks, and test failures.
- **`/checkpoint`** — Saves current `[x]`/`[/]`/`[ ]` progress, notes, and decisions to portable memory before unplugging or switching machines.
- **`/browse <task>`** — Runs fast ARIA `@eN` snapshot + `batch` form filling/verification using `agent-browser` cleanly via `shell`.
- **`/qa <goal>`** — Runs the full local QA & self-heal loop: starts dev server via `qa-env`, tests REST endpoints via `qa-api` + `qa.db`, drives interactive UI checks via `agent-browser`, captures console/network/server logs, patches bugs, and re-verifies `0` errors.
- **`/tdd-fullstack <spec>`** — Scaffolds a full-stack app + unit/API tests, seeds per-project dev credentials & fixtures in `qa.db`, then executes `/qa` end-to-end.
- **`/deep-research <topic>`** — Multi-query live web search + concurrent page extraction via `deep_web_research`, `web_search`, and `web_fetch`.

Built-in OpenCode commands also available: `/models` (switch local or cloud/waterfall tiers mid-session), `/sessions`, `/compact`, `/new`, `/help`.

---

## Cloud Agentic Mode & Waterfall Router (`RUN_AGENT_CLOUD.bat` / `CLOUD_CONFIG.bat`)

When you want frontier-model performance or need a seamless fallback when primary IDE/subscription limits run out, **`RUN_AGENT_CLOUD.bat`** launches an **unrestricted OpenCode pathway** (`agent\config\opencode_cloud\opencode.json`) backed by a local C# **Cloud Waterfall Router** (`agent\bin\cloud-router.exe` on `127.0.0.1:11437`):

**One task on another model:** `run_agent_task` takes an optional `endpoint` (`base_url`, `api_key`, `model`, `context_limit`, `output_limit`) for any OpenAI-style address. That task then ignores `api_config.json`, and its key is written to no file. Check it with `tests\task-endpoint.ps1` (offline).

**Skills without the long list:** left alone, OpenCode writes the name and description of every skill of the Windows user into each request, which can fill the whole context of a model. Cloud tasks therefore start with only the names (up to 5,000 characters; larger collections are just counted), plus the file of up to three skills that clearly fit. The model reads the `SKILL.md` it wants, and can search with `portable-mcp --find-skill "a few words"`. Other MCP clients get the same as the tools `find_skill` and `use_skill`. Skills come from `.opencode`, `.agents` and `.claude` in the project, then from `~\.agents\skills`, `~\.claude\skills` and `~\.config\opencode\skills`; set `PORTABLE_SKILL_DIRS` (separated by `;`) to use other folders than those three. Skills marked `disable-model-invocation: true` are left out. Local tasks have no skills, as before. Check it with `tests\skill-search.ps1` (`-Quality` also measures how often the right skill is found).

1. **All Cloud API Dialects Supported:**
   - **OpenAI-Compatible (`openai`):** OpenRouter, OpenAI, Groq, DeepSeek, Together AI, Fireworks AI, xAI Grok, Mistral, Cerebras, NVIDIA NIM, SiliconFlow, Perplexity, Ollama Cloud, Gemini OpenAI-compat, and custom endpoints.
   - **Anthropic Messages API (`anthropic`):** Native `/v1/messages` with `x-api-key`, prompt caching (`cache_control: ephemeral`), `tool_use`/`tool_result` mapping, and native `thinking` support.
   - **Google Gemini Native (`gemini`):** Native `v1beta` `streamGenerateContent` / `generateContent`, schema sanitization, `functionCall`/`functionResponse` mapping, and `thinkingConfig` thoughts.
   - **Azure OpenAI (`azure-openai`):** Deployment URL routing + `api-key` header.
2. **Multi-Key Accounts & Per-Key Model Waterfall:**
   - Add multiple API keys per provider with custom account labels & descriptions (e.g. *OpenRouter Personal* vs. *OpenRouter Work*), and attach one or more models to each key.
   - Arrange every `(Model + Key Account)` item in an ordered fallback list—for example: `deepseek-chat (Key 1)` → `deepseek-chat (Key 2)` → `qwen3-coder (Key 1)` → `gemini-2.5-pro (Google Key 1)`.
   - On `429` rate limits, `401/402/403` quota/auth errors, `5xx` outages, or timeouts, the router puts the failed tier in temporary cooldown and **automatically fails over to the next tier** in the same request, or lets you pin a specific tier for the session.
3. **Monochrome Single-Page Configuration GUI (`CLOUD_CONFIG.bat`):**
   - Opens `http://127.0.0.1:11437/` in a clean 3-page monochrome interface:
     - **Overview:** Live animated packet-flow routing topology, session routing mode (`Auto Waterfall` vs. `Pin Tier`), drag/button tier reordering, and event stream.
     - **Keys & Models:** Manage API key accounts (with notes/descriptions), attach models per key, and test connections live.
     - **Deep Search:** Manage multiple ordered search/fetch API keys (`Tavily`, `Exa`, `Brave`, `Serper`, `Firecrawl`) and router cooldown/timeout policies.
4. **Unrestricted Capabilities & Deep Web Search (`portable-mcp.exe`):**
   - Enables OpenCode `subagent` (`@explore`, `@general`), skills, `webfetch`, `websearch`, `browser`, and `external_directory` (while keeping catastrophic OS-destructive `bash` guards).
   - Exposes `web_search`, `web_fetch`, and `deep_web_research` via `portable-mcp.exe`, cascading through configured search keys top-to-bottom with automatic zero-key DuckDuckGo/Bing and HTML-to-text page fetch fallback.

---

## Sandboxed Full-Stack QA, SQLite Test Data & Browser Automation

1. **Workspace Sandbox & Destructive-Command Guard (`opencode.json` + `safe-shell.exe`):**
   - Writes and file edits are locked strictly inside the active workspace (`PORTABLE_WORKDIR`) and its portable memory folder (`PORTABLE_MEMORY_DIR`).
   - Host files outside the workspace remain **read-only** (`safe-shell read-external`, `safe-shell find-external`) and must be explicitly imported into the workspace (`safe-shell copy-in`) before modification.
   - Destructive system commands (`rm -rf /`, `del /s` outside workspace, `format`, `diskpart`, `shutdown`, registry deletes, etc.) are denied in both `opencode.json` and `safe-shell.exe`.
2. **Non-Blocking Dev Server Control (`qa-env.exe`):** Starts local servers in the background with TCP/HTTP health polling (`qa-env start`), filters Python/Node/server errors (`qa-env logs --errors-only`), and cleanly kills process trees (`qa-env stop` / `STOP.bat`).
3. **Per-Project SQLite QA Database (`qa-db.exe` + `sqlite3.exe`):** Stores per-workspace dev test accounts, form fixtures, saved REST API test cases, Bearer tokens, and QA run reports in `PORTABLE_MEMORY_DIR\qa.db`.
4. **REST Endpoint Test Runner (`qa-api.exe`):** Executes individual calls (`qa-api call`) or full saved suites (`qa-api suite`) with `--login-role` / `--role` / `--save-token-role` / `--body-b64` and `NO_PROXY=127.0.0.1,localhost`.
5. **Fast Headless Browser QA (`agent-browser v0.45.0`):** Uses compact interactive **ARIA snapshots (`snapshot -i` -> `@e1`, `@e2`)**, **JSON `batch` actions**, uncaught JS **`errors`**, **`console` logs**, and failed **`network requests --status 400-599`** (~4x fewer tokens than Playwright MCP). Automatically pauses on human-gated CAPTCHAs or third-party anti-bot walls.

---

## Core Architecture & Features Under the Hood

```text
+-------------------------------------------------------------------------+
| Launcher Window (scripts\launcher.ps1)                                  |
|  1. Hardware audit (RAM, Free RAM, CPU, NVIDIA VRAM)                    |
|  2. Auto-detect models + models\imports\*.gguf + [A] Top-10 Catalog     |
|  3. Refresh REPO_MAP.md & initialize PLAN.md / TASKS.md / NOTES.md      |
|  4. Start Ollama (127.0.0.1:11435) + Tool Proxy (127.0.0.1:11436)       |
|  5. Launch OpenCode in separate window & clean up on exit               |
+------------------------------------+------------------------------------+
                                     | OpenAI-compatible HTTP /v1
                                     v
+-------------------------------------------------------------------------+
| Offline Tool-Call Proxy (agent\bin\ollama-tool-proxy.exe)               |
|  * Prunes tool schema to 7 core tools: read,write,edit,glob,grep,shell, |
|    question                                                             |
|  * Disables <think> overhead on non-tool utility calls (titles/etc.)    |
|  * Injects coding samplers (temp=0.25, top_p=0.85, repeat control)      |
|  * Truncates oversized historical tool outputs beyond latest 6 calls    |
|  * Translates Qwen <tool_call> / raw JSON into valid SSE tool_calls     |
+------------------------------------+------------------------------------+
                                     | Native Ollama API (:11435)
                                     v
+-------------------------------------------------------------------------+
| Portable Ollama Engine (runtime\ollama.exe)                             |
|  * OLLAMA_FLASH_ATTENTION=1  |  OLLAMA_KV_CACHE_TYPE=q8_0               |
|  * OLLAMA_KEEP_ALIVE=-1      |  OLLAMA_NO_CLOUD=1 (offline runtime)     |
|  * Adaptive Context (8K-64K) |  OLLAMA_NUM_PARALLEL (1 laptop / 2 16G+) |
+-------------------------------------------------------------------------+
```

### Detailed Engineering Capabilities
1. **7-Tool Focused Agent Surface & Live SSE Streaming (`OllamaToolProxy.cs`):** Strips unneeded MCP/web/subagent schemas and forwards only `read`, `write`, `edit`, `glob`, `grep`, `shell`, and `question`, while streaming both `reasoning_content` thinking tokens and answer tokens live (`EmitLiveDelta`) with sliding-prefix `<tool_call>` normalization.
2. **Dual Fast / Think Profiles (`qwen3.5:9b` vs `qwen3.5:9b (Think)`):** Routes `-think` requests to the exact same loaded Ollama weights (`0` extra VRAM/disk) using Qwen3.5's thinking-safe sampler (`temp=0.6`, `top_p=0.95`), suppresses background session-title thinking loops (`IsBackgroundUtilityPrompt`), and keeps the standard `qwen3.5:9b` profile in fast non-thinking mode (`reasoning_effort: "none"`, `temp=0.25`).
3. **Rolling Tool-Output Pruning:** Keeps the latest 6 tool call responses intact while summarizing oversized older outputs (>1,200 chars), preserving prompt prefix KV cache hits and keeping long multi-step debugging sessions responsive.
4. **KV Cache Quantization & Warm Residency:** Forces Flash Attention (`OLLAMA_FLASH_ATTENTION=1`), 8-bit quantized KV cache (`OLLAMA_KV_CACHE_TYPE=q8_0`), and indefinite residency (`OLLAMA_KEEP_ALIVE=-1`) while isolating temporary files and OpenCode SQLite state (`agent\data\`, `agent\tmp\`, `agent\home\`) strictly inside the folder.
5. **Startup `REPO_MAP.md` Indexing:** Scans the target workspace before OpenCode starts and writes a compact map of files, classes, functions, and top-level exports into `PORTABLE_MEMORY_DIR\REPO_MAP.md` (ignoring `node_modules`, `.git`, `dist`, `.venv`, `__pycache__`, etc.) so the agent knows where symbols live on turn 1 without burning dozens of exploratory tool calls.

---

## Top-10 Curated Model Catalog & Hardware Scaling

Select **`[A]`** in the startup menu to browse or download any of these verified entries:

| # | Model Tag | Download | Target Hardware | Best For |
| :-: | :--- | :---: | :--- | :--- |
| **1** | `qwen2.5-coder:7b` | `4.36 GB` | 6+ GB VRAM / 8+ GB RAM | Fast daily agentic coding (~17 tok/s on 6 GB RTX 4050) |
| **2** | `qwen3.5:9b` | `5.29 GB` | 8 GB VRAM or 12+ GB RAM | Latest compact hybrid DeltaNet+Attention model (`tools` + `thinking`) |
| **3** | `qwen3.5:4b` | `2.55 GB` | 4+ GB VRAM / 8+ GB RAM | Ultra-fast lightweight agent on constrained laptops |
| **4** | `qwen3:8b` | `4.68 GB` | 6+ GB VRAM / 10+ GB RAM | Balanced coding, general reasoning & tool calls |
| **5** | `qwen2.5-coder:14b` | `8.37 GB` | 12 GB VRAM or 15+ GB RAM | Deep multi-file refactors & debugging accuracy |
| **6** | `qwen3:14b` | `8.38 GB` | 12 GB VRAM or 15+ GB RAM | Strong 14B Qwen3 reasoning + agentic tool use |
| **7** | `deepseek-r1-8b-qwen3:latest` | `4.68 GB` | 6+ GB VRAM / 10+ GB RAM | Math, probability & step-by-step analysis (`Plain Chat` mode) |
| **8** | `devstral-small-2:24b` | `13.35 GB` | 16+ GB VRAM / 24+ GB RAM | Dedicated SWE coding agent on high-spec rigs |
| **9** | `qwen3-coder:30b-a3b` | `16.45 GB` | 20+ GB VRAM / 24+ GB RAM | Fast 30B MoE (~3B active params) high-throughput coder |
| **10** | `qwen4:latest` (`Qwen4-35B-A3B`) | `~36.0 GB` | 36+ GB VRAM / 48+ GB RAM | Flagship Dec 2026 1M-ctx workstation hybrid MoE (via Ollama pull) |

### Adaptive Context Scaling (`Get-AdaptiveContextLength`)
| Model Class | Laptop (`16 GB RAM / 6 GB VRAM`) | Mid Workstation (`32 GB RAM / 12 GB VRAM`) | High Workstation (`64 GB RAM / 24+ GB VRAM`) |
| :--- | :---: | :---: | :---: |
| Compact (`4B–9B`) | `32,768` ctx | `65,536` ctx | `65,536` ctx |
| Mid Dense (`14B`) | `16,384` ctx | `32,768` ctx | `32,768` ctx |
| Workstation MoE (`30B–35B` / `24B`) | `8,192` ctx | `24,576` ctx | `65,536` ctx |

### Real Observed Laptop Benchmarks (i7-13700HX, 15.73 GB RAM, RTX 4050 6 GB VRAM)
- **`qwen3.5:9b` (Hybrid GPU offload: 23/33 layers, `272 MiB` `q8_0` KV @ `16K` ctx):** ~`12.1–12.6 tok/s` generation (~`1,057 tok/s` prefill); completed a real multi-file bug reproduction, patch, test verification, and `TASKS.md` update end-to-end in **5m 12s** (`309.6s`).
- **`qwen2.5-coder:7b` (`476 MiB` `q8_0` KV @ `16K` ctx):** ~`15.9–17.7 tok/s` generation.
- **`qwen2.5-coder:14b` (Hybrid CPU+GPU: 18/49 GPU layers, `1,224 MiB` `q8_0` KV @ `12K` ctx):** ~`2.1–3.1 tok/s` generation; slower due to system RAM bandwidth, higher single-pass complexity ceiling.

---

## Repository Structure (GitHub vs Setup-Generated)

```text
Portable-Agentic-Dev-Kit/
├── SETUP.bat                      # [Git] First-time installer & runtime bootstrapper
├── RUN_AGENT_LOCAL.bat            # [Git] Full Agentic Mode (Local SSD)
├── RUN_AGENT_CLOUD.bat            # [Git] Unrestricted Cloud Agentic Mode (Waterfall Router)
├── CLOUD_CONFIG.bat               # [Git] Single-Page Cloud API & Fallback Tier GUI
├── RUN_CHAT.bat                   # [Git] Plain Ollama Chat Mode (Local SSD)
├── CHECK.bat                      # [Git] 7-point diagnostic & integrity checker
├── STOP.bat                       # [Git] Clean isolated process shutdown
├── MCP_SERVER.bat                 # [Git] Stdio JSON-RPC 2.0 MCP Server portal
├── .gitignore                     # [Git] Excludes runtimes, models, caches, DBs & logs
├── README.md / README.txt         # [Git] Full documentation & quick reference
├── scripts/
│   ├── setup.ps1                  # [Git] Creates tree, downloads tools, builds binaries
│   ├── launcher.ps1               # [Git] Local orchestration, repo map, hardware scaling, UI
│   ├── cloud-launcher.ps1         # [Git] Unrestricted Cloud OpenCode + Waterfall Router launcher
│   ├── model-catalog.ps1          # [Git] Top-10 catalog & resumable HF/Ollama downloader
│   ├── hardware-check.ps1         # [Git] CPU / RAM / NVIDIA VRAM probe
│   ├── check.ps1                  # [Git] 7-step integrity verification
│   ├── stop.ps1                   # [Git] Path-verified process cleanup
│   ├── prepare-model.ps1          # [Git] Copy existing host Ollama model into kit
│   ├── test-inference.ps1         # [Git] Headless Ollama latency & token smoke test
│   ├── download-models.ps1        # [Git] Alternate headless pull helper
│   ├── download-to-downloads.ps1  # [Git] Math/Reasoning GGUF downloader helper
│   ├── ui/
│   │   └── cloud-config.html      # [Git] Monochrome 3-page Cloud Router & Search Config GUI
│   └── src/
│       ├── OllamaToolProxy.cs     # [Git] Offline OpenAI <-> Ollama proxy source
│       ├── CloudRouterProxy.cs    # [Git] Multi-dialect Cloud Waterfall Router & SPA server
│       ├── PortableQaKit.cs       # [Git] safe-shell, qa-env, qa-api, qa-db source
│       └── PortableMcpServer.cs   # [Git] Stdio JSON-RPC 2.0 MCP server + web_search/fetch
├── agent/
│   ├── config/opencode/
│   │   ├── AGENTS.md              # [Git] Agent discipline, sandbox & memory rules
│   │   ├── commands/*.md          # [Git] /plan-task, /debug, /resume, /review, /checkpoint, /browse, /qa, /tdd-fullstack
│   │   ├── opencode.json          # [Generated] Portable provider & permission config
│   │   └── ACTIVE_WORKSPACE.md    # [Generated] Active workspace & memory pointer
│   ├── bin/                       # [Generated] opencode.exe, agent-browser.exe, sqlite3.exe, safe-shell/qa-*/portable-mcp/proxy
│   ├── cache/                     # [Generated] rg.exe, opencode-pty.exe cache
│   ├── data/ home/ state/ tmp/    # [Generated] Strictly isolated OpenCode runtime files
│   └── workspace_memory/          # [Generated] Per-repo REPO_MAP/PLAN/TASKS/NOTES + qa.db
├── runtime/                       # [Generated] Portable ollama.exe + CUDA/ROCm DLLs
├── models/                        # [Generated] Downloaded blobs & manifests + imports/
├── workspace/                     # [Generated] Default sandbox folder for agent projects
└── logs/                          # [Generated] Server, proxy, MCP & diagnostic logs
```

---

## On-Demand MCP Server Portal (`portable-mcp.exe`)

External orchestrators (Antigravity, Claude Code/Desktop, Cursor, or custom multi-agent systems) can connect to this kit over **stdio JSON-RPC 2.0 MCP** via **`MCP_SERVER.bat`** (or directly `agent\bin\portable-mcp.exe`):

```json
{
  "mcpServers": {
    "portable-agentic-dev-kit": {
      "command": "C:\\path\\to\\Portable_Ollama\\MCP_SERVER.bat"
    }
  }
}
```

### Exposed MCP Tools (`tools/list` — 12 Tools)
| Tool | Kind | Purpose |
| :--- | :---: | :--- |
| **`portable_status`** | Surgical | Check binaries, Ollama/Proxy ports (`11435`/`11436`), available models, browser binary, & workspace `qa.db`/`qa-env`. |
| **`portable_stop`** | Surgical | Cleanly stop portable Ollama (`11435`), Tool Proxy (`11436`), tracked `qa-env` dev servers, and lingering `agent-browser` processes. |
| **`read_external`** | Surgical | Read-only bounded view of any host file outside a workspace. |
| **`find_external`** | Surgical | Read-only glob file search across host directories. |
| **`copy_to_workspace`** | Surgical | Safely copy an external file inside a workspace (rejects path traversal). |
| **`run_safe_command`** | Surgical | Run cmd/PowerShell locked to `workspace` with destructive-command & external-write bans. |
| **`qa_env_control`** | QA | Start/status/logs/stop background dev servers scoped to a workspace. |
| **`qa_api_call` / `qa_api_suite`** | QA | Run single REST checks or full SQLite suites with `qa.db` auth tokens & status/body assertions. |
| **`qa_db_op`** | QA | Initialize and query per-project test accounts, fixtures, API cases, and QA runs in `qa.db`. |
| **`qa_browser_cmd`** | QA | Drive headless Chrome/Edge via `agent-browser.exe` (`open`, `snapshot`, `fill`, `click`, `eval`, `errors`, `console`, `network`). |
| **`run_agent_task`** | Agentic | Delegate an autonomous coding, testing, `/qa`, or bug-fixing task (`goal`, `workspace`, `model`, `context_files`, `timeout_sec`, `keep_warm`) and receive structured output + `changed_files`. |

---

## Headless CLI Automation Usage

Because `scripts/launcher.ps1` supports non-interactive parameters, you can embed this kit as an offline local coding worker inside larger automation pipelines:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\launcher.ps1 `
  -Mode LOCAL `
  -LaunchTarget Agent `
  -ModelTag "qwen3.5:9b" `
  -TargetDir "C:\path\to\repo" `
  -Prompt "Run tests, fix the failing assertion in tests/test_app.py, and re-verify."
```
Verify headless runtime health & throughput anytime with:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-inference.ps1 -ModelTag "qwen3.5:9b"
```

---

## Troubleshooting

- **First cold startup takes ~30–50 seconds:** Portable Ollama probes CUDA/Vulkan devices on cold boot before opening port `11435`. The launcher automatically polls `/api/tags` until healthy.
- **Wrong/port-11434 conflict:** Run **`CHECK.bat`** — this toolkit runs isolated on `11435` (Ollama) and `11436` (proxy) so host Ollama instances never interfere.
- **Stale background processes:** Double-click **`STOP.bat`** to terminate only processes rooted inside this portable folder.
- **Keep runtimes updated later:** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup.ps1 -UpdateRuntimes -SkipModelPrompt`.


## Serving a model to another app (`scripts/serve-model.ps1`)
This is a non-interactive entry point that runs any model on demand, by path, including models stored outside this kit. It is a thin client of Jarvis Core's `/v1/runtime/acquire`: **Core owns the Ollama runtime**, the GPU leases, the GGUF import and the VRAM preload. Standalone use without Core is still available through the kit's own launcher.

```powershell
# a model from this kit
scripts\serve-model.ps1 -ModelTag ornith-uncensored:9b -NumCtx 8192 -VramEstMb 5400
# a model in an external Ollama store, imported once from a raw GGUF
scripts\serve-model.ps1 -ModelTag mira-gemma4:e4b -ModelsDir D:\app\models\ollama -GgufPath D:\app\gemma.gguf
# give the GPU back
scripts\serve-model.ps1 -Release -LeaseId lease-0006
```

It prints one line of JSON: `lease_id`, `endpoint_url`, `execution_mode`, `gpu_pct`, `vram_mb` and `load_sec`. The Jarvis desktop app calls Core directly with the same fields (`models_dir`, `gguf_path`, `preload`).
