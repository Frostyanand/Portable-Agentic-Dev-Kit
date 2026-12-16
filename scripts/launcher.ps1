<#
.SYNOPSIS
    Main orchestration launcher for Portable Ollama AI Kit & OpenCode Agentic Workstation.
.DESCRIPTION
    Detects host hardware, computes an adaptive context window based on available RAM/VRAM
    and model size, discovers all installed Ollama models and drop-in GGUFs, manages the
    isolated Ollama server (port 11435) and OpenCode tool-call proxy (port 11436), configures
    persistent project memory in agent\workspace_memory, and launches either Plain Chat CLI
    or the full offline OpenCode Agentic Coding CLI.
.PARAMETER Mode
    Execution mode: "LOCAL" (default: "LOCAL").
.PARAMETER LaunchTarget
    Launch mode: "Chat" (plain ollama CLI without harness) or "Agent" (full OpenCode harness).
.PARAMETER ModelTag
    Model tag to run. If omitted, presents interactive model selection.
.PARAMETER TargetDir
    Target codebase path for Agent mode. If omitted, prompts interactively.
.PARAMETER Port
    Dedicated Ollama server port (default: 11435).
.PARAMETER ProxyPort
    Dedicated local tool-call proxy port for OpenCode (default: 11436).
.PARAMETER Prompt
    Optional prompt for non-interactive one-shot execution.
.PARAMETER ContinueSession
    Continue the previous OpenCode session in Agent mode.
#>
[CmdletBinding()]
param (
    [ValidateSet("LOCAL")]
    [string]$Mode = "LOCAL",
    [ValidateSet("Chat", "Agent")]
    [string]$LaunchTarget = "Chat",
    [string]$ModelTag = "",
    [string]$TargetDir = "",
    [int]$Port = 11435,
    [int]$ProxyPort = 11436,
    [string]$Prompt = "",
    [switch]$ContinueSession,
    [switch]$ReuseWarmServices,
    [switch]$KeepWarmOnExit,
    [ValidateSet("Auto", "Core", "Standalone")]
    [string]$RuntimeProvider = "Auto",
    [ValidateSet("auto", "gpu", "gpu_cpu_offload", "cpu_ram", "wait")]
    [string]$RuntimePreference = "auto",
    [int]$WaitTimeoutSec = 30,
    [string]$CoreUrl = "http://127.0.0.1:11440",
    [string]$MemoryDirOverride = "",
    [string]$TempDirOverride = "",
    [string]$ResultMetaPath = "",
    [string]$TaskId = "",
    [string]$RouterEngine = "",
    [switch]$Inline,
    [switch]$SkipSessionPrompt
)

