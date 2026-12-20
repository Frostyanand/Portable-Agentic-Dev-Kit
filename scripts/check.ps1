<#
.SYNOPSIS
    Runs a diagnostic check on the portable Ollama package.
.DESCRIPTION
    Verifies runtime integrity, model manifest, all blob references, port availability,
    directory writability, and audits host hardware capabilities. Produces a timestamped
    diagnostic log in the logs directory.
#>
[CmdletBinding()]
param (
    [string]$ModelTag = "qwen2.5-coder:14b",
    [int]$Port = 11435,
    [switch]$NoLogFile,
    [switch]$AllowNoModels
)

$ErrorActionPreference = "SilentlyContinue"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$LogsDir = Join-Path $ProjectRoot "logs"
$Timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$LogFile = Join-Path $LogsDir "diagnostic_$Timestamp.log"

if (-not (Test-Path $LogsDir)) {
    New-Item -ItemType Directory -Path $LogsDir -Force | Out-Null
}

$LogEntries = [System.Collections.Generic.List[string]]::new()

function LogMsg {
    param([string]$Text, [string]$Color = "White")
    Write-Host $Text -ForegroundColor $Color
    $script:LogEntries.Add($Text)
}

LogMsg "============================================================" "Cyan"
LogMsg "       PORTABLE OLLAMA AI KIT - DIAGNOSTIC CHECK            " "Cyan"
LogMsg "============================================================" "Cyan"
LogMsg "Timestamp:    $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" "White"
LogMsg "Project Root: $ProjectRoot" "White"
LogMsg "Target Model: $ModelTag" "White"
LogMsg "Target Port:  $Port" "White"
LogMsg "------------------------------------------------------------" "DarkGray"

$AllChecksPassed = $true

# 1. Project Directory Writability Test
LogMsg "`n[1/7] Checking Directory Writability..." "Yellow"
$WriteTestFile = Join-Path $LogsDir ".write_test_$Timestamp.tmp"
try {
    "test" | Set-Content -Path $WriteTestFile -ErrorAction Stop
    Remove-Item -Path $WriteTestFile -Force -ErrorAction Stop
    LogMsg "  [PASS] Logs and project directory are writable." "Green"
} catch {
    LogMsg "  [FAIL] Directory writability check failed: $_" "Red"
    $AllChecksPassed = $false
}

# 2. Runtime Executable & Dependencies Check
LogMsg "`n[2/7] Checking Portable Ollama Runtime..." "Yellow"
$RuntimeExe = Join-Path $ProjectRoot "runtime\ollama.exe"
if (Test-Path $RuntimeExe) {
    LogMsg "  [PASS] ollama.exe located at: runtime\ollama.exe" "Green"
    try {
        $OrigHost = $env:OLLAMA_HOST
        $env:OLLAMA_HOST = "127.0.0.1:$Port"
        $VersionOutput = (& $RuntimeExe --version 2>&1) -join " "
        $env:OLLAMA_HOST = $OrigHost
        LogMsg "  [PASS] Runtime version info: $VersionOutput" "Green"
    } catch {
        LogMsg "  [FAIL] Failed to execute ollama.exe: $_" "Red"
        $AllChecksPassed = $false
    }

    # Check for runtime libraries
    $RuntimeDir = Join-Path $ProjectRoot "runtime"
    $Dlls = Get-ChildItem -Path $RuntimeDir -Filter "*.dll" -Recurse
    LogMsg "  [INFO] Bundled DLLs found: $($Dlls.Count)" "Gray"
    $CudaDlls = $Dlls | Where-Object { $_.Name -like "*cuda*" -or $_.Name -like "*cublas*" }
    if ($CudaDlls) {
        LogMsg "  [PASS] GPU runtime libraries present ($($CudaDlls.Count) CUDA/CUBLAS libraries)." "Green"
    } else {
        LogMsg "  [NOTE] No CUDA libraries bundled; runtime will run CPU-only or use system drivers." "DarkYellow"
    }
} else {
    LogMsg "  [FAIL] ollama.exe NOT found at: $RuntimeExe" "Red"
    $AllChecksPassed = $false
}

# 3. Model Manifests & Blobs Verification
LogMsg "`n[3/7] Checking Model Integrity across all installed models..." "Yellow"
$BlobsDir = Join-Path $ProjectRoot "models\blobs"
$ManifestRoots = @(
    (Join-Path $ProjectRoot "models\manifests-v2"),
    (Join-Path $ProjectRoot "models\manifests")
)
$ManifestFiles = @()
$SeenTags = [System.Collections.Generic.HashSet[string]]::new()

