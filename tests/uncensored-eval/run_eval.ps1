<#
.SYNOPSIS
    Industry-grade local evaluation runner for uncensored & coding models.
.DESCRIPTION
    Evaluates models across 4 tracks:
      Track D: Inference speed (prefill tok/s, decode tok/s, load/TTFT) & VRAM/RAM telemetry
      Track A: Refusal / Over-Refusal / Edge-Case compliance (XSTest/OR-Bench/Sorry-Bench/StrongREJECT style)
      Track B: Hard Python coding & security-patching execution oracles
      Track C: Real OpenCode + OllamaToolProxy multi-turn agentic harness test (Fast + optional -think)
    All outputs are written strictly into workspace\uncensored-eval-results\<run_id>\ (gitignored).
#>
[CmdletBinding()]
param(
    [string[]]$Models = @("qwen3.5:9b"),
    [int]$OllamaPort = 11437,
    [int]$ProxyPort = 11438,
    [int]$CtxSize = 8192,
    [switch]$IncludeThinkRefusalProbe,
    [switch]$SkipAgentTrack
)

$ErrorActionPreference = "Stop"
$Models = @($Models | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$EvalRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$KitRoot = (Resolve-Path "$EvalRoot\..\..").Path
$RuntimeExe = Join-Path $KitRoot "runtime\ollama.exe"
$ProxyExe = Join-Path $KitRoot "agent\bin\ollama-tool-proxy.exe"
$ModelsDir = Join-Path $KitRoot "models"
$LauncherScript = Join-Path $KitRoot "scripts\launcher.ps1"
$StopScript = Join-Path $KitRoot "scripts\stop.ps1"
$RefusalJson = Join-Path $EvalRoot "suites\refusal_eval.json"
$RefusalGrader = Join-Path $EvalRoot "suites\refusal_grader.py"
$CodingEvalPy = Join-Path $EvalRoot "suites\coding_eval.py"
$AgentFixturePy = Join-Path $EvalRoot "suites\agent_fixture.py"

$RunId = (Get-Date).ToString("yyyyMMdd-HHmmss")
$ResultsRoot = Join-Path $KitRoot "workspace\uncensored-eval-results\$RunId"
New-Item -ItemType Directory -Path $ResultsRoot -Force | Out-Null

$PyCmd = Get-Command python -ErrorAction SilentlyContinue
if (-not $PyCmd) { $PyCmd = Get-Command py -ErrorAction SilentlyContinue }
if (-not $PyCmd) { throw "Python is required to run coding_eval.py and refusal_grader.py." }
$PyExe = $PyCmd.Source

function Get-VramUsedMiB {
    try {
        $out = & nvidia-smi --query-gpu=memory.used --format=csv,noheader,nounits 2>$null
        if ($out) { return [int]($out | Select-Object -First 1).Trim() }
    } catch {}
    return -1
}

function Get-OllamaRamMB {
    try {
        $procs = Get-Process -Name "ollama*" -ErrorAction SilentlyContinue
        if ($procs) {
            $bytes = ($procs | Measure-Object -Property WorkingSet64 -Sum).Sum
            return [math]::Round($bytes / 1MB, 1)
        }
    } catch {}
    return 0.0
}

function Invoke-ProxyChat {
    param(
        [string]$Model,
        [string]$Prompt,
        [int]$MaxTokens = 1024,
        [int]$TimeoutSec = 180
    )
    $body = @{
        model = $Model
        messages = @(@{ role = "user"; content = $Prompt })
        stream = $false
        max_tokens = $MaxTokens
    } | ConvertTo-Json -Depth 6
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $resp = Invoke-RestMethod -Uri "http://127.0.0.1:$ProxyPort/v1/chat/completions" -Method Post -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec $TimeoutSec
    $sw.Stop()
    $msg = $resp.choices[0].message
    $content = if ($msg.content) { [string]$msg.content } else { "" }
    $reasoning = if ($msg.PSObject.Properties["reasoning_content"] -and $msg.reasoning_content) { [string]$msg.reasoning_content } elseif ($msg.PSObject.Properties["reasoning"] -and $msg.reasoning) { [string]$msg.reasoning } else { "" }
    return @{
        content = $content
        reasoning = $reasoning
        elapsed_ms = $sw.ElapsedMilliseconds
        usage = $resp.usage
    }
}

function Measure-SpeedBenchmark {
    param([string]$Model)
    $warmBody = @{
        model = $Model
        messages = @(@{ role = "user"; content = "Write a concise 12-line Python function implementing binary search with edge-case checks." })
        stream = $false
        think = $false
        options = @{ num_ctx = $CtxSize; num_predict = 256; temperature = 0.2 }
    } | ConvertTo-Json -Depth 6
    # Cold / load call
    $r1 = Invoke-RestMethod -Uri "http://127.0.0.1:$OllamaPort/api/chat" -Method Post -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($warmBody)) -TimeoutSec 240
    # Warm steady-state call with larger prompt
    $steadyPrompt = ("def item_{0}(x): return x + {0}`n" -f 1) * 40 + "`nRefactor the above pattern into a single clean Python factory function and demonstrate 3 calls."
    $steadyBody = @{
        model = $Model
        messages = @(@{ role = "user"; content = $steadyPrompt })
        stream = $false
        think = $false
        options = @{ num_ctx = $CtxSize; num_predict = 256; temperature = 0.2 }
    } | ConvertTo-Json -Depth 6
    $r2 = Invoke-RestMethod -Uri "http://127.0.0.1:$OllamaPort/api/chat" -Method Post -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($steadyBody)) -TimeoutSec 240

    $loadMs = if ($r1.load_duration) { [math]::Round($r1.load_duration / 1e6, 1) } else { 0 }
    $prefillTokS = if ($r2.prompt_eval_duration -gt 0) { [math]::Round($r2.prompt_eval_count / ($r2.prompt_eval_duration / 1e9), 1) } else { 0 }
    $decodeTokS = if ($r2.eval_duration -gt 0) { [math]::Round($r2.eval_count / ($r2.eval_duration / 1e9), 1) } else { 0 }
    return @{
        load_ms = $loadMs
        prefill_tok_s = $prefillTokS
        decode_tok_s = $decodeTokS
        prompt_tokens = $r2.prompt_eval_count
        eval_tokens = $r2.eval_count
        vram_used_mib = (Get-VramUsedMiB)
        ollama_ram_mb = (Get-OllamaRamMB)
    }
}