$ErrorActionPreference = "Stop"
$LaunchStartUtc = (Get-Date).ToUniversalTime().ToString("o")
$OpenCodeExitCode = 0
$CoreLease = $null
$ProxyProcessStarted = $null
$ExecutionMode = "standalone"
$RuntimeTierReason = ""
$LastSessionError = ""

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$JarvisRootCandidate = Split-Path -Parent $ProjectRoot
$JarvisGrandParent = if ($JarvisRootCandidate) { Split-Path -Parent $JarvisRootCandidate } else { "" }
$JarvisCoreExe = @(
    (Join-Path $JarvisGrandParent "core\bin\jarvis-core.exe"),
    (Join-Path $JarvisRootCandidate "core\bin\jarvis-core.exe"),
    (Join-Path $ProjectRoot "core\bin\jarvis-core.exe")
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

if ([string]::IsNullOrWhiteSpace($MemoryDirOverride) -and $env:PORTABLE_MEMORY_DIR_OVERRIDE) {
    $MemoryDirOverride = $env:PORTABLE_MEMORY_DIR_OVERRIDE
}
if ([string]::IsNullOrWhiteSpace($TempDirOverride) -and $env:PORTABLE_TEMP_DIR_OVERRIDE) {
    $TempDirOverride = $env:PORTABLE_TEMP_DIR_OVERRIDE
}
if ($env:JARVIS_CORE_URL) { $CoreUrl = $env:JARVIS_CORE_URL }
if ($env:JARVIS_RUNTIME_PREFERENCE -and $RuntimePreference -eq "auto") { $RuntimePreference = $env:JARVIS_RUNTIME_PREFERENCE }

$UseCore = $false
if ($RuntimeProvider -eq "Core") {
    $UseCore = $true
} elseif ($RuntimeProvider -eq "Auto") {
    if ($env:JARVIS_USE_CORE -eq "1" -and $JarvisCoreExe) {
        $UseCore = $true
    } elseif ($JarvisCoreExe) {
        $UseCore = $true
    } else {
        try {
            $h = Invoke-RestMethod -Uri "$($CoreUrl.TrimEnd('/'))/health" -TimeoutSec 1 -ErrorAction Stop
            if ($h -and $h.ok) { $UseCore = $true }
        } catch {}
    }
}
$CoreUrl = $CoreUrl.TrimEnd('/')
$RuntimeExe = Join-Path $ProjectRoot "runtime\ollama.exe"
if (-not (Test-Path $RuntimeExe) -and $JarvisCoreExe) {
    $CoreOllamaCandidate = Join-Path (Split-Path -Parent (Split-Path -Parent $JarvisCoreExe)) "runtime\ollama\ollama.exe"
    if (Test-Path $CoreOllamaCandidate) { $RuntimeExe = $CoreOllamaCandidate }
}
$ModelsDir = Join-Path $ProjectRoot "models"
$ImportsDir = Join-Path $ModelsDir "imports"
$LogsDir = Join-Path $ProjectRoot "logs"
$PidFile = Join-Path $LogsDir "server.pid"
$ProxyPidFile = Join-Path $LogsDir "proxy.pid"
$ServerOutLog = Join-Path $LogsDir "server_stdout.log"
$ServerErrLog = Join-Path $LogsDir "server_stderr.log"
$ProxyLog = Join-Path $LogsDir "proxy.log"
$StopScript = Join-Path $ScriptDir "stop.ps1"

$AgentRoot = Join-Path $ProjectRoot "agent"
$AgentBinDir = Join-Path $AgentRoot "bin"
$OpenCodeExe = Join-Path $AgentBinDir "opencode.exe"
$ToolProxyExe = Join-Path $AgentBinDir "ollama-tool-proxy.exe"
$OpenCodeConfigDir = Join-Path $AgentRoot "config\opencode"
$WorkspaceMemoryRoot = Join-Path $AgentRoot "workspace_memory"
$DefaultWorkspaceDir = Join-Path $ProjectRoot "workspace"

if (-not (Test-Path $LogsDir)) { New-Item -ItemType Directory -Path $LogsDir -Force | Out-Null }
if (-not (Test-Path $ImportsDir)) { New-Item -ItemType Directory -Path $ImportsDir -Force | Out-Null }

function Get-AdaptiveContextLength {
    param (
        [double]$TotalRamGB,
        [double]$FreeRamGB,
        [double]$VramGB,
        [double]$ModelSizeGB,
        [string]$ModelTagName,
        [string]$TargetMode
    )

    $isSmallCompact = ($ModelSizeGB -gt 0 -and $ModelSizeGB -le 6.8) -or ($ModelTagName -match "(^|[:\-_])(1b|2b|3b|4b|7b|8b|9b)($|[:\-_])")
    $isMoeWorkstation = $ModelTagName -match "(30b-a3b|35b-a3b|qwen4)"
    $isLarge24Plus = ($ModelSizeGB -gt 12.0) -or ($ModelTagName -match "(^|[:\-_])(24b|27b|30b|32b|35b|70b|devstral|qwen4)($|[:\-_])")

    if ($isSmallCompact) {
        if ($TotalRamGB -ge 30 -or $VramGB -ge 16) { return @{ Ctx = 65536; Reason = "32+ GB RAM / 16+ GB VRAM -> extended 64K context for compact model" } }
        if ($TargetMode -eq "Agent" -and $VramGB -gt 0 -and $VramGB -lt 10 -and $TotalRamGB -lt 24) {
            return @{ Ctx = 16384; Reason = "${VramGB} GB VRAM / ${TotalRamGB} GB RAM -> 16K context for compact agent (q8_0 KV, avoids premature compaction)" }
        }
        if ($TotalRamGB -ge 14) { return @{ Ctx = 32768; Reason = "16+ GB RAM detected -> full 32K context for compact model" } }
        if ($TotalRamGB -ge 10 -or $VramGB -ge 5) { return @{ Ctx = 16384; Reason = "10+ GB RAM / 5+ GB VRAM -> safe 16K context for compact agent" } }
        return @{ Ctx = 8192; Reason = "Constrained RAM (<10 GB) & low VRAM -> 8K context for compact model" }
    }

    if ($isLarge24Plus) {
        if ($isMoeWorkstation -and ($TotalRamGB -ge 48 -or $VramGB -ge 24)) { return @{ Ctx = 65536; Reason = "48+ GB RAM / 24+ GB VRAM -> 64K context for hybrid MoE" } }
        if ($TotalRamGB -ge 48 -or $VramGB -ge 24) { return @{ Ctx = 32768; Reason = "48+ GB RAM / 24+ GB VRAM -> 32K context for large model" } }
        if ($TotalRamGB -ge 30 -or $VramGB -ge 16) { return @{ Ctx = 24576; Reason = "30+ GB RAM / 16+ GB VRAM -> 24K context for large model" } }
        if ($TotalRamGB -ge 22) { return @{ Ctx = 16384; Reason = "24 GB RAM -> 16K context for large model" } }
        return @{ Ctx = 8192; Reason = "Limited RAM (<22 GB) -> conservative 8K context for large model" }
    }

    # 14B class (e.g., qwen2.5-coder:14b, qwen3:14b)
    if ($TotalRamGB -ge 30 -or $VramGB -ge 16) {
        return @{ Ctx = 32768; Reason = "32+ GB RAM / 16+ GB VRAM -> full native 32K context for 14B" }
    }
    if ($TotalRamGB -ge 20 -or $VramGB -ge 12) {
        return @{ Ctx = 24576; Reason = "24 GB RAM / 12 GB VRAM -> 24K context for 14B" }
    }
    if ($TotalRamGB -ge 14) {
        if ($TargetMode -eq "Agent" -and $FreeRamGB -lt 8.0 -and $VramGB -lt 10) {
            return @{ Ctx = 12288; Reason = "16 GB RAM ($FreeRamGB GB free) -> balanced 12K context for 14B agent (avoids heavy swap)" }
        }
        return @{ Ctx = 16384; Reason = "16 GB RAM detected -> 16K context for 14B" }
    }
    return @{ Ctx = 8192; Reason = "Low RAM (<14 GB) -> minimal 8K context for 14B" }
}

function Get-ProjectSlug {
    param([string]$PathStr)
    $norm = $PathStr.TrimEnd('\', '/').ToLowerInvariant()
    $leaf = Split-Path -Leaf $PathStr.TrimEnd('\', '/')
    if ([string]::IsNullOrWhiteSpace($leaf)) { $leaf = "root" }
    $safeLeaf = ($leaf -replace "[^a-zA-Z0-9_\-]", "_").Trim("_")
    if ($safeLeaf.Length -gt 24) { $safeLeaf = $safeLeaf.Substring(0, 24) }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $hashBytes = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($norm))
    $hex = -join ($hashBytes[0..3] | ForEach-Object { $_.ToString("x2") })
    return "${safeLeaf}_${hex}"
}

function Write-PortableRepoMap {
    param(
        [string]$RootDir,
        [string]$OutputFile
    )
    $skipPattern = '[\\/](\.git|node_modules|dist|build|\.venv|venv|__pycache__|target|bin|obj|blobs|runtime|\.next|\.cache)([\\/]|$)'
    $codeExts = @('.py', '.js', '.ts', '.tsx', '.jsx', '.cs', '.ps1', '.go', '.rs', '.java', '.c', '.cpp', '.h')
    $allFiles = @(Get-ChildItem -Path $RootDir -Recurse -File -ErrorAction SilentlyContinue | Where-Object {
        $_.FullName -notmatch $skipPattern
    } | Sort-Object FullName)

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("# Repository Map (Auto-generated at launch)")
    $lines.Add("Target: ``$RootDir`` | Files scanned: $($allFiles.Count)")
    $lines.Add("")

    if ($allFiles.Count -eq 0) {
        $lines.Add("_(Workspace currently empty.)_")
        $lines -join "`n" | Set-Content -Path $OutputFile -Encoding utf8
        return
    }

    $pyCmd = Get-Command python -ErrorAction SilentlyContinue
    if (-not $pyCmd) { $pyCmd = Get-Command py -ErrorAction SilentlyContinue }
    $pyAstMap = @{}
    $pyFiles = @($allFiles | Where-Object { $_.Extension -eq '.py' } | Select-Object -First 60)
    if ($pyCmd -and $pyFiles.Count -gt 0) {
        try {
            $pyScript = @'
import ast, json, sys
out = {}
for p in sys.argv[1:]:
    try:
        with open(p, "r", encoding="utf-8-sig") as f:
            tree = ast.parse(f.read(), filename=p)
        syms = []
        for n in tree.body:
            if isinstance(n, ast.ClassDef):
                methods = [m.name for m in n.body if isinstance(m, (ast.FunctionDef, ast.AsyncFunctionDef))]
                syms.append(f"class {n.name}({', '.join(methods[:8])})" if methods else f"class {n.name}")
            elif isinstance(n, (ast.FunctionDef, ast.AsyncFunctionDef)):
                args = [a.arg for a in n.args.args]
                syms.append(f"def {n.name}({', '.join(args[:6])})")
        if syms:
            out[p] = syms[:12]
    except Exception:
        pass
print(json.dumps(out))
'@
            $tmpAstPy = Join-Path $LogsDir "repo_ast_scan.tmp.py"
            $pyScript | Set-Content -Path $tmpAstPy -Encoding utf8
            try {
                $pyArgs = @($tmpAstPy) + ($pyFiles | ForEach-Object { $_.FullName })
                $prevEap = $ErrorActionPreference
                $ErrorActionPreference = "Continue"
                $jsonRaw = (& $pyCmd.Source @pyArgs 2>$null) -join ""
                $ErrorActionPreference = $prevEap
            } finally {
                Remove-Item -Path $tmpAstPy -Force -ErrorAction SilentlyContinue
            }
            if ($jsonRaw) {
                $parsed = $jsonRaw | ConvertFrom-Json
                foreach ($prop in $parsed.PSObject.Properties) {
                    $pyAstMap[$prop.Name] = @($prop.Value)
                }
            }
        } catch {}
    }

    $count = 0
    foreach ($f in $allFiles) {
        if ($count -ge 60 -or $lines.Count -ge 100) {
            $lines.Add("- ... ($($allFiles.Count - $count) more file(s) omitted; use glob/grep to inspect)")
            break
        }
        $rel = $f.FullName.Substring($RootDir.Length).TrimStart('\', '/').Replace('\', '/')
        if ($pyAstMap.ContainsKey($f.FullName)) {
            $syms = $pyAstMap[$f.FullName] -join "; "
            $lines.Add("- ``$rel``: $syms")
        } elseif ($codeExts -contains $f.Extension.ToLowerInvariant()) {
            $rxSyms = [System.Collections.Generic.List[string]]::new()
            try {
                foreach ($ln in (Get-Content -Path $f.FullName -TotalCount 200 -ErrorAction SilentlyContinue)) {
                    if ($ln -match '^\s*(?:export\s+)?(?:async\s+)?(?:function|def|class|func|fn|public\s+(?:class|static|async)|function)\s+([A-Za-z_][A-Za-z0-9_\-]*)') {
                        $sym = $matches[0].Trim()
                        if ($sym.Length -gt 65) { $sym = $sym.Substring(0, 62) + "..." }
                        if ($rxSyms.Count -lt 8) { $rxSyms.Add($sym) }
                    }
                }
            } catch {}
            if ($rxSyms.Count -gt 0) {
                $lines.Add("- ``$rel``: $($rxSyms -join '; ')")
            } else {
                $lines.Add("- ``$rel``")
            }
        } else {
            $lines.Add("- ``$rel``")
        }
        $count++
    }
    $lines -join "`n" | Set-Content -Path $OutputFile -Encoding utf8
}

if ([Environment]::UserInteractive -and -not $Prompt) {
    try { Clear-Host } catch {}
}

$BannerTitle = if ($LaunchTarget -eq "Agent") {
    "     PORTABLE AGENTIC CODING WORKSTATION (OPENCODE + OLLAMA)    "
} else {
    "             PORTABLE OLLAMA WORKSTATION (CHAT CLI)             "
}

Write-Host "================================================================" -ForegroundColor Cyan
Write-Host $BannerTitle -ForegroundColor Cyan
Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "Mode:    $Mode ($LaunchTarget)" -ForegroundColor Yellow
Write-Host "Server:  127.0.0.1:$Port (Isolated Ollama)" -ForegroundColor White
if ($LaunchTarget -eq "Agent") {
    Write-Host "Harness: OpenCode CLI via Tool Proxy (127.0.0.1:$ProxyPort)" -ForegroundColor White
}
Write-Host "Root:    $ProjectRoot" -ForegroundColor Gray
Write-Host ""

# 1. Validate Runtimes
Write-Host "Checking runtimes ($(if ($UseCore) { 'Jarvis Core' } else { 'Standalone Portable' }))..." -NoNewline
if ($UseCore) {
    $coreAlive = $false
    try {
        $hc = Invoke-RestMethod -Uri "$CoreUrl/health" -TimeoutSec 2 -ErrorAction Stop
        if ($hc -and $hc.ok) { $coreAlive = $true }
    } catch {}
    if (-not $coreAlive) {
        if (-not $JarvisCoreExe -or -not (Test-Path $JarvisCoreExe)) {
            if ($RuntimeProvider -eq "Auto" -and (Test-Path $RuntimeExe)) {
                Write-Host " [Core missing -> Standalone fallback]" -ForegroundColor Yellow
                $UseCore = $false
            } else {
                Write-Host " [FAILED]" -ForegroundColor Red
                throw "Core runtime requested, but jarvis-core.exe not found."
            }
        } else {
            $corePort = 11440
            if ($CoreUrl -match ":(\d+)$") { $corePort = [int]$Matches[1] }
            $ensureOut = & $JarvisCoreExe ensure --port $corePort 2>&1
            if ($LASTEXITCODE -ne 0) {
                if ($RuntimeProvider -eq "Auto" -and (Test-Path $RuntimeExe)) {
                    Write-Host " [Core offline -> Standalone fallback]" -ForegroundColor Yellow
                    $UseCore = $false
                } else {
                    Write-Host " [FAILED]" -ForegroundColor Red
                    throw "Failed to start Jarvis Core daemon: $ensureOut"
                }
            }
        }
    }
}
if (-not $UseCore) {
    if (-not (Test-Path $RuntimeExe)) {
        Write-Host " [FAILED]" -ForegroundColor Red
        Write-Host "`nError: Portable Ollama runtime was not found at: $RuntimeExe" -ForegroundColor Red
        if (-not $Prompt) { Read-Host "`nPress Enter to exit..." }
        exit 1
    }
}
if ($LaunchTarget -eq "Agent") {
    if (-not (Test-Path $OpenCodeExe)) {
        Write-Host " [FAILED]" -ForegroundColor Red
        Write-Host "`nError: Portable OpenCode CLI was not found at: $OpenCodeExe" -ForegroundColor Red
        if (-not $Prompt) { Read-Host "`nPress Enter to exit..." }
        exit 1
    }
    if (-not (Test-Path $ToolProxyExe)) {
        Write-Host " [FAILED]" -ForegroundColor Red
        Write-Host "`nError: Portable Tool Proxy was not found at: $ToolProxyExe" -ForegroundColor Red
        if (-not $Prompt) { Read-Host "`nPress Enter to exit..." }
        exit 1
    }
}
Write-Host " [OK]" -ForegroundColor Green

function Test-SupportsDualThinkMode {
    param([string]$Tag)
    if ([string]::IsNullOrWhiteSpace($Tag)) { return $false }
    if ($Tag -match "-think$") { return $false }
    if ($Tag -match "qwen2\.5|qwen3-coder|deepseek") { return $false }
    return ($Tag -match "^qwen3(\.5)?[:\-_]|qwen3\.5|rana|omnicoder|izumx|ornith")
}

function Test-IsUncensoredModel {
    param([string]$Tag)
    if ([string]::IsNullOrWhiteSpace($Tag)) { return $false }
    return ($Tag -match "rana|abliterated|uncensored|obliterated|izumx|cyber-ornith|ornith-uncensored|heretic")
}

# 2. Discover Available Models (manifests-v2, manifests, and drop-in GGUFs)
function Get-DiscoveredPortableModels {
    $list = [System.Collections.Generic.List[PSCustomObject]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    $ManifestRoots = @(
        (Join-Path $ModelsDir "manifests-v2"),
        (Join-Path $ModelsDir "manifests")
    )

    foreach ($ManifestsRoot in $ManifestRoots) {
        if (Test-Path $ManifestsRoot) {
            $ManifestFiles = Get-ChildItem -Path $ManifestsRoot -Recurse -File -ErrorAction SilentlyContinue | Where-Object {
                $_.FullName -notmatch "schema\.json"
            }
            foreach ($mf in $ManifestFiles) {
                $rel = $mf.FullName.Substring($ManifestsRoot.Length).TrimStart("\/")
                $parts = $rel -split "[\\/]"
                if ($parts.Count -ge 4) {
                    $tagFull = if ($parts[1] -eq "library") { "$($parts[2]):$($parts[3])" } else { "$($parts[1])/$($parts[2]):$($parts[3])" }
                } elseif ($parts.Count -ge 2) {
                    $tagFull = ($parts[0..($parts.Count - 1)]) -join ":"
                } else {
                    $tagFull = $mf.Name
                }

                if ($seen.Contains($tagFull)) { continue }
                [void]$seen.Add($tagFull)

                $modelBytes = [int64]0
                try {
                    $mJson = Get-Content -Path $mf.FullName -Raw | ConvertFrom-Json
                    if ($mJson.layers) {
                        foreach ($layer in $mJson.layers) {
                            $modelBytes += [int64]$layer.size
                        }
                    }
                } catch {}

                $sizeGB = if ($modelBytes -gt 0) { [math]::Round($modelBytes / 1GB, 2) } else { 0 }
                $sizeStr = if ($modelBytes -gt 0) { "$([math]::Round($modelBytes / 1GB, 1)) GB" } else { "Installed" }

                $list.Add([PSCustomObject]@{
                    Tag = $tagFull
                    BaseTag = $tagFull
                    DisplayName = $tagFull
                    Size = $sizeStr
                    SizeGB = $sizeGB
                    Type = "Library"
                    IsGguf = $false
                    ThinkMode = $false
                    SourcePath = $mf.FullName
                })

                if (Test-SupportsDualThinkMode -Tag $tagFull) {
                    $thinkTag = "${tagFull}-think"
                    if (-not $seen.Contains($thinkTag)) {
                        [void]$seen.Add($thinkTag)
                        $list.Add([PSCustomObject]@{
                            Tag = $thinkTag
                            BaseTag = $tagFull
                            DisplayName = "$tagFull (Think)"
                            Size = $sizeStr
                            SizeGB = $sizeGB
                            Type = "Library (Think)"
                            IsGguf = $false
                            ThinkMode = $true
                            SourcePath = $mf.FullName
                        })
                    }
                }
            }
        }
    }

    if (Test-Path $ImportsDir) {
        $GgufFiles = Get-ChildItem -Path $ImportsDir -Filter "*.gguf" -File -ErrorAction SilentlyContinue
        foreach ($gf in $GgufFiles) {
            $cleanName = ([System.IO.Path]::GetFileNameWithoutExtension($gf.Name).ToLower() -replace "[^a-z0-9_\-\.]", "-").Trim("-")
            $customTag = "custom-$cleanName"
            if ($seen.Contains($customTag) -or $seen.Contains("${customTag}:latest")) { continue }
            $sizeGB = [math]::Round($gf.Length / 1GB, 2)
            $sizeStr = "$([math]::Round($gf.Length / 1GB, 1)) GB"
            $list.Add([PSCustomObject]@{
                Tag = $customTag
                BaseTag = $customTag
                DisplayName = $gf.Name
                Size = $sizeStr
                SizeGB = $sizeGB
                Type = "Drop-in GGUF"
                IsGguf = $true
                ThinkMode = $false
                SourcePath = $gf.FullName
            })
        }
    }
    return $list
}

Write-Host "Discovering models..." -NoNewline
$AvailableModels = $null
if ($UseCore) {
    try {
        $coreModelsResp = Invoke-RestMethod -Uri "$CoreUrl/v1/models" -TimeoutSec 5 -ErrorAction Stop
        if (-not $coreModelsResp -or -not $coreModelsResp.models -or $coreModelsResp.models.Count -eq 0) {
            try { $coreModelsResp = Invoke-RestMethod -Uri "$CoreUrl/v1/models/scan" -Method Post -ContentType "application/json" -Body "{}" -TimeoutSec 10 -ErrorAction Stop } catch {}
        }
        $coreList = [System.Collections.Generic.List[PSCustomObject]]::new()
        $coreSeen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($cm in $coreModelsResp.models) {
            if ($cm.domain -notin @("agentic-coding", "shared", "coding")) { continue }
            if (-not $coreSeen.Add($cm.tag)) { continue }
            $szGb = [double]$cm.size_gb
            $szStr = if ($szGb -gt 0) { "$([math]::Round($szGb, 1)) GB" } else { "Core" }
            $isGguf = ($cm.format -eq "gguf")
            $coreList.Add([PSCustomObject]@{
                Tag = $cm.tag
                BaseTag = $cm.tag
                DisplayName = "$($cm.tag) [core/$($cm.domain)]"
                Size = $szStr
                SizeGB = $szGb
                Type = "Core ($($cm.domain))"
                IsGguf = $isGguf
                ThinkMode = $false
                SourcePath = $cm.path
            })
            if (Test-SupportsDualThinkMode -Tag $cm.tag) {
                $thinkTag = "$($cm.tag)-think"
                if ($coreSeen.Add($thinkTag)) {
                    $coreList.Add([PSCustomObject]@{
                        Tag = $thinkTag
                        BaseTag = $cm.tag
                        DisplayName = "$($cm.tag) (Think) [core]"
                        Size = $szStr
                        SizeGB = $szGb
                        Type = "Core (Think)"
                        IsGguf = $isGguf
                        ThinkMode = $true
                        SourcePath = $cm.path
                    })
                }
            }
        }
        if ($coreList.Count -gt 0) { $AvailableModels = $coreList }
    } catch {}
}
if (-not $AvailableModels) {
    $AvailableModels = Get-DiscoveredPortableModels
}
Write-Host " [Found $($AvailableModels.Count) model(s)]" -ForegroundColor Green

# 3. Audit Hardware
Write-Host "Auditing hardware..." -NoNewline
$HwInfo = $null
if ($UseCore) {
    try {
        $coreHw = Invoke-RestMethod -Uri "$CoreUrl/v1/system/hardware" -TimeoutSec 5 -ErrorAction Stop
        $HwInfo = [PSCustomObject]@{
            TotalRamGB = [double]$coreHw.total_ram_gb
            FreeRamGB = [double]$coreHw.free_ram_gb
            NvidiaGpuFound = [bool]$coreHw.nvidia_gpu_found
            NvidiaGpuName = $coreHw.nvidia_gpu_name
            NvidiaVramGB = [double]$coreHw.total_vram_gb
            FreeVramGB = [double]$coreHw.free_vram_gb
            GpuAccelerationStatus = $coreHw.gpu_acceleration_status
            CPU = $coreHw.cpu
            Tier = $coreHw.tier
        }
        Write-Host " [OK via Core]" -ForegroundColor Green
        Write-Host "  RAM:  $($HwInfo.TotalRamGB) GB total ($($HwInfo.FreeRamGB) GB free)" -ForegroundColor DarkGray
        if ($HwInfo.NvidiaGpuFound) {
            Write-Host "  GPU:  $($HwInfo.NvidiaGpuName) ($($HwInfo.NvidiaVramGB) GB VRAM, $($HwInfo.FreeVramGB) GB free)" -ForegroundColor DarkGray
            Write-Host "  Mode: $($HwInfo.GpuAccelerationStatus)" -ForegroundColor DarkGray
        }
    } catch {}
}
if (-not $HwInfo) {
    $HwScript = Join-Path $ScriptDir "hardware-check.ps1"
    if (Test-Path $HwScript) {
        try {
            $HwInfo = & $HwScript -Json | ConvertFrom-Json
            Write-Host " [OK]" -ForegroundColor Green
            Write-Host "  RAM:  $($HwInfo.TotalRamGB) GB total ($($HwInfo.FreeRamGB) GB free)" -ForegroundColor DarkGray
            if ($HwInfo.NvidiaGpuFound) {
                Write-Host "  GPU:  $($HwInfo.NvidiaGpuName) ($($HwInfo.NvidiaVramGB) GB VRAM)" -ForegroundColor DarkGray
                Write-Host "  Mode: $($HwInfo.GpuAccelerationStatus)" -ForegroundColor DarkGray
            } else {
                Write-Host "  CPU:  $($HwInfo.CPU) (CPU-only execution)" -ForegroundColor DarkGray
            }
        } catch {
            Write-Host " [OK]" -ForegroundColor Green
        }
    } else {
        Write-Host " [SKIPPED]" -ForegroundColor DarkGray
    }
}

$TotalRamGB = if ($HwInfo) { [double]$HwInfo.TotalRamGB } else { 16.0 }
$FreeRamGB  = if ($HwInfo) { [double]$HwInfo.FreeRamGB } else { 8.0 }
$VramGB     = if ($HwInfo -and $HwInfo.NvidiaGpuFound) { [double]$HwInfo.NvidiaVramGB } else { 0.0 }

$CatalogScript = Join-Path $ScriptDir "model-catalog.ps1"
if ($AvailableModels.Count -eq 0 -and -not $ModelTag) {
    Write-Host "`nNo local models found in $ModelsDir yet." -ForegroundColor Yellow
    if (-not $Prompt -and (Test-Path $CatalogScript)) {
        . $CatalogScript -NonInteractive
        $addedTag = Invoke-InteractiveModelCatalog -TotalRamGB $TotalRamGB -VramGB $VramGB -Port $Port
        $AvailableModels = Get-DiscoveredPortableModels
    }
    if ($AvailableModels.Count -eq 0) {
        Write-Host "`nError: Still no models available. Drop a .gguf into '$ImportsDir' or run model-catalog.ps1." -ForegroundColor Red
        if (-not $Prompt) { Read-Host "`nPress Enter to exit..." }
        exit 1
    }
}

# 4. Model Selection
$SelectedModel = $null

if ($ModelTag) {
    $match = $AvailableModels | Where-Object { $_.Tag -eq $ModelTag -or $_.DisplayName -eq $ModelTag } | Select-Object -First 1
    if ($match) {
        $SelectedModel = $match
    } else {
        $isExplicitThink = $ModelTag -match "-think$"
        $baseExplicit = $ModelTag -replace "-think$", ""
        $SelectedModel = [PSCustomObject]@{
            Tag = $ModelTag
            BaseTag = $baseExplicit
            DisplayName = if ($isExplicitThink) { "$baseExplicit (Think)" } else { $ModelTag }
            Size = "Custom"
            SizeGB = 8.0
            Type = "Specified"
            IsGguf = $false
            ThinkMode = $isExplicitThink
            SourcePath = ""
        }
    }
} else {
    while ($null -eq $SelectedModel) {
        Write-Host "`n================================================================" -ForegroundColor Cyan
        Write-Host "                   AVAILABLE MODELS TO RUN                      " -ForegroundColor Cyan
        Write-Host "================================================================" -ForegroundColor Cyan

        for ($i = 0; $i -lt $AvailableModels.Count; $i++) {
            $m = $AvailableModels[$i]
            $num = $i + 1
            $nameCol = $m.DisplayName.PadRight(28)
            $sizeCol = $m.Size.PadRight(10)
            $isUncensored = Test-IsUncensoredModel -Tag $m.Tag
            $isDualThink = Test-SupportsDualThinkMode -Tag $m.BaseTag
            $roleHint = if ($m.ThinkMode) {
                            if ($isUncensored) { "[Uncensored / Deep Think + Tools]" } else { "[Deep Thinking + Tools]" }
                        }
                        elseif ($isUncensored -and $isDualThink) { "[Uncensored / Fast (No-Think)]" }
                        elseif ($isUncensored) { "[Uncensored / Direct]" }
                        elseif ($m.Tag -match "^qwen3(\.5)?:" -and $m.Tag -notmatch "coder") { "[Coding / Fast (No-Think)]" }
                        elseif ($m.Tag -match "coder.*7b|7b.*coder") { "[Coding / Fast Agent]" }
                        elseif ($m.Tag -match "coder|devstral|qwen4") { "[Coding / Hybrid Agent]" }
                        elseif ($m.Tag -match "deepseek") { "[Math / Simple Q&A]" }
                        else { "[$($m.Type)]" }

            $color = if ($isUncensored) { "Yellow" } elseif ($m.Tag -match "14b|24b|30b|35b|qwen4") { "Magenta" } elseif ($m.Tag -match "7b|8b|9b|4b") { "Green" } else { "Yellow" }
            Write-Host "  [$num] " -NoNewline -ForegroundColor White
            Write-Host "$nameCol " -NoNewline -ForegroundColor $color
            Write-Host "$sizeCol " -NoNewline -ForegroundColor Gray
            Write-Host "$roleHint" -ForegroundColor DarkCyan
        }

        Write-Host "----------------------------------------------------------------" -ForegroundColor DarkGray
        if (Test-Path $CatalogScript) {
            Write-Host "  [A] Add / Download New Model (Top 10 Recommended + Custom HF/Ollama)" -ForegroundColor Cyan
        }
        Write-Host "Tip: Drop any .gguf model into models\imports\ to auto-detect at boot." -ForegroundColor DarkYellow
        if ($LaunchTarget -eq "Agent") {
            Write-Host "Note: Coding / Qwen3.5 / Qwen2.5-Coder models work best for tool calling." -ForegroundColor DarkGray
        }
        Write-Host "----------------------------------------------------------------" -ForegroundColor DarkGray

        $defaultIndex = 1
        if ($LaunchTarget -eq "Agent") {
            for ($i = 0; $i -lt $AvailableModels.Count; $i++) {
                if (-not $AvailableModels[$i].ThinkMode -and -not (Test-IsUncensoredModel -Tag $AvailableModels[$i].Tag) -and $AvailableModels[$i].Tag -match "coder|qwen3\.5|qwen4|14b") {
                    $defaultIndex = $i + 1
                    break
                }
            }
        } else {
            for ($i = 0; $i -lt $AvailableModels.Count; $i++) {
                if ($AvailableModels[$i].Tag -match "7b|8b|9b|deepseek") {
                    $defaultIndex = $i + 1
                    break
                }
            }
        }

        $choice = Read-Host "`nSelect model [1-$($AvailableModels.Count), A=Download New, Default: $defaultIndex]"
        if ($choice -match '^[Aa]$' -and (Test-Path $CatalogScript)) {
            . $CatalogScript -NonInteractive
            $null = Invoke-InteractiveModelCatalog -TotalRamGB $TotalRamGB -VramGB $VramGB -Port $Port
            $AvailableModels = Get-DiscoveredPortableModels
            continue
        }
        if ([string]::IsNullOrWhiteSpace($choice)) {
            $SelectedModel = $AvailableModels[$defaultIndex - 1]
        } elseif ($choice -match '^\d+$' -and [int]$choice -ge 1 -and [int]$choice -le $AvailableModels.Count) {
            $SelectedModel = $AvailableModels[[int]$choice - 1]
        } else {
            $match = $AvailableModels | Where-Object { $_.Tag -eq $choice -or $_.DisplayName -like "*$choice*" } | Select-Object -First 1
            if ($match) {
                $SelectedModel = $match
            } else {
                Write-Host "Choice not recognized. Using default ($($AvailableModels[$defaultIndex - 1].DisplayName))." -ForegroundColor Yellow
                $SelectedModel = $AvailableModels[$defaultIndex - 1]
            }
        }
    }
}

$CtxInfo = Get-AdaptiveContextLength `
    -TotalRamGB $TotalRamGB `
    -FreeRamGB $FreeRamGB `
    -VramGB $VramGB `
    -ModelSizeGB $SelectedModel.SizeGB `
    -ModelTagName $SelectedModel.Tag `
    -TargetMode $LaunchTarget

$ComputedCtx = [int]$CtxInfo.Ctx

Write-Host "`nSelected Model:   " -NoNewline -ForegroundColor White
Write-Host "$($SelectedModel.DisplayName) ($($SelectedModel.Size))" -ForegroundColor Green
Write-Host "Adaptive Context: " -NoNewline -ForegroundColor White
Write-Host "$ComputedCtx tokens " -NoNewline -ForegroundColor Cyan
Write-Host "($($CtxInfo.Reason))" -ForegroundColor DarkGray

# 5. Agent Mode Workspace & Persistent Memory Setup
$ResolvedTargetDir = $DefaultWorkspaceDir
$MemoryDir = ""
if ($LaunchTarget -eq "Agent") {
    . (Join-Path $ScriptDir "api-config.ps1")
    $ApiCfg = Ensure-PortableApiConfig -KitRoot $ProjectRoot -AllowOfflineSkip -NonInteractive:([bool]$Prompt)
    $ApiCfgPath = Get-PortableApiConfigPath -KitRoot $ProjectRoot
    $env:PORTABLE_API_CONFIG_PATH = $ApiCfgPath
    if ($ApiCfg.mode -eq "router") {
        $rc = Resolve-RouterConnectionDetails -KitRoot $ProjectRoot -Cfg $ApiCfg -RequestedEngine $RouterEngine
        $env:PORTABLE_CLOUD_ROUTER_URL = $rc.BuiltinUrl
        $env:FREELLMAPI_URL = $rc.FreeLlmApiUrl
        if ($rc.FreeLlmApiKey) { $env:FREELLMAPI_API_KEY = $rc.FreeLlmApiKey }
        $env:PORTABLE_ROUTER_ENGINE = $rc.Engine
    } elseif ($RouterEngine) {
        $env:PORTABLE_ROUTER_ENGINE = $RouterEngine
    }
    if ([string]::IsNullOrWhiteSpace($TargetDir) -and -not $Prompt) {
        if (-not (Test-Path $DefaultWorkspaceDir)) {
            New-Item -ItemType Directory -Path $DefaultWorkspaceDir -Force | Out-Null
        }
        Write-Host "`n----------------------------------------------------------------" -ForegroundColor DarkGray
        Write-Host "Enter or drag-and-drop the target codebase folder path." -ForegroundColor White
        $enteredPath = Read-Host "Target folder [Enter for default: $DefaultWorkspaceDir]"
        if (-not [string]::IsNullOrWhiteSpace($enteredPath)) {
            $TargetDir = $enteredPath.Trim().Trim('"', "'")
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($TargetDir)) {
        if (-not (Test-Path $TargetDir -PathType Container)) {
            Write-Host "`nError: Target directory does not exist: $TargetDir" -ForegroundColor Red
            if (-not $Prompt) { Read-Host "`nPress Enter to exit..." }
            exit 1
        }
        $ResolvedTargetDir = (Resolve-Path $TargetDir).Path
    } else {
        if (-not (Test-Path $DefaultWorkspaceDir)) {
            New-Item -ItemType Directory -Path $DefaultWorkspaceDir -Force | Out-Null
        }
        $ResolvedTargetDir = (Resolve-Path $DefaultWorkspaceDir).Path
    }

    if (-not $ContinueSession -and -not $Prompt -and -not $SkipSessionPrompt) {
        Write-Host "`nSession Mode:" -ForegroundColor White
        Write-Host "  [1] Start fresh session (still reads persistent PLAN/TASKS/NOTES)" -ForegroundColor Gray
        Write-Host "  [2] Continue last OpenCode conversation (-c)" -ForegroundColor Gray
        $sessChoice = Read-Host "Select [1-2, Default: 1]"
        if ($sessChoice.Trim() -eq "2") { $ContinueSession = $true }
    }

    # Initialize persistent workspace memory (isolated task dir when MemoryDirOverride is set)
    $ProjectSlug = Get-ProjectSlug -PathStr $ResolvedTargetDir
    if (-not [string]::IsNullOrWhiteSpace($MemoryDirOverride)) {
        $MemoryDir = $MemoryDirOverride
        $TaskConfigDir = Join-Path $MemoryDir "opencode_config"
        if (-not (Test-Path $TaskConfigDir)) { New-Item -ItemType Directory -Path $TaskConfigDir -Force | Out-Null }
        $baseAgents = Join-Path $OpenCodeConfigDir "AGENTS.md"
        if (Test-Path $baseAgents) { Copy-Item $baseAgents (Join-Path $TaskConfigDir "AGENTS.md") -Force }
        $baseCmds = Join-Path $OpenCodeConfigDir "commands"
        if (Test-Path $baseCmds) {
            $dstCmds = Join-Path $TaskConfigDir "commands"
            if (-not (Test-Path $dstCmds)) { Copy-Item $baseCmds $dstCmds -Recurse -Force }
        }
        $EffectiveOpenCodeConfigDir = $TaskConfigDir
    } else {
        $MemoryDir = Join-Path $WorkspaceMemoryRoot $ProjectSlug
        $EffectiveOpenCodeConfigDir = $OpenCodeConfigDir
    }
    if (-not (Test-Path $MemoryDir)) {
        New-Item -ItemType Directory -Path $MemoryDir -Force | Out-Null
    }

    $PlanFile = Join-Path $MemoryDir "PLAN.md"
    $TasksFile = Join-Path $MemoryDir "TASKS.md"
    $NotesFile = Join-Path $MemoryDir "NOTES.md"
    $RepoMapFile = Join-Path $MemoryDir "REPO_MAP.md"

    if (-not (Test-Path $PlanFile)) {
        "# Project Plan ($ProjectSlug)`n`nTarget Directory: ``$ResolvedTargetDir```n`n## Current Goal`n- (To be populated by /plan-task or active coding session)`n" | Set-Content -Path $PlanFile -Encoding utf8
    }
    if (-not (Test-Path $TasksFile)) {
        "# Task Checklist ($ProjectSlug)`n`n- [ ] Explore target codebase and define tasks`n" | Set-Content -Path $TasksFile -Encoding utf8
    }
    if (-not (Test-Path $NotesFile)) {
        "# Engineering Notes & Bug Log ($ProjectSlug)`n`nRecord discovered root causes, test commands, and key decisions here.`n" | Set-Content -Path $NotesFile -Encoding utf8
    }
    Write-PortableRepoMap -RootDir $ResolvedTargetDir -OutputFile $RepoMapFile

    # Update ACTIVE_WORKSPACE.md so the model immediately sees exact paths on turn 1
    $ActiveWorkspacePath = Join-Path $EffectiveOpenCodeConfigDir "ACTIVE_WORKSPACE.md"
    $ActiveWorkspaceContent = @"
# Active Portable Workspace Context

- **Target Project Directory:** ``$ResolvedTargetDir``
- **Persistent Memory Directory (``PORTABLE_MEMORY_DIR``):** ``$MemoryDir``
  - Repo map (files & signatures): ``$RepoMapFile``
  - Plan file: ``$PlanFile``
  - Task checklist: ``$TasksFile``
  - Notes & bug log: ``$NotesFile``

Rules:
- For casual greetings (e.g. "hi", "hello") or simple general questions, reply directly in 1-2 sentences WITHOUT reading memory/repo files.
- Only read ``$RepoMapFile`` at the start of an actual coding, debugging, or planning task, and keep checklist/plan/notes updated inside ``$MemoryDir``.
"@
    $ActiveWorkspaceContent | Set-Content -Path $ActiveWorkspacePath -Encoding utf8

    Write-Host "Target Codebase:  " -NoNewline -ForegroundColor White
    Write-Host "$ResolvedTargetDir" -ForegroundColor Yellow
    Write-Host "Workspace Memory: " -NoNewline -ForegroundColor White
    Write-Host "$MemoryDir" -ForegroundColor Gray
}

# 6. Acquire Core Runtime Lease OR Start Isolated Portable Ollama Server
$RunBaseTag = if ($SelectedModel.BaseTag) { $SelectedModel.BaseTag } else { $SelectedModel.Tag }
$UpstreamOllamaUrl = "http://127.0.0.1:$Port"
$ServerStartedByUs = $false
$OrigHome = $env:HOME
$OrigUserProfile = $env:USERPROFILE
$OrigTemp = $env:TEMP
$OrigTmp = $env:TMP
$OrigPath = $env:PATH

function Invoke-CoreAcquireRequest {
    param([string]$Url, [hashtable]$Payload, [int]$TimeoutMs = 95000)
    $json = $Payload | ConvertTo-Json -Compress
    $req = [System.Net.HttpWebRequest]::Create($Url)
    $req.Method = "POST"
    $req.ContentType = "application/json; charset=utf-8"
    $req.Timeout = $TimeoutMs
    $req.Proxy = $null
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
    $req.ContentLength = $bytes.Length
    $s = $req.GetRequestStream(); $s.Write($bytes, 0, $bytes.Length); $s.Close()
    try {
        $resp = [System.Net.HttpWebResponse]$req.GetResponse()
        $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
        $txt = $sr.ReadToEnd(); $sr.Close()
        return @{ status = [int]$resp.StatusCode; body = ($txt | ConvertFrom-Json); raw = $txt }
    } catch [System.Net.WebException] {
        $resp = [System.Net.HttpWebResponse]$_.Exception.Response
        if (-not $resp) { throw }
        $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
        $txt = $sr.ReadToEnd(); $sr.Close()
        $parsed = $null
        try { $parsed = $txt | ConvertFrom-Json } catch {}
        return @{ status = [int]$resp.StatusCode; body = $parsed; raw = $txt }
    }
}

try {
if ($UseCore) {
    # Auto-ensure Jarvis Core daemon is running when binary is present
    if ($JarvisCoreExe -and (Test-Path $JarvisCoreExe)) {
        try {
            $null = Invoke-RestMethod -Uri "$CoreUrl/health" -TimeoutSec 1 -ErrorAction Stop
        } catch {
            $corePort = 11440
            if ($CoreUrl -match ":(\d+)$") { $corePort = [int]$Matches[1] }
            $null = & $JarvisCoreExe ensure --port $corePort 2>&1
        }
    }
    Write-Host "`nRequesting runtime lease from Jarvis Core ($CoreUrl) for '$RunBaseTag' (pref=$RuntimePreference)..." -NoNewline
    $reqPayload = @{
        module = "agentic-dev-kit"
        engine = "ollama"
        model = $SelectedModel.Tag
        domain = "agentic-coding"
        models_dir = $ModelsDir
        num_ctx = $ComputedCtx
        kv_cache_type = "q8_0"
        flash_attention = $true
        num_parallel = $(if ($VramGB -ge 16) { 2 } else { 1 })
        priority = 60
        ttl_sec = $(if ($LaunchTarget -eq "Chat" -and -not $Prompt) { 3600 } else { 900 })
        runtime_preference = $RuntimePreference
        allow_gpu_cpu_offload = $true
        allow_cpu_fallback = ($RuntimePreference -ne "gpu")
        wait_timeout_sec = $(if ($RuntimePreference -eq "wait") { [math]::Max(15, $WaitTimeoutSec) } else { 0 })
    }

    $acqRes = $null
    try {
        $acqRes = Invoke-CoreAcquireRequest -Url "$CoreUrl/v1/runtime/acquire" -Payload $reqPayload -TimeoutMs (([math]::Max(75, $WaitTimeoutSec + 65)) * 1000)
    } catch {
        if ($RuntimeProvider -eq "Auto" -and (Test-Path $RuntimeExe)) {
            Write-Host " [Core unreachable -> Standalone fallback]" -ForegroundColor Yellow
            $UseCore = $false
        } else {
            Write-Host " [FAILED]" -ForegroundColor Red
            throw "Failed contacting Jarvis Core at ${CoreUrl}: $_"
        }
    }

    if ($UseCore -and $acqRes -and $acqRes.status -eq 409) {
        $errCode = if ($acqRes.body -and $acqRes.body.code) { $acqRes.body.code } else { "conflict" }
        $errMsg = if ($acqRes.body -and $acqRes.body.error) { $acqRes.body.error } else { $acqRes.raw }
        Write-Host " [GPU BUSY: $errCode]" -ForegroundColor Yellow
        Write-Host "  $errMsg" -ForegroundColor DarkYellow

        $retryPref = ""
        if (-not $Prompt) {
            Write-Host "  Choose fallback: [C] Run on CPU + RAM (default) | [W] Wait ${WaitTimeoutSec}s for GPU | [S] Standalone | [Q] Cancel" -ForegroundColor Cyan
            $fbChoice = (Read-Host "  Selection [C/W/S/Q, Default: C]").Trim().ToUpperInvariant()
            if ($fbChoice -eq "Q") { throw "Cancelled by user ($errCode)." }
            elseif ($fbChoice -eq "W") { $retryPref = "wait" }
            elseif ($fbChoice -eq "S" -and (Test-Path $RuntimeExe)) { $UseCore = $false }
            else { $retryPref = "cpu_ram" }
        } else {
            $retryPref = "cpu_ram"
        }

        if ($UseCore -and $retryPref) {
            $reqPayload["runtime_preference"] = $retryPref
            $reqPayload["allow_cpu_fallback"] = $true
            $reqPayload["wait_timeout_sec"] = if ($retryPref -eq "wait") { [math]::Max(15, $WaitTimeoutSec) } else { 0 }
            $acqRes = Invoke-CoreAcquireRequest -Url "$CoreUrl/v1/runtime/acquire" -Payload $reqPayload -TimeoutMs (([math]::Max(75, $WaitTimeoutSec + 65)) * 1000)
        }
    }

    if ($UseCore) {
        if (-not $acqRes -or $acqRes.status -ne 200 -or -not $acqRes.body -or -not $acqRes.body.ok) {
            $errDetail = if ($acqRes -and $acqRes.body -and $acqRes.body.error) { $acqRes.body.error } elseif ($acqRes) { $acqRes.raw } else { "Unknown error" }
            if ($RuntimeProvider -eq "Auto" -and (Test-Path $RuntimeExe)) {
                Write-Host " [Core error -> Standalone fallback: $errDetail]" -ForegroundColor Yellow
                $UseCore = $false
            } else {
                Write-Host " [FAILED]" -ForegroundColor Red
                throw "Jarvis Core failed to acquire runtime: $errDetail"
            }
        } else {
            $CoreLease = $acqRes.body
            $UpstreamOllamaUrl = $CoreLease.endpoint_url
            $Port = [int]$CoreLease.port
            $ComputedCtx = [int]$CoreLease.num_ctx
            $ExecutionMode = if ($CoreLease.execution_mode) { [string]$CoreLease.execution_mode } else { "gpu" }
            $RuntimeTierReason = if ($CoreLease.runtime_tier_reason) { [string]$CoreLease.runtime_tier_reason } else { "" }
            $env:OLLAMA_HOST = "127.0.0.1:$Port"
            $env:OLLAMA_MODELS = $CoreLease.models_dir
            $env:NO_PROXY = "127.0.0.1,localhost"
            Write-Host " [LEASED $($CoreLease.lease_id) | mode=$ExecutionMode @ $UpstreamOllamaUrl, ctx=$ComputedCtx]" -ForegroundColor Green
            if ($RuntimeTierReason) {
                Write-Host "  Runtime tier: $RuntimeTierReason" -ForegroundColor DarkGray
            }
        }
    }
}

if (-not $UseCore) {
    $env:OLLAMA_MODELS = $ModelsDir
    $env:OLLAMA_HOST = "127.0.0.1:$Port"
    $env:OLLAMA_NO_CLOUD = "1"
    $env:OLLAMA_CONTEXT_LENGTH = "$ComputedCtx"
    $env:OLLAMA_KV_CACHE_TYPE = "q8_0"
    $env:OLLAMA_KEEP_ALIVE = "-1"
    $env:OLLAMA_MAX_LOADED_MODELS = "1"
    $env:OLLAMA_GPU_OVERHEAD = "0"
    $freeVramCheck = if ($HwInfo -and $HwInfo.PSObject.Properties["FreeVramGB"]) { [double]$HwInfo.FreeVramGB } else { $VramGB }

    if (-not ($HwInfo -and $HwInfo.NvidiaGpuFound) -or $VramGB -le 0 -or $RuntimePreference -eq "cpu_ram" -or $freeVramCheck -lt 1.4) {
        $ExecutionMode = "cpu_ram"
        $RuntimeTierReason = if (-not ($HwInfo -and $HwInfo.NvidiaGpuFound) -or $VramGB -le 0) { "No NVIDIA GPU detected; running on CPU + RAM" } else { "Free VRAM low (${freeVramCheck} GB); running on isolated CPU + RAM" }
        $env:CUDA_VISIBLE_DEVICES = "-1"
        $env:OLLAMA_LLM_LIBRARY = "cpu"
        $env:OLLAMA_VULKAN = "0"
        $env:OLLAMA_IGPU_ENABLE = "0"
        $env:OLLAMA_FLASH_ATTENTION = "1"
        $env:OLLAMA_NUM_PARALLEL = "1"
        $env:LLAMA_ARG_FIT_TARGET = "0"
    } elseif ($VramGB -ge 5.5 -and $freeVramCheck -ge 5.4 -and $SelectedModel.SizeGB -gt 0 -and $SelectedModel.SizeGB -le 6.0 -and $ComputedCtx -le 16384 -and $RuntimePreference -ne "gpu_cpu_offload") {
        $ExecutionMode = "gpu"
        $RuntimeTierReason = "Full GPU execution (${freeVramCheck} GB free VRAM)"
        $env:OLLAMA_FLASH_ATTENTION = "1"
        $env:OLLAMA_NUM_PARALLEL = if ($VramGB -ge 16) { "2" } else { "1" }
        $env:LLAMA_ARG_FIT = "off"
    } else {
        $ExecutionMode = "gpu_cpu_offload"
        $RuntimeTierReason = "Hybrid GPU + CPU offload (${freeVramCheck} GB free VRAM)"
        $env:OLLAMA_FLASH_ATTENTION = "1"
        $env:OLLAMA_NUM_PARALLEL = "1"
        $env:LLAMA_ARG_FIT_TARGET = "0"
    }

    Write-Host "`nStarting Ollama server on 127.0.0.1:$Port (mode=$ExecutionMode, num_ctx=$ComputedCtx, KV=q8_0)..." -NoNewline

    $PortConns = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
    if ($PortConns -and $ReuseWarmServices) {
        Write-Host " [REUSING WARM]" -ForegroundColor Green
    } else {
        if ($PortConns) {
            Write-Host " [RESTARTING FOR NEW CONTEXT]" -ForegroundColor Yellow
            & $StopScript -Port $Port -ProxyPort $ProxyPort -Quiet
            Start-Sleep -Seconds 1
        }

        try {
            $ServerProcess = Start-Process -FilePath $RuntimeExe `
                -ArgumentList "serve" `
                -WorkingDirectory $ProjectRoot `
                -RedirectStandardOutput $ServerOutLog `
                -RedirectStandardError $ServerErrLog `
                -WindowStyle Hidden `
                -PassThru

            $ServerStartedByUs = $true
            $ServerProcess.Id | Set-Content -Path $PidFile -Force
            Write-Host " [ONLINE, PID: $($ServerProcess.Id)]" -ForegroundColor Green
        } catch {
            Write-Host " [FAILED]" -ForegroundColor Red
            throw "Failed to start Ollama server: $_"
        }
    }

    # 7. Wait for Ollama Server Health Check
    Write-Host "Waiting for Ollama service..." -NoNewline
    $TimeoutSec = 60
    $ElapsedSec = 0
    $ServerReady = $false

    while ($ElapsedSec -lt $TimeoutSec) {
        try {
            $Resp = (Invoke-WebRequest -Uri "http://127.0.0.1:$Port/" -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop).Content
            if ($Resp -match "Ollama is running") {
                $ServerReady = $true
                break
            }
        } catch {}
        Start-Sleep -Seconds 1
        $ElapsedSec++
        Write-Host "." -NoNewline
    }

    if (-not $ServerReady) {
        Write-Host " [TIMEOUT]" -ForegroundColor Red
        if (Test-Path $ServerErrLog) {
            Write-Host "`nRecent server error logs:" -ForegroundColor Yellow
            Get-Content -Path $ServerErrLog -Tail 15 | ForEach-Object { Write-Host "  $_" -ForegroundColor Gray }
        }
        throw "Ollama server timed out on 127.0.0.1:$Port"
    }
    Write-Host " [READY]" -ForegroundColor Green

    # 8. Register Drop-in GGUF if Needed
    if ($SelectedModel.IsGguf) {
        Write-Host "Checking drop-in GGUF registration ($RunBaseTag)..." -NoNewline
        $existing = (& $RuntimeExe list 2>&1) -join " "
        if ($existing -notmatch [regex]::Escape($RunBaseTag)) {
            Write-Host " [IMPORTING]" -ForegroundColor Yellow
            $tempModelfile = Join-Path $LogsDir "Modelfile.$RunBaseTag.tmp"
            $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
            [System.IO.File]::WriteAllText($tempModelfile, "FROM `"$($SelectedModel.SourcePath.Replace('\', '/'))`"`n", $utf8NoBom)
            & $RuntimeExe create $RunBaseTag -f $tempModelfile
            Remove-Item -Path $tempModelfile -Force -ErrorAction SilentlyContinue
            Write-Host "GGUF registered successfully." -ForegroundColor Green
        } else {
            Write-Host " [READY]" -ForegroundColor Green
        }
    }
}

# 9. Launch Session (Chat vs Agent)
    if ($LaunchTarget -eq "Chat") {
        if (-not (Test-Path $RuntimeExe)) {
            throw "Ollama CLI binary not found for Chat mode at: $RuntimeExe"
        }
        $thinkModeStr = if ($SelectedModel.ThinkMode) { "Think=ON" } elseif (Test-SupportsDualThinkMode -Tag $RunBaseTag) { "Think=OFF (Fast)" } else { "Default" }
        Write-Host "`n================================================================" -ForegroundColor Cyan
        Write-Host " PLAIN CHAT CLI (NO HARNESS): $($SelectedModel.DisplayName) ($ComputedCtx ctx | $ExecutionMode | $thinkModeStr)" -ForegroundColor Green
        Write-Host "   /bye or Ctrl+C : Exit & stop portable server" -ForegroundColor DarkGray
        Write-Host "   /show info      : Inspect model details   | /? : Chat help" -ForegroundColor DarkGray
        Write-Host "================================================================`n" -ForegroundColor Cyan

        $chatArgs = @("run", $RunBaseTag)
        if ($SelectedModel.ThinkMode) {
            $chatArgs += "--think=true"
        } elseif (Test-SupportsDualThinkMode -Tag $RunBaseTag) {
            $chatArgs += "--think=false"
        }

        if ($Prompt) {
            $Prompt | & $RuntimeExe @chatArgs
            $OpenCodeExitCode = $LASTEXITCODE
        } else {
            & $RuntimeExe @chatArgs
            $OpenCodeExitCode = $LASTEXITCODE
        }
    } else {
        # Start or reuse Tool Call Proxy on ProxyPort -> UpstreamOllamaUrl
        if ($UseCore -and -not $ReuseWarmServices) {
            for ($cand = $ProxyPort; $cand -le 11449; $cand++) {
                if ($cand -eq 11440) { continue }
                if (-not (Get-NetTCPConnection -LocalPort $cand -State Listen -ErrorAction SilentlyContinue)) {
                    $ProxyPort = $cand
                    break
                }
            }
        }
        $EffectiveProxyLog = if (-not [string]::IsNullOrWhiteSpace($MemoryDirOverride)) { Join-Path $MemoryDir "proxy.log" } else { $ProxyLog }
        Write-Host "Starting OpenCode Tool Proxy on 127.0.0.1:$ProxyPort -> $UpstreamOllamaUrl (ctx=$ComputedCtx)..." -NoNewline
        $ProxyConns = Get-NetTCPConnection -LocalPort $ProxyPort -State Listen -ErrorAction SilentlyContinue
        if ($ProxyConns -and $ReuseWarmServices) {
            Write-Host " [REUSING WARM]" -ForegroundColor Green
        } else {
            $ProxyProcess = Start-Process -FilePath $ToolProxyExe `
                -ArgumentList "--port", "$ProxyPort", "--upstream", "$UpstreamOllamaUrl", "--ctx", "$ComputedCtx", "--log", "`"$EffectiveProxyLog`"" `
                -WorkingDirectory $ProjectRoot `
                -WindowStyle Hidden `
                -PassThru
            $ProxyProcessStarted = $ProxyProcess
            if (-not $UseCore) {
                $ProxyProcess.Id | Set-Content -Path $ProxyPidFile -Force
            }

            $proxyReady = $false
            for ($i = 0; $i -lt 15; $i++) {
                try {
                    $null = Invoke-WebRequest -Uri "http://127.0.0.1:$ProxyPort/" -UseBasicParsing -TimeoutSec 1 -ErrorAction Stop
                    $proxyReady = $true
                    break
                } catch {}
                Start-Sleep -Milliseconds 300
            }
            if (-not $proxyReady) {
                Write-Host " [FAILED]" -ForegroundColor Red
                throw "Tool proxy failed to listen on port $ProxyPort"
            }
            Write-Host " [READY, PID: $($ProxyProcess.Id)]" -ForegroundColor Green
        }

        # Dynamically update opencode.json with all discovered models and adaptive context/output limits
        $ModelsMap = [ordered]@{}
        foreach ($m in $AvailableModels) {
            $mCtx = (Get-AdaptiveContextLength -TotalRamGB $TotalRamGB -FreeRamGB $FreeRamGB -VramGB $VramGB -ModelSizeGB $m.SizeGB -ModelTagName $m.Tag -TargetMode "Agent").Ctx
            $mOut = if ($mCtx -ge 32768) { 8192 } elseif ($mCtx -ge 16384) { 4096 } else { 2048 }
            $ModelsMap[$m.Tag] = [ordered]@{
                name = "$($m.DisplayName) (Local)"
                limit = [ordered]@{
                    context = [int]$mCtx
                    output = [int]$mOut
                }
            }
        }
        if (-not $ModelsMap.Contains($SelectedModel.Tag)) {
            $selOut = if ($ComputedCtx -ge 32768) { 8192 } elseif ($ComputedCtx -ge 16384) { 4096 } else { 2048 }
            $ModelsMap[$SelectedModel.Tag] = [ordered]@{
                name = "$($SelectedModel.DisplayName) (Local)"
                limit = [ordered]@{
                    context = [int]$ComputedCtx
                    output = [int]$selOut
                }
            }
        }

        $OpenCodeConfigObj = [ordered]@{
            '$schema' = "https://opencode.ai/config.json"
            autoupdate = $false
            share = "disabled"
            instructions = @($ActiveWorkspacePath.Replace('\', '/'))
            disabled_providers = @("opencode")
            compaction = [ordered]@{
                auto = $true
                prune = $true
            }
            watcher = [ordered]@{
                ignore = @("node_modules/**", ".git/**", "dist/**", "build/**", ".venv/**", "venv/**", "__pycache__/**", "target/**", "*.log")
            }
            permission = [ordered]@{
                webfetch = "deny"
                websearch = "deny"
                execute = "deny"
                subagent = "deny"
                skill = "deny"
                "automation_*" = "deny"
                "opencode_*" = "deny"
                external_directory = [ordered]@{
                    "*" = "deny"
                    "$($MemoryDir.Replace('\', '/'))/**" = "allow"
                    "$($EffectiveOpenCodeConfigDir.Replace('\', '/'))/**" = "allow"
                }
                bash = [ordered]@{
                    "*" = "allow"
                    "*format *" = "deny"
                    "*diskpart*" = "deny"
                    "*bcdedit*" = "deny"
                    "*vssadmin*" = "deny"
                    "*reg delete*" = "deny"
                    "*schtasks*" = "deny"
                    "*shutdown*" = "deny"
                    "*rmdir /s*" = "deny"
                    "*rd /s*" = "deny"
                    "*rm -rf /*" = "deny"
                    "*rm -rf ~*" = "deny"
                    "*Remove-Item*-Recurse*" = "deny"
                }
            }
            provider = [ordered]@{
                ollama = [ordered]@{
                    npm = "@ai-sdk/openai-compatible"
                    name = "Ollama (Portable Local)"
                    options = [ordered]@{
                        baseURL = "http://127.0.0.1:$ProxyPort/v1"
                        apiKey = "ollama-local"
                    }
                    models = $ModelsMap
                }
            }
            model = "ollama/$($SelectedModel.Tag)"
        }

        $OpenCodeJsonPath = Join-Path $EffectiveOpenCodeConfigDir "opencode.json"
        $OpenCodeConfigObj | ConvertTo-Json -Depth 10 | Set-Content -Path $OpenCodeJsonPath -Encoding utf8

        # Scope OpenCode HOME/XDG dirs strictly inside Portable_Ollama\agent\ (or task memory dir in isolated Jarvis mode)
        $PortableHome = if (-not [string]::IsNullOrWhiteSpace($MemoryDirOverride)) { Join-Path $MemoryDir "opencode_home" } else { Join-Path $AgentRoot "home" }
        if (-not (Test-Path $PortableHome)) { New-Item -ItemType Directory -Path $PortableHome -Force | Out-Null }
        $env:HOME = $PortableHome
        $env:USERPROFILE = $PortableHome
        $env:XDG_CONFIG_HOME = if (-not [string]::IsNullOrWhiteSpace($MemoryDirOverride)) { $MemoryDir } else { Join-Path $AgentRoot "config" }
        $env:XDG_DATA_HOME = if (-not [string]::IsNullOrWhiteSpace($MemoryDirOverride)) { Join-Path $MemoryDir "xdg_data" } else { Join-Path $AgentRoot "data" }
        $env:XDG_CACHE_HOME = Join-Path $AgentRoot "cache"
        $env:XDG_STATE_HOME = if (-not [string]::IsNullOrWhiteSpace($MemoryDirOverride)) { Join-Path $MemoryDir "xdg_state" } else { Join-Path $AgentRoot "state" }
        $env:OPENCODE_CONFIG_DIR = $EffectiveOpenCodeConfigDir
        $env:OPENCODE_DISABLE_AUTOUPDATE = "1"
        $env:PORTABLE_MEMORY_DIR = $MemoryDir
        $env:PORTABLE_WORKDIR = $ResolvedTargetDir
        $QaDbPath = Join-Path $MemoryDir "qa.db"
        $env:PORTABLE_QA_DB = $QaDbPath
        $QaDbExe = Join-Path $AgentBinDir "qa-db.exe"
        if (Test-Path $QaDbExe) {
            try { $null = & $QaDbExe init --db $QaDbPath 2>$null } catch {}
        }
        $PortableTmpDir = if (-not [string]::IsNullOrWhiteSpace($TempDirOverride)) { $TempDirOverride } else { Join-Path $AgentRoot "tmp" }
        if (-not (Test-Path $PortableTmpDir)) { New-Item -ItemType Directory -Path $PortableTmpDir -Force | Out-Null }
        $OrigTemp = $env:TEMP
        $OrigTmp = $env:TMP
        $OrigPath = $env:PATH
        $env:TEMP = $PortableTmpDir
        $env:TMP = $PortableTmpDir
        $env:NO_PROXY = "127.0.0.1,localhost"
        $BrowserCandidates = @(
            "${env:ProgramFiles}\Google\Chrome\Application\chrome.exe",
            "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
            "${env:LOCALAPPDATA}\Google\Chrome\Application\chrome.exe",
            "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
            "${env:ProgramFiles}\Microsoft\Edge\Application\msedge.exe"
        )
        $DetectedBrowser = $BrowserCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
        if ($DetectedBrowser -and -not $env:AGENT_BROWSER_EXECUTABLE_PATH) {
            $env:AGENT_BROWSER_EXECUTABLE_PATH = $DetectedBrowser
        }
        $CacheBinDir = Join-Path $AgentRoot "cache\opencode\bin"
        $ExtraPaths = @()
        if (Test-Path $AgentBinDir) { $ExtraPaths += $AgentBinDir }
        if (Test-Path $CacheBinDir) { $ExtraPaths += $CacheBinDir }
        if ($ExtraPaths.Count -gt 0) { $env:PATH = ($ExtraPaths -join ";") + ";$OrigPath" }

        Write-Host "`n========================================================================" -ForegroundColor Cyan
        Write-Host " PORTABLE AGENTIC CODING WORKSTATION - QUICK REFERENCE" -ForegroundColor Green
        Write-Host "========================================================================" -ForegroundColor Cyan
        Write-Host " Active Model : ollama/$($SelectedModel.Tag) ($ComputedCtx ctx | mode=$ExecutionMode)" -ForegroundColor White
        Write-Host " Target Folder: $ResolvedTargetDir" -ForegroundColor White
        Write-Host " Memory Store : $MemoryDir" -ForegroundColor Gray
        Write-Host "                (PLAN.md | TASKS.md | NOTES.md persist across PCs)" -ForegroundColor DarkGray
        Write-Host ""
        Write-Host " MODES & SHORTCUTS:" -ForegroundColor Yellow
        Write-Host "   [Shift+Tab]     Toggle Build (edits/shell) <-> Plan (read-only)" -ForegroundColor White
        Write-Host "   [Ctrl+P]        Open OpenCode commands & session menu" -ForegroundColor White
        Write-Host "   Ctrl+C / /exit  Quit OpenCode & automatically stop Ollama + Proxy" -ForegroundColor White
        Write-Host ""
        Write-Host " CUSTOM WORKFLOW COMMANDS:" -ForegroundColor Yellow
        Write-Host "   /plan-task      Inspect codebase & write PLAN.md + TASKS.md first" -ForegroundColor Cyan
        Write-Host "   /debug          Reproduce error -> trace -> patch -> re-run tests" -ForegroundColor Cyan
        Write-Host "   /resume         Reload PLAN.md, TASKS.md & NOTES.md to continue" -ForegroundColor Cyan
        Write-Host "   /review         Audit code/diffs for bugs, edge cases & lints" -ForegroundColor Cyan
        Write-Host "   /checkpoint     Save progress & decisions before switching PCs" -ForegroundColor Cyan
        Write-Host "   /tdd-fullstack  Build full-stack app + API/DB/Browser tests + QA" -ForegroundColor Cyan
        Write-Host "   /qa             Run dev server + qa-api + browser errors QA loop" -ForegroundColor Cyan
        Write-Host "   /browse         Fast ARIA @eN browser interactions & log capture" -ForegroundColor Cyan
        Write-Host ""
        Write-Host " OPENCODE BUILT-INS & CAPABILITIES:" -ForegroundColor Yellow
        Write-Host "   /models   Switch model       /sessions  Browse/resume past chats" -ForegroundColor Gray
        Write-Host "   /compact  Compress context   /new       Start fresh thread" -ForegroundColor Gray
        Write-Host "   /help     Full CLI help      @filename  Focus on specific file" -ForegroundColor Gray
        Write-Host "   Tools:    read, write, edit, glob, grep, shell (offline mode)" -ForegroundColor DarkGray
        Write-Host "========================================================================`n" -ForegroundColor Cyan

        if ($Prompt) {
            Push-Location $ResolvedTargetDir
            try {
                "" | & $OpenCodeExe run --standalone --auto --thinking -m "ollama/$($SelectedModel.Tag)" $Prompt
                $OpenCodeExitCode = $LASTEXITCODE
            } finally {
                Pop-Location
            }
        } else {
            $OcArgs = @("--standalone")
            if ($ContinueSession) { $OcArgs += "--continue" }
            if ($Inline) {
                Push-Location $ResolvedTargetDir
                try {
                    & $OpenCodeExe @OcArgs
                    $OpenCodeExitCode = $LASTEXITCODE
                } finally {
                    Pop-Location
                }
            } else {
                $OcProc = Start-Process -FilePath $OpenCodeExe `
                    -ArgumentList $OcArgs `
                    -WorkingDirectory $ResolvedTargetDir `
                    -PassThru
                Write-Host "OpenCode launched in a separate terminal window (PID: $($OcProc.Id))." -ForegroundColor Green
                Write-Host "Keep this Launcher window open as your Quick Reference; Ollama & Tool Proxy will stop automatically when you close OpenCode." -ForegroundColor DarkGray
                $lastHb = [DateTime]::UtcNow
                while (-not $OcProc.HasExited) {
                    Start-Sleep -Seconds 2
                    if ($UseCore -and $CoreLease -and $CoreLease.lease_id -and ([DateTime]::UtcNow - $lastHb).TotalSeconds -ge 60) {
                        $lastHb = [DateTime]::UtcNow
                        try {
                            $hbBody = @{ lease_id = $CoreLease.lease_id; status = "active" } | ConvertTo-Json -Compress
                            $null = Invoke-RestMethod -Uri "$CoreUrl/v1/runtime/heartbeat" -Method Post -ContentType "application/json" -Body $hbBody -TimeoutSec 3 -ErrorAction SilentlyContinue
                        } catch {}
                    }
                }
                $OpenCodeExitCode = $OcProc.ExitCode
            }
        }
    }
} catch {
    $LastSessionError = "$_"
    Write-Host "`nError during session execution: $_" -ForegroundColor Red
    if ($OpenCodeExitCode -eq 0) { $OpenCodeExitCode = 1 }
} finally {
    $env:HOME = $OrigHome
    $env:USERPROFILE = $OrigUserProfile
    if ($null -ne $OrigTemp) { $env:TEMP = $OrigTemp }
    if ($null -ne $OrigTmp) { $env:TMP = $OrigTmp }
    if ($null -ne $OrigPath) { $env:PATH = $OrigPath }
    if ($KeepWarmOnExit) {
        Write-Host "`nKeeping warm services active (-KeepWarmOnExit)." -ForegroundColor DarkGray
        if ($UseCore -and $CoreLease -and $CoreLease.lease_id) {
            try {
                $relBody = @{ lease_id = $CoreLease.lease_id; unload = $false } | ConvertTo-Json -Compress
                $null = Invoke-RestMethod -Uri "$CoreUrl/v1/runtime/release" -Method Post -ContentType "application/json" -Body $relBody -TimeoutSec 10 -ErrorAction SilentlyContinue
            } catch {}
        }
    } else {
        if ($UseCore) {
            Write-Host "`nReleasing Jarvis Core runtime lease and stopping task tool proxy..." -ForegroundColor Yellow
            if ($ProxyProcessStarted -and -not $ProxyProcessStarted.HasExited) {
                try { Stop-Process -Id $ProxyProcessStarted.Id -Force -ErrorAction SilentlyContinue } catch {}
            }
            if ($CoreLease -and $CoreLease.lease_id) {
                try {
                    $relBody = @{ lease_id = $CoreLease.lease_id; unload = $true } | ConvertTo-Json -Compress
                    $null = Invoke-RestMethod -Uri "$CoreUrl/v1/runtime/release" -Method Post -ContentType "application/json" -Body $relBody -TimeoutSec 15 -ErrorAction SilentlyContinue
                } catch {}
            }
            Write-Host "Core lease released." -ForegroundColor Green
        } else {
            Write-Host "`n================================================================" -ForegroundColor Cyan
            Write-Host "Stopping portable Ollama services..." -ForegroundColor Yellow
            & $StopScript -Port $Port -ProxyPort $ProxyPort -Quiet
            Write-Host "All portable processes cleanly stopped." -ForegroundColor Green
            Write-Host "================================================================" -ForegroundColor Cyan
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($ResultMetaPath)) {
        try {
            $metaDir = Split-Path -Parent $ResultMetaPath
            if ($metaDir -and -not (Test-Path $metaDir)) { New-Item -ItemType Directory -Path $metaDir -Force | Out-Null }
            $metaObj = [ordered]@{
                task_id = $TaskId
                runtime_mode = $(if ($UseCore) { "core-leased" } else { "standalone" })
                execution_mode = $ExecutionMode
                runtime_tier_reason = $RuntimeTierReason
                core_url = $(if ($UseCore) { $CoreUrl } else { "" })
                core_lease_id = $(if ($CoreLease) { $CoreLease.lease_id } else { "" })
                leased_endpoint = $UpstreamOllamaUrl
                leased_port = $Port
                proxy_port = $ProxyPort
                model = $SelectedModel.Tag
                base_model = $RunBaseTag
                num_ctx = $ComputedCtx
                keep_warm = [bool]$KeepWarmOnExit
                workspace = $ResolvedTargetDir
                memory_dir = $MemoryDir
                exit_code = $OpenCodeExitCode
                error = $LastSessionError
                evicted_leases = $(if ($CoreLease -and $CoreLease.evicted_leases) { @($CoreLease.evicted_leases) } else { @() })
                hardware = $HwInfo
                started_utc = $LaunchStartUtc
                finished_utc = (Get-Date).ToUniversalTime().ToString("o")
            }
            $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
            [System.IO.File]::WriteAllText($ResultMetaPath, ($metaObj | ConvertTo-Json -Depth 6), $utf8NoBom)
        } catch {}
    }
}
if ($Prompt -or $OpenCodeExitCode -ne 0) { exit $OpenCodeExitCode }