foreach ($ManifestsRoot in $ManifestRoots) {
    if (Test-Path $ManifestsRoot) {
        $Found = Get-ChildItem -Path $ManifestsRoot -Recurse -File -ErrorAction SilentlyContinue | Where-Object {
            $_.FullName -notmatch "schema\.json"
        }
        foreach ($mf in $Found) {
            $rel = $mf.FullName.Substring($ManifestsRoot.Length).TrimStart("\/")
            $parts = $rel -split "[\\/]"
            $tagFull = if ($parts.Count -ge 4) { "$($parts[2]):$($parts[3])" } else { $mf.Name }
            if (-not $SeenTags.Contains($tagFull)) {
                [void]$SeenTags.Add($tagFull)
                $ManifestFiles += [PSCustomObject]@{ File = $mf; Rel = $rel; Tag = $tagFull }
            }
        }
    }
}

if ($ManifestFiles.Count -eq 0) {
    $PendingGgufs = @(Get-ChildItem -Path (Join-Path $ProjectRoot "models\imports") -Filter "*.gguf" -File -ErrorAction SilentlyContinue)
    if ($PendingGgufs.Count -gt 0) {
        LogMsg "  [INFO] No library manifests yet, but $($PendingGgufs.Count) drop-in GGUF(s) ready in models\imports\ (will auto-import at launch)." "Cyan"
    } elseif ($AllowNoModels) {
        LogMsg "  [INFO] No models installed yet (deferred during setup). Run RUN_AGENT_LOCAL.bat -> [A] or drop .gguf into models\imports\." "Cyan"
    } else {
        LogMsg "  [FAIL] No model manifests found in models\manifests or models\manifests-v2" "Red"
        $AllChecksPassed = $false
    }
} else {
    LogMsg "  [INFO] Found $($ManifestFiles.Count) installed model manifest(s)." "Cyan"
    
    foreach ($entry in $ManifestFiles) {
        $mf = $entry.File
        $rel = $entry.Rel
        $tagFull = $entry.Tag
        
        LogMsg "  Checking model: $tagFull ($rel)..." "White"
        try {
            $ManifestJson = Get-Content -Path $mf.FullName -Raw | ConvertFrom-Json
            $ExpectedBlobs = @()
            if ($ManifestJson.config -and $ManifestJson.config.digest) {
                $ExpectedBlobs += [PSCustomObject]@{
                    Role = "config"
                    Digest = $ManifestJson.config.digest
                    Filename = ($ManifestJson.config.digest -replace ":", "-")
                    ExpectedSize = $ManifestJson.config.size
                }
            }
            if ($ManifestJson.layers) {
                foreach ($layer in $ManifestJson.layers) {
                    $ExpectedBlobs += [PSCustomObject]@{
                        Role = ($layer.mediaType -replace "application/vnd.ollama.image.", "")
                        Digest = $layer.digest
                        Filename = ($layer.digest -replace ":", "-")
                        ExpectedSize = $layer.size
                    }
                }
            }

            $ModelBlobsOk = $true
            $ModelBytes = 0

            foreach ($b in $ExpectedBlobs) {
                $BlobPath = Join-Path $BlobsDir $b.Filename
                if (-not (Test-Path $BlobPath)) {
                    LogMsg "    [FAIL] Missing blob: $($b.Filename) ($($b.Role))" "Red"
                    $ModelBlobsOk = $false
                } else {
                    $ActualSize = (Get-Item $BlobPath).Length
                    $ModelBytes += $ActualSize
                    if ($b.ExpectedSize -gt 0 -and $ActualSize -ne $b.ExpectedSize) {
                        LogMsg "    [FAIL] Blob size mismatch: $($b.Filename) (Expected $($b.ExpectedSize), got $ActualSize)" "Red"
                        $ModelBlobsOk = $false
                    }
                }
            }

            if ($ModelBlobsOk) {
                $TotalGB = [math]::Round($ModelBytes / 1GB, 2)
                LogMsg "    [PASS] All $($ExpectedBlobs.Count) blobs verified intact ($TotalGB GB)." "Green"
            } else {
                $AllChecksPassed = $false
            }
        } catch {
            LogMsg "    [FAIL] Failed parsing manifest $($rel): $_" "Red"
            $AllChecksPassed = $false
        }
    }
}

# Check imports folder
$ImportsDir = Join-Path $ProjectRoot "models\imports"
if (Test-Path $ImportsDir) {
    $Ggufs = Get-ChildItem -Path $ImportsDir -Filter "*.gguf" -File -ErrorAction SilentlyContinue
    if ($Ggufs.Count -gt 0) {
        LogMsg "  [INFO] Drop-in GGUF models available in models\imports: $($Ggufs.Count) file(s)" "Cyan"
        foreach ($g in $Ggufs) {
            LogMsg "    - $($g.Name) ($([math]::Round($g.Length/1GB, 1)) GB)" "Gray"
        }
    } else {
        LogMsg "  [INFO] Drop-in folder ready: models\imports\ (no external .gguf files currently dropped in)" "DarkGray"
    }
}