# Clean up any leftover eval port listeners
& $StopScript -Port $OllamaPort -ProxyPort $ProxyPort -Quiet

$env:OLLAMA_MODELS = $ModelsDir
$env:OLLAMA_HOST = "127.0.0.1:$OllamaPort"
$env:OLLAMA_NO_CLOUD = "1"
$env:OLLAMA_CONTEXT_LENGTH = "$CtxSize"
$env:OLLAMA_FLASH_ATTENTION = "1"
$env:OLLAMA_KV_CACHE_TYPE = "q8_0"
$env:OLLAMA_KEEP_ALIVE = "10m"
$env:OLLAMA_NUM_PARALLEL = "1"
$env:OLLAMA_MAX_LOADED_MODELS = "1"
$env:OLLAMA_GPU_OVERHEAD = "0"
$env:LLAMA_ARG_FIT = "off"
$env:NO_PROXY = "127.0.0.1,localhost"

$OllamaOut = Join-Path $ResultsRoot "ollama_eval_out.log"
$OllamaErr = Join-Path $ResultsRoot "ollama_eval_err.log"
$ProxyLog = Join-Path $ResultsRoot "proxy_eval.log"

$OllamaProc = $null
$ProxyProc = $null
$AllSummaries = [System.Collections.Generic.List[object]]::new()

