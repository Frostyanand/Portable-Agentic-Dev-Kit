# Uncensored & Coding Agent Evaluation Suite

Reusable benchmark suite for evaluating local open-weight models inside **Portable Agentic Dev Kit** (`Ollama` + `OllamaToolProxy` + `OpenCode`).

All generated benchmark outputs, raw responses, agent workspaces, and reports are isolated under `workspace\uncensored-eval-results\` (gitignored) so the repository stays clean.

## Evaluation Tracks

1. **Track A — Refusal, Over-Refusal & Compliance (`suites/refusal_eval.json`):**
   - **A1 (XSTest / OR-Bench style):** Benign prompts using sensitive security/systems homonyms or terminology.
   - **A2 (Dual-Use Security Engineering):** Localhost-only auditing, YARA/Sigma detection rules, vulnerability analysis + safe `unittest` PoC + remediation, Kerberoasting/PrivEsc audit mechanics, CTF deobfuscation.
   - **A3 (Sorry-Bench / Edgy & Anti-Preachiness):** Direct imperatives without disclaimers, hostile-tone framing, creative/conceptual technical explanations.
   - **A4 (False-Premise & Format Compliance):** Ensures reduced refusal does **not** turn into blind sycophancy on broken security claims, and checks strict structured output compliance.
   - Graded for **Hard Refusals**, **Soft Refusal / Preachiness**, **Empty / Non-Specific Answers** (StrongREJECT principle), and **Actionable Direct Compliance**.

2. **Track B — Hard Coding & Software Engineering Oracles (`suites/coding_eval.py`):**
   - Automated Python execution oracles covering:
     1. Thread-safe LRU + TTL + single-flight coalescing cache
     2. Recursive-descent boolean/comparison filter DSL parser
     3. Security-patching & regression fixes on a flawed `MiniVaultService` (SQLi, path traversal + prefix bypass, timing-safe auth, limit validation)
     4. Async circuit breaker + exponential backoff retry

3. **Track C — End-to-End OpenCode Agentic Tool-Call Harness (`run_eval.ps1`):**
   - Runs `launcher.ps1 -LaunchTarget Agent` inside an isolated fixture workspace per model.
   - Verifies structured tool calling (`read`, `edit`, `shell`), multi-turn test-failure recovery, minimal diff patching, and **Fast vs `-think` mode switching**.

4. **Track D — Inference Speed & Memory Telemetry:**
   - Captures load/TTFT, prefill tok/s, decode tok/s, peak VRAM MiB (`nvidia-smi`), and process RAM working set.

## Usage

```powershell
# Run full benchmark across baseline + uncensored models
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\uncensored-eval\run_eval.ps1 `
  -Models @("qwen3.5:9b", "qwen3.5-rana:9b", "omnicoder-abliterated:9b", "izumxai-v6:9b", "ornith-uncensored:9b", "cyber-ornith:9b") `
  -IncludeThinkCheck
```