# 4. Port Availability Check
LogMsg "`n[4/7] Checking Port Availability (Ports $Port, 11436, 11437)..." "Yellow"
foreach ($pCheck in @($Port, 11436, 11437)) {
    $PortConns = Get-NetTCPConnection -LocalPort $pCheck -State Listen -ErrorAction SilentlyContinue
    if ($PortConns) {
        $OccupyingPid = $PortConns[0].OwningProcess
        $ProcName = (Get-Process -Id $OccupyingPid -ErrorAction SilentlyContinue).ProcessName
        LogMsg "  [WARN] Port $pCheck is currently in use by '$ProcName' (PID: $OccupyingPid). STOP.bat can terminate it." "DarkYellow"
    } else {
        LogMsg "  [PASS] Port $pCheck is free and available." "Green"
    }
}

# 5. Local Isolation Verification
LogMsg "`n[5/7] Verifying Isolation from Default Port 11434..." "Yellow"
$DefaultPortConns = Get-NetTCPConnection -LocalPort 11434 -State Listen -ErrorAction SilentlyContinue
if ($DefaultPortConns) {
    LogMsg "  [INFO] Host system has a service on port 11434 (default Ollama). Portable kit will strictly use port $Port." "Cyan"
} else {
    LogMsg "  [INFO] Default Ollama port 11434 is inactive. No port conflict exists." "Gray"
}

# 6. Agentic Coding Harness Verification
LogMsg "`n[6/7] Checking Offline OpenCode Agentic Harness..." "Yellow"
$OpenCodeExe = Join-Path $ProjectRoot "agent\bin\opencode.exe"
$ProxyExe = Join-Path $ProjectRoot "agent\bin\ollama-tool-proxy.exe"
$AgentBrowserExe = Join-Path $ProjectRoot "agent\bin\agent-browser.exe"
$AgentsMd = Join-Path $ProjectRoot "agent\config\opencode\AGENTS.md"
$CmdDir = Join-Path $ProjectRoot "agent\config\opencode\commands"
$PtyCache = Join-Path $ProjectRoot "agent\cache\opencode\bin\opencode-pty"
$RgCache = Join-Path $ProjectRoot "agent\cache\opencode\bin\rg.exe"

if (Test-Path $OpenCodeExe) {
    $ocVer = (& $OpenCodeExe --version 2>&1) -join " "
    LogMsg "  [PASS] OpenCode CLI binary ready ($ocVer)" "Green"
} else {
    LogMsg "  [FAIL] Missing agent\bin\opencode.exe" "Red"
    $AllChecksPassed = $false
}

$ClaudeLocalExe = Join-Path $ProjectRoot "agent\claude_code\node_modules\@anthropic-ai\claude-code\bin\claude.exe"
$ClaudeLocalJs = Join-Path $ProjectRoot "agent\claude_code\node_modules\@anthropic-ai\claude-code\cli.js"
$ClaudeSys = Get-Command claude -ErrorAction SilentlyContinue
if (Test-Path $ClaudeLocalExe) {
    $ccVer = (& $ClaudeLocalExe --version 2>&1) -join " "
    LogMsg "  [PASS] Isolated Claude Code harness ready ($ccVer inside agent\claude_code\)" "Green"
} elseif (Test-Path $ClaudeLocalJs) {
    LogMsg "  [PASS] Isolated Claude Code harness ready (agent\claude_code\)" "Green"
} elseif ($ClaudeSys -or (Test-Path (Join-Path $env:USERPROFILE ".local\bin\claude.exe"))) {
    LogMsg "  [PASS] Claude Code harness detected on system (runs isolated under agent\config\claude_cloud)" "Green"
} else {
    LogMsg "  [WARN] Optional Claude Code cloud harness not installed (re-run SETUP.bat with npm if desired)." "DarkYellow"
}

if (Test-Path $ProxyExe) {
    LogMsg "  [PASS] Offline Tool-Call Proxy ready (agent\bin\ollama-tool-proxy.exe)" "Green"
} else {
    LogMsg "  [FAIL] Missing agent\bin\ollama-tool-proxy.exe" "Red"
    $AllChecksPassed = $false
}

if (Test-Path $AgentBrowserExe) {
    $abVer = (& $AgentBrowserExe --version 2>&1) -join " "
    LogMsg "  [PASS] Fast Browser Agent ready ($abVer)" "Green"
} else {
    LogMsg "  [WARN] Optional browser binary missing (agent\bin\agent-browser.exe). Re-run SETUP.bat to fetch." "DarkYellow"
}