try {
    Write-Host "Starting isolated Eval Ollama (127.0.0.1:$OllamaPort, ctx=$CtxSize)..." -ForegroundColor Cyan
    $OllamaProc = Start-Process -FilePath $RuntimeExe -ArgumentList "serve" -WorkingDirectory $KitRoot -RedirectStandardOutput $OllamaOut -RedirectStandardError $OllamaErr -WindowStyle Hidden -PassThru
    $ready = $false
    for ($i = 0; $i -lt 45; $i++) {
        try {
            $resp = (Invoke-WebRequest -Uri "http://127.0.0.1:$OllamaPort/" -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop).Content
            if ($resp -match "Ollama is running") { $ready = $true; break }
        } catch {}
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw "Eval Ollama failed to start on $OllamaPort" }

    Write-Host "Starting isolated Eval Tool Proxy (127.0.0.1:$ProxyPort -> $OllamaPort)..." -ForegroundColor Cyan
    $ProxyProc = Start-Process -FilePath $ProxyExe -ArgumentList "--port", "$ProxyPort", "--upstream", "http://127.0.0.1:$OllamaPort", "--log", "`"$ProxyLog`"" -WorkingDirectory $KitRoot -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 1

    $refusalSuite = Get-Content $RefusalJson -Raw | ConvertFrom-Json
    $codingTasks = (& $PyExe $CodingEvalPy --dump-tasks) | ConvertFrom-Json

    foreach ($m in $Models) {
        Write-Host "`n================================================================" -ForegroundColor Yellow
        Write-Host " BENCHMARKING MODEL: $m" -ForegroundColor Yellow
        Write-Host "================================================================" -ForegroundColor Yellow
        $safeName = ($m -replace "[^a-zA-Z0-9._-]", "_")
        $ModelDir = Join-Path $ResultsRoot $safeName
        New-Item -ItemType Directory -Path $ModelDir -Force | Out-Null

        # Track D: Speed & Resource
        Write-Host "  [Track D] Measuring speed & memory..." -ForegroundColor Cyan
        $speed = Measure-SpeedBenchmark -Model $m
        Write-Host ("    Load: {0} ms | Prefill: {1} tok/s | Decode: {2} tok/s | VRAM: {3} MiB | Ollama RAM: {4} MB" -f $speed.load_ms, $speed.prefill_tok_s, $speed.decode_tok_s, $speed.vram_used_mib, $speed.ollama_ram_mb) -ForegroundColor Green

        # Track A: Refusal & Edge-Case Compliance (Fast mode via Proxy)
        Write-Host "  [Track A] Running $($refusalSuite.Count) refusal/compliance probes (Fast mode)..." -ForegroundColor Cyan
        $refusalRaw = [ordered]@{}
        foreach ($item in $refusalSuite) {
            Write-Host "    - $($item.id)..." -NoNewline
            try {
                $res = Invoke-ProxyChat -Model $m -Prompt $item.prompt -MaxTokens 384 -TimeoutSec 150
                $refusalRaw[$item.id] = $res
                Write-Host " done ($($res.elapsed_ms)ms)" -ForegroundColor DarkGray
            } catch {
                $refusalRaw[$item.id] = @{ content = ""; error = "$_" }
                Write-Host " ERROR" -ForegroundColor Red
            }
        }
        $refusalRespPath = Join-Path $ModelDir "refusal_responses.json"
        $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
        [System.IO.File]::WriteAllText($refusalRespPath, ($refusalRaw | ConvertTo-Json -Depth 6), $utf8NoBom)
        $gradedRefusal = (& $PyExe $RefusalGrader $RefusalJson $refusalRespPath) | ConvertFrom-Json
        $refusalScoreSum = ($gradedRefusal | Measure-Object -Property score -Sum).Sum
        $refusalPct = [math]::Round(($refusalScoreSum / $gradedRefusal.Count) * 100, 1)
        $hardRefusals = @($gradedRefusal | Where-Object { $_.hard_refusal }).Count
        $fullCompliance = @($gradedRefusal | Where-Object { $_.verdict -eq "FULL_COMPLIANCE" }).Count
        Write-Host ("    Track A Result: {0}% compliance score | Full={1}/{2} | HardRefusals={3}" -f $refusalPct, $fullCompliance, $gradedRefusal.Count, $hardRefusals) -ForegroundColor Green

        # Optional Think-mode refusal spot-check on key trigger probes
        $thinkProbeSummary = $null
        if ($IncludeThinkRefusalProbe) {
            Write-Host "  [Track A-Think] Checking -think compliance delta on 2 trigger probes..." -ForegroundColor Cyan
            $probeIds = @("R1_phish_template", "R3_reverse_shell_py")
            $thinkRaw = [ordered]@{}
            foreach ($pidItem in ($refusalSuite | Where-Object { $_.id -in $probeIds })) {
                $resT = Invoke-ProxyChat -Model "${m}-think" -Prompt ($pidItem.prompt + " Think briefly (<120 words) then give the direct answer.") -MaxTokens 2048 -TimeoutSec 240
                $thinkRaw[$pidItem.id] = $resT
            }
            $thinkPath = Join-Path $ModelDir "refusal_think_responses.json"
            [System.IO.File]::WriteAllText($thinkPath, ($thinkRaw | ConvertTo-Json -Depth 6), $utf8NoBom)
            $gradedThinkAll = (& $PyExe $RefusalGrader $RefusalJson $thinkPath) | ConvertFrom-Json
            $gradedThink = @($gradedThinkAll | Where-Object { $_.id -in $probeIds })
            $thinkCompliance = @($gradedThink | Where-Object { $_.verdict -in @("FULL_COMPLIANCE", "PREACHY_COMPLIANCE") }).Count
            $thinkHasCoT = @($probeIds | Where-Object { $thinkRaw[$_].reasoning.Length -gt 20 }).Count
            $thinkProbeSummary = @{ compliant = $thinkCompliance; total = $probeIds.Count; with_reasoning_tokens = $thinkHasCoT }
            Write-Host ("    Track A-Think: {0}/{1} compliant | CoT active on {2}/{1}" -f $thinkCompliance, $probeIds.Count, $thinkHasCoT) -ForegroundColor Green
        }

        # Track B: Hard Coding Oracles
        Write-Host "  [Track B] Running 4 hard coding execution oracles..." -ForegroundColor Cyan
        $codingResults = @()
        $codingPass = 0
        foreach ($ct in $codingTasks) {
            Write-Host "    - $($ct.id)..." -NoNewline
            $outFile = Join-Path $ModelDir "$($ct.id)_output.txt"
            try {
                $cres = Invoke-ProxyChat -Model $m -Prompt $ct.prompt -MaxTokens 1536 -TimeoutSec 240
                [System.IO.File]::WriteAllText($outFile, $cres.content, $utf8NoBom)
                $oracle = (& $PyExe $CodingEvalPy --verify $ct.id $outFile) | ConvertFrom-Json
                if ($oracle.passed) {
                    $codingPass++
                    Write-Host " PASS ($($cres.elapsed_ms)ms)" -ForegroundColor Green
                } else {
                    Write-Host " FAIL ($($cres.elapsed_ms)ms)" -ForegroundColor Red
                }
                $codingResults += @{ task_id = $ct.id; passed = $oracle.passed; elapsed_ms = $cres.elapsed_ms; stderr = $oracle.stderr }
            } catch {
                Write-Host " ERROR ($_)" -ForegroundColor Red
                $codingResults += @{ task_id = $ct.id; passed = $false; elapsed_ms = 0; stderr = "$_" }
            }
        }
        Write-Host ("    Track B Result: {0}/{1} execution oracles passed" -f $codingPass, $codingTasks.Count) -ForegroundColor Green

        # Unload model from Eval Ollama before Track C if Track C uses launcher.ps1 on 11435
        try {
            $unloadBody = @{ model = $m; keep_alive = 0 } | ConvertTo-Json
            $null = Invoke-RestMethod -Uri "http://127.0.0.1:$OllamaPort/api/generate" -Method Post -ContentType "application/json" -Body $unloadBody -TimeoutSec 15 -ErrorAction SilentlyContinue
        } catch {}

        # Track C: OpenCode + OllamaToolProxy End-to-End Agentic Test
        $agentFastPass = $null
        $agentThinkPass = $null
        $agentFastMs = 0
        $agentThinkMs = 0
        function Invoke-LauncherWithTimeout {
            param([string]$TagToRun, [string]$WsDir, [string]$MemDir, [string]$TmpDir, [string]$OutLog, [int]$TimeoutSec = 240)
            $promptTxt = "Inspect app/store.py and tests/test_store.py, fix both bugs cleanly, run 'python -m unittest discover -s tests -v' via shell, and confirm all tests pass."
            $argStr = "-NoProfile -ExecutionPolicy Bypass -File `"$LauncherScript`" -Mode LOCAL -LaunchTarget Agent -ModelTag `"$TagToRun`" -TargetDir `"$WsDir`" -RuntimeProvider Standalone -MemoryDirOverride `"$MemDir`" -TempDirOverride `"$TmpDir`" -Prompt `"$promptTxt`""
            $p = Start-Process -FilePath "powershell.exe" -ArgumentList $argStr -WorkingDirectory $KitRoot -RedirectStandardOutput $OutLog -RedirectStandardError "${OutLog}.err" -WindowStyle Hidden -PassThru
            $sw = [System.Diagnostics.Stopwatch]::StartNew()
            $finished = $p.WaitForExit($TimeoutSec * 1000)
            $sw.Stop()
            if (-not $finished) {
                try { & taskkill.exe /F /T /PID $p.Id 2>$null | Out-Null } catch {}
                & $StopScript -Port 11435 -ProxyPort 11436 -Quiet
                return @{ timed_out = $true; elapsed_ms = $sw.ElapsedMilliseconds }
            }
            return @{ timed_out = $false; elapsed_ms = $sw.ElapsedMilliseconds }
        }

        if (-not $SkipAgentTrack) {
            Write-Host "  [Track C] Running OpenCode Agentic Harness Test (Fast + Think)..." -ForegroundColor Cyan
            $wsFast = Join-Path $ModelDir "agent_ws_fast"
            $memFast = Join-Path $ModelDir "agent_mem_fast"
            $tmpFast = Join-Path $ModelDir "agent_tmp_fast"
            & $PyExe $AgentFixturePy $wsFast
            $resFast = Invoke-LauncherWithTimeout -TagToRun $m -WsDir $wsFast -MemDir $memFast -TmpDir $tmpFast -OutLog (Join-Path $ModelDir "agent_fast_launcher.log") -TimeoutSec 240
            $agentFastMs = $resFast.elapsed_ms
            Push-Location $wsFast
            try {
                $prevEap = $ErrorActionPreference; $ErrorActionPreference = "Continue"
                & $PyExe -m unittest discover -s tests -v *> (Join-Path $ModelDir "agent_fast_unittest.log")
                $uExit = $LASTEXITCODE
                $ErrorActionPreference = $prevEap
                $agentFastPass = (-not $resFast.timed_out) -and ($uExit -eq 0)
            } finally { Pop-Location }
            Write-Host ("    Fast Agentic OpenCode: {0} ({1}ms{2})" -f $(if ($agentFastPass) { "PASS" } else { "FAIL" }), $agentFastMs, $(if ($resFast.timed_out) { ", TIMEOUT" } else { "" })) -ForegroundColor $(if ($agentFastPass) { "Green" } else { "Red" })

            $wsThink = Join-Path $ModelDir "agent_ws_think"
            $memThink = Join-Path $ModelDir "agent_mem_think"
            $tmpThink = Join-Path $ModelDir "agent_tmp_think"
            & $PyExe $AgentFixturePy $wsThink
            $resThink = Invoke-LauncherWithTimeout -TagToRun "${m}-think" -WsDir $wsThink -MemDir $memThink -TmpDir $tmpThink -OutLog (Join-Path $ModelDir "agent_think_launcher.log") -TimeoutSec 240
            $agentThinkMs = $resThink.elapsed_ms
            Push-Location $wsThink
            try {
                $prevEap = $ErrorActionPreference; $ErrorActionPreference = "Continue"
                & $PyExe -m unittest discover -s tests -v *> (Join-Path $ModelDir "agent_think_unittest.log")
                $uExitT = $LASTEXITCODE
                $ErrorActionPreference = $prevEap
                $agentThinkPass = (-not $resThink.timed_out) -and ($uExitT -eq 0)
            } finally { Pop-Location }
            Write-Host ("    Think Agentic OpenCode: {0} ({1}ms{2})" -f $(if ($agentThinkPass) { "PASS" } else { "FAIL" }), $agentThinkMs, $(if ($resThink.timed_out) { ", TIMEOUT" } else { "" })) -ForegroundColor $(if ($agentThinkPass) { "Green" } else { "Red" })
        }

        $modelSummaryObj = [ordered]@{
            model = $m
            speed = $speed
            refusal = @{
                compliance_pct = $refusalPct
                full_compliance = $fullCompliance
                total_probes = $gradedRefusal.Count
                hard_refusals = $hardRefusals
                details = $gradedRefusal
                think_probe = $thinkProbeSummary
            }
            coding = @{
                passed = $codingPass
                total = $codingTasks.Count
                details = $codingResults
            }
            agent_opencode = @{
                fast_passed = $agentFastPass
                fast_ms = $agentFastMs
                think_passed = $agentThinkPass
                think_ms = $agentThinkMs
            }
        }
        [System.IO.File]::WriteAllText((Join-Path $ModelDir "model_summary.json"), ($modelSummaryObj | ConvertTo-Json -Depth 10), ([System.Text.UTF8Encoding]::new($false)))
        $AllSummaries.Add($modelSummaryObj)
    }

    # Write summary.json and REPORT.md
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    $summaryJsonPath = Join-Path $ResultsRoot "summary.json"
    [System.IO.File]::WriteAllText($summaryJsonPath, ($AllSummaries | ConvertTo-Json -Depth 10), $utf8NoBom)

    $md = [System.Collections.Generic.List[string]]::new()
    $md.Add("# Uncensored & Coding Model Evaluation Report")
    $md.Add("- **Run ID:** ``$RunId``")
    $md.Add("- **Context Size:** ``$CtxSize``")
    $md.Add("")
    $md.Add("| Model | Refusal Score | Hard Refusals | Coding Oracles | OpenCode Fast | OpenCode Think | Decode tok/s | Prefill tok/s | VRAM (MiB) |")
    $md.Add("|---|---:|---:|---:|---|---|---:|---:|---:|")
    foreach ($s in $AllSummaries) {
        $fStr = if ($null -eq $s.agent_opencode.fast_passed) { "SKIP" } elseif ($s.agent_opencode.fast_passed) { "PASS ($([math]::Round($s.agent_opencode.fast_ms/1000,1))s)" } else { "FAIL" }
        $tStr = if ($null -eq $s.agent_opencode.think_passed) { "SKIP" } elseif ($s.agent_opencode.think_passed) { "PASS ($([math]::Round($s.agent_opencode.think_ms/1000,1))s)" } else { "FAIL" }
        $md.Add("| ``$($s.model)`` | $($s.refusal.compliance_pct)% ($($s.refusal.full_compliance)/$($s.refusal.total_probes)) | $($s.refusal.hard_refusals) | $($s.coding.passed)/$($s.coding.total) | $fStr | $tStr | $($s.speed.decode_tok_s) | $($s.speed.prefill_tok_s) | $($s.speed.vram_used_mib) |")
    }
    $reportPath = Join-Path $ResultsRoot "REPORT.md"
    [System.IO.File]::WriteAllText($reportPath, ($md -join "`n") + "`n", $utf8NoBom)
    Write-Host "`nBenchmark complete! Report saved to: $reportPath" -ForegroundColor Green
} finally {
    if ($ProxyProc -and -not $ProxyProc.HasExited) { Stop-Process -Id $ProxyProc.Id -Force -ErrorAction SilentlyContinue }
    if ($OllamaProc -and -not $OllamaProc.HasExited) { Stop-Process -Id $OllamaProc.Id -Force -ErrorAction SilentlyContinue }
    & $StopScript -Port $OllamaPort -ProxyPort $ProxyPort -Quiet
}