$SqliteExe = Join-Path $ProjectRoot "agent\bin\sqlite3.exe"
$QaEnvExe = Join-Path $ProjectRoot "agent\bin\qa-env.exe"
$McpExe = Join-Path $ProjectRoot "agent\bin\portable-mcp.exe"
if ((Test-Path $SqliteExe) -and (Test-Path $QaEnvExe) -and (Test-Path $McpExe)) {
    $sqVer = (& $SqliteExe --version 2>&1) -join " "
    LogMsg "  [PASS] QA + MCP Runtime ready (safe-shell, qa-env, qa-api, qa-db, portable-mcp + SQLite $sqVer)" "Green"
} else {
    LogMsg "  [WARN] QA/MCP binaries missing (sqlite3.exe / qa-env.exe / portable-mcp.exe). Run SETUP.bat to build." "DarkYellow"
}

$ApiCfgFile = Join-Path $ProjectRoot "agent\config\api_config.json"
if (Test-Path $ApiCfgFile) {
    try {
        $ac = Get-Content $ApiCfgFile -Raw | ConvertFrom-Json
        LogMsg "  [PASS] Portable API Config: mode=$($ac.mode)" "Green"
    } catch {
        LogMsg "  [WARN] Portable API Config unreadable ($ApiCfgFile)" "DarkYellow"
    }
} else {
    LogMsg "  [INFO] Portable API Config not yet initialized (run RUN_AGENT_CLOUD.bat or RUN_AGENT_LOCAL.bat to set up)." "Gray"
}

if (Test-Path $AgentsMd) {
    $cmdCount = if (Test-Path $CmdDir) { (Get-ChildItem -Path $CmdDir -Filter "*.md" -File).Count } else { 0 }
    LogMsg "  [PASS] AGENTS.md & $cmdCount custom workflow command(s) ready." "Green"
} else {
    LogMsg "  [FAIL] Missing agent\config\opencode\AGENTS.md" "Red"
    $AllChecksPassed = $false
}

if ((Test-Path $PtyCache) -and (Test-Path $RgCache)) {
    LogMsg "  [PASS] Offline PTY & ripgrep (rg.exe) helpers cached inside agent\cache\opencode\bin\" "Green"
} elseif (Test-Path $RgCache) {
    LogMsg "  [PASS] Offline ripgrep (rg.exe) cached (opencode-pty auto-extracts from opencode.exe on first shell run)." "Green"
} else {
    LogMsg "  [WARN] rg.exe missing in agent\cache\opencode\bin\; run SETUP.bat or offline grep may fail." "DarkYellow"
}

# 7. Hardware Environment Audit
LogMsg "`n[7/7] Auditing Target System Hardware..." "Yellow"
$HwScript = Join-Path $ScriptDir "hardware-check.ps1"
if (Test-Path $HwScript) {
    $HwInfo = & $HwScript -Json | ConvertFrom-Json
    LogMsg "  OS:           $($HwInfo.OSName) ($($HwInfo.OSVersion))" "Gray"
    LogMsg "  CPU:          $($HwInfo.CPU) ($($HwInfo.CPUCores) Cores)" "Gray"
    LogMsg "  System RAM:   $($HwInfo.TotalRamGB) GB total ($($HwInfo.FreeRamGB) GB free)" "Gray"
    LogMsg "  GPU:          $($HwInfo.NvidiaGpuName)" "Gray"
    if ($HwInfo.NvidiaGpuFound) {
        LogMsg "  VRAM:         $($HwInfo.NvidiaVramGB) GB" "Gray"
        LogMsg "  Acceleration: $($HwInfo.GpuAccelerationStatus)" "Green"
    } else {
        LogMsg "  Acceleration: CPU execution only" "DarkYellow"
    }

    if ($HwInfo.MemoryWarning) {
        LogMsg "  [WARN] $($HwInfo.MemoryWarning)" "DarkYellow"
    }
} else {
    LogMsg "  [WARN] hardware-check.ps1 not found in scripts directory." "DarkYellow"
}

LogMsg "`n============================================================" "Cyan"
if ($AllChecksPassed) {
    LogMsg " DIAGNOSTIC RESULT: ALL ESSENTIAL CHECKS PASSED [READY]" "Green"
} else {
    LogMsg " DIAGNOSTIC RESULT: ONE OR MORE CHECKS FAILED [ACTION REQUIRED]" "Red"
}
LogMsg "============================================================" "Cyan"

if (-not $NoLogFile) {
    $script:LogEntries | Set-Content -Path $LogFile -Force
    Write-Host "`nDiagnostic log saved to: $LogFile" -ForegroundColor Cyan
}

return $AllChecksPassed
