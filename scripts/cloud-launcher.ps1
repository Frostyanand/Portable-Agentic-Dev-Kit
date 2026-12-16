<#
.SYNOPSIS
    Unrestricted Cloud Agentic Workstation Launcher (OpenCode + Dual Router or Fixed API Key).
.DESCRIPTION
    Reads agent\config\api_config.json via scripts\api-config.ps1:
      - In "router" mode: connects to Jarvis Cloud Router Module (Built-in :11437 and/or FreeLLMAPI :3001),
        honoring -RouterEngine (builtin | freellmapi | auto) or Master preferences.
      - In "fixed_key" mode: runs completely standalone against a single configured API key & URL with zero external routers.
#>
[CmdletBinding()]
param (
    [string]$TargetDir = "",
    [string]$TierId = "",
    [int]$Port = 11437,
    [string]$RouterEngine = "",
    [string]$Prompt = "",
    [string]$MemoryDirOverride = "",
    [string]$TempDirOverride = "",
    [string]$ResultMetaPath = "",
    [string]$TaskId = "",
    [switch]$ContinueSession,
    [switch]$OpenGuiOnly,
    [switch]$KeepRouterOnExit
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$LogsDir = Join-Path $ProjectRoot "logs"
$AgentRoot = Join-Path $ProjectRoot "agent"
$AgentBinDir = Join-Path $AgentRoot "bin"
$OpenCodeExe = Join-Path $AgentBinDir "opencode.exe"
$McpExe = Join-Path $AgentBinDir "portable-mcp.exe"
$McpSrc = Join-Path $ScriptDir "src\PortableMcpServer.cs"

$LocalCommandsDir = Join-Path $AgentRoot "config\opencode\commands"
$CloudOpenCodeDir = Join-Path $AgentRoot "config\opencode_cloud"
$CloudCommandsDir = Join-Path $CloudOpenCodeDir "commands"
$WorkspaceMemoryRoot = Join-Path $AgentRoot "workspace_memory"
$DefaultWorkspaceDir = Join-Path $ProjectRoot "workspace"

foreach ($d in @($LogsDir, $AgentBinDir, $CloudOpenCodeDir, $CloudCommandsDir, $WorkspaceMemoryRoot, $DefaultWorkspaceDir)) {
    if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
}

. (Join-Path $ScriptDir "api-config.ps1")

function Ensure-CSharpBinary {
    param([string]$ExePath, [string]$SrcPath, [string]$Label)
    $needsBuild = (-not (Test-Path $ExePath))
    if (-not $needsBuild -and (Test-Path $SrcPath)) {
        if ((Get-Item $SrcPath).LastWriteTimeUtc -gt (Get-Item $ExePath).LastWriteTimeUtc) {
            $needsBuild = $true
        }
    }
    if ($needsBuild) {
        if (-not (Test-Path $SrcPath)) { throw "Missing C# source for ${Label}: $SrcPath" }
        $csc = @(
            "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
            "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
        if (-not $csc) { throw ".NET Framework 4.0 csc.exe not found." }
        Write-Host "Compiling $Label..." -NoNewline -ForegroundColor Yellow
        & $csc /nologo /target:exe "/out:$ExePath" /r:System.Web.Extensions.dll $SrcPath
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $ExePath)) {
            throw "Failed to compile $SrcPath (exit $LASTEXITCODE)"
        }
        Write-Host " [OK]" -ForegroundColor Green
    }
}

function Open-CloudConfigGui {
    param([string]$Url)
    $browserCandidates = @(
        "${env:ProgramFiles}\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
        "${env:LOCALAPPDATA}\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
        "${env:ProgramFiles}\Microsoft\Edge\Application\msedge.exe"
    )
    $browser = $browserCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($browser) {
        Start-Process -FilePath $browser -ArgumentList "--app=$Url" | Out-Null
    } else {
        Start-Process $Url | Out-Null
    }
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
    param([string]$RootDir, [string]$OutputFile)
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

    $count = 0
    foreach ($f in $allFiles) {
        if ($count -ge 80 -or $lines.Count -ge 120) {
            $lines.Add("- ... ($($allFiles.Count - $count) more file(s) omitted; use glob/grep to inspect)")
            break
        }
        $rel = $f.FullName.Substring($RootDir.Length).TrimStart('\', '/').Replace('\', '/')
        if ($codeExts -contains $f.Extension.ToLowerInvariant()) {
            $rxSyms = [System.Collections.Generic.List[string]]::new()
            try {
                foreach ($ln in (Get-Content -Path $f.FullName -TotalCount 200 -ErrorAction SilentlyContinue)) {
                    if ($ln -match '^\s*(?:export\s+)?(?:async\s+)?(?:function|def|class|func|fn|public\s+(?:class|static|async)|interface|type)\s+([A-Za-z_][A-Za-z0-9_\-]*)') {
                        $sym = $matches[0].Trim()
                        if ($sym.Length -gt 65) { $sym = $sym.Substring(0, 62) + "..." }
                        if ($rxSyms.Count -lt 8) { $rxSyms.Add($sym) }
                    }
                }
            } catch {}
            if ($rxSyms.Count -gt 0) { $lines.Add("- ``$rel``: $($rxSyms -join '; ')") }
            else { $lines.Add("- ``$rel``") }
        } else {
            $lines.Add("- ``$rel``")
        }
        $count++
    }
    $lines -join "`n" | Set-Content -Path $OutputFile -Encoding utf8
}

# 1. Ensure MCP & OpenCode CLI binaries
Ensure-CSharpBinary -ExePath $McpExe -SrcPath $McpSrc -Label "PortableMcpServer"

if (-not $OpenGuiOnly -and -not (Test-Path $OpenCodeExe)) {
    throw "Portable OpenCode CLI was not found at: $OpenCodeExe (run SETUP.bat first)."
}

# 2. Validate / Prompt API Configuration (agent\config\api_config.json)
$ApiCfg = Ensure-PortableApiConfig -KitRoot $ProjectRoot -RequireCloudConfig -NonInteractive:([bool]$Prompt)
$ApiCfgPath = Get-PortableApiConfigPath -KitRoot $ProjectRoot

if ($OpenGuiOnly) {
    if ($ApiCfg.mode -eq "fixed_key") {
        Write-Host "`nPortable Kit is currently in Fixed API Key mode (`agent\config\api_config.json`)." -ForegroundColor Yellow
        $reconf = (Read-Host "Reconfigure or switch to Router Mode? [y/N]").Trim().ToUpperInvariant()
        if ($reconf -eq "Y") {
            $ApiCfg = Prompt-ConfigurePortableApi -KitRoot $ProjectRoot -Cfg $ApiCfg
        } else {
            exit 0
        }
    }
    $rConnUi = Resolve-RouterConnectionDetails -KitRoot $ProjectRoot -Cfg $ApiCfg -RequestedEngine $RouterEngine
    if ($rConnUi.ModuleRoot) {
        $startBat = Join-Path $rConnUi.ModuleRoot "START.bat"
        if (Test-Path $startBat) { & $startBat | Out-Null }
    }
    Open-CloudConfigGui -Url "$($rConnUi.BuiltinUrl)/"
    Write-Host "Opened Built-in Router UI: $($rConnUi.BuiltinUrl)/" -ForegroundColor Cyan
    if ($rConnUi.FreeLlmApiUrl) {
        Write-Host "FreeLLMAPI Dashboard:    $($rConnUi.FreeLlmApiUrl)/" -ForegroundColor Cyan
    }
    exit 0
}

$OpenCodeExitCode = 0
$OrigHome = $env:HOME
$OrigUserProfile = $env:USERPROFILE
$OrigTemp = $env:TEMP
$OrigTmp = $env:TMP
$OrigPath = $env:PATH

try {
    $SelectedOpenCodeModel = ""
    $SelectedLabel = ""
    $ProvidersObj = [ordered]@{}
    $RouterBaseUrl = ""
    $RouterConn = $null

    if ($ApiCfg.mode -eq "fixed_key") {
        # ==================== STANDALONE FIXED KEY MODE ====================
        $fk = $ApiCfg.fixed_key
        $dialect = ([string]$fk.dialect).Trim().ToLowerInvariant()
        $npmPkg = switch ($dialect) {
            "anthropic" { "@ai-sdk/anthropic" }
            "gemini" { "@ai-sdk/google" }
            default { "@ai-sdk/openai-compatible" }
        }
        $fkModels = [ordered]@{}
        $fkModels[$fk.model] = [ordered]@{
            name = "$($fk.model) (Standalone Key)"
            limit = [ordered]@{
                context = $(if ($fk.context_limit) { [int]$fk.context_limit } else { 128000 })
                output = $(if ($fk.output_limit) { [int]$fk.output_limit } else { 16384 })
            }
        }
        $ProvidersObj["standalone-api"] = [ordered]@{
            npm = $npmPkg
            name = "Standalone Cloud API ($dialect)"
            options = [ordered]@{
                baseURL = ([string]$fk.base_url).TrimEnd('/')
                apiKey = [string]$fk.api_key
            }
            models = $fkModels
        }
        $SelectedOpenCodeModel = "standalone-api/$($fk.model)"
        $SelectedLabel = "Standalone Fixed Key ($dialect : $($fk.model))"
    } else {
        # ==================== DUAL ROUTER MODE (modules/cloud-router) ====================
        $RouterConn = Resolve-RouterConnectionDetails -KitRoot $ProjectRoot -Cfg $ApiCfg -RequestedEngine $RouterEngine
        $RouterBaseUrl = $RouterConn.BuiltinUrl
        $FreeBaseUrl = $RouterConn.FreeLlmApiUrl
        $FreeApiKey = $RouterConn.FreeLlmApiKey
        $ActiveEngine = $RouterConn.Engine

        $builtinAlive = $false
        try {
            $hc = Invoke-RestMethod -Uri "$RouterBaseUrl/health" -TimeoutSec 2 -ErrorAction Stop
            if ($hc -and $hc.ok) { $builtinAlive = $true }
        } catch {}

        $freeAlive = $false
        try {
            $fp = Invoke-RestMethod -Uri "$FreeBaseUrl/api/ping" -TimeoutSec 2 -ErrorAction Stop
            if ($fp) { $freeAlive = $true }
        } catch {}

        if ((-not $builtinAlive -or -not $freeAlive) -and $RouterConn.AutoStart) {
            $wokeViaCore = $false
            try {
                $coreEnsure = Invoke-RestMethod -Uri "http://127.0.0.1:11440/v1/services/cloud-router/ensure" -Method Post -Body "{}" -ContentType "application/json" -TimeoutSec 25 -ErrorAction Stop
                if ($coreEnsure -and $coreEnsure.ok) {
                    $wokeViaCore = $true
                    $RouterConn = Resolve-RouterConnectionDetails -KitRoot $ProjectRoot -Cfg $ApiCfg -RequestedEngine $RouterEngine
                    $RouterBaseUrl = $RouterConn.BuiltinUrl
                    $FreeApiKey = $RouterConn.FreeLlmApiKey
                    try { $hc = Invoke-RestMethod -Uri "$RouterBaseUrl/health" -TimeoutSec 2 -ErrorAction Stop; if ($hc -and $hc.ok) { $builtinAlive = $true } } catch {}
                    try { $fp = Invoke-RestMethod -Uri "$FreeBaseUrl/api/ping" -TimeoutSec 2 -ErrorAction Stop; if ($fp) { $freeAlive = $true } } catch {}
                }
            } catch {}
            if ((-not $wokeViaCore -or -not $builtinAlive) -and $RouterConn.ModuleRoot) {
                $modStart = Join-Path $RouterConn.ModuleRoot "START.bat"
                if (Test-Path $modStart) {
                    Write-Host "Starting Jarvis Cloud Router module..." -ForegroundColor Yellow
                    & $modStart
                    $RouterConn = Resolve-RouterConnectionDetails -KitRoot $ProjectRoot -Cfg $ApiCfg -RequestedEngine $RouterEngine
                    $RouterBaseUrl = $RouterConn.BuiltinUrl
                    $FreeApiKey = $RouterConn.FreeLlmApiKey
                    try { $hc = Invoke-RestMethod -Uri "$RouterBaseUrl/health" -TimeoutSec 2 -ErrorAction Stop; if ($hc -and $hc.ok) { $builtinAlive = $true } } catch {}
                    try { $fp = Invoke-RestMethod -Uri "$FreeBaseUrl/api/ping" -TimeoutSec 2 -ErrorAction Stop; if ($fp) { $freeAlive = $true } } catch {}
                }
            }
        }
        try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:11440/v1/services/cloud-router/touch" -Method Post -Body "{}" -ContentType "application/json" -TimeoutSec 1 -ErrorAction SilentlyContinue } catch {}

        if (-not $builtinAlive -and -not $freeAlive) {
            throw "Neither Built-in Router ($RouterBaseUrl) nor FreeLLMAPI ($FreeBaseUrl) is reachable. Run modules\cloud-router\START.bat or switch api_config.json to fixed_key."
        }

        $cfg = $null
        $enabledTiers = @()
        if ($builtinAlive) {
            try {
                $cfgResp = Invoke-RestMethod -Uri "$RouterBaseUrl/api/config" -TimeoutSec 5 -ErrorAction Stop
                $cfg = $cfgResp.config
                $disabledKeyIds = @{}
                if ($cfg.keys) {
                    foreach ($k in $cfg.keys) {
                        if ($k.PSObject.Properties['enabled'] -and ($k.enabled -eq $false)) {
                            $disabledKeyIds[[string]$k.id] = $true
                        }
                    }
                }
                $enabledTiers = @($cfg.tiers | Where-Object {
                    $_.enabled -and $_.model -and $_.base_url -and ($_.model_type -ne "audio") -and ($_.model_type -ne "embeddings") -and ($_.model_type -ne "rerank") -and ($_.model_type -ne "video") -and (-not ($_.key_id -and $disabledKeyIds.ContainsKey([string]$_.key_id)))
                })
            } catch {}
        }

        if ($builtinAlive) {
            $ModelsMap = [ordered]@{}
            $topCtx = if ($enabledTiers.Count -gt 0) { [int]$enabledTiers[0].context_limit } else { 128000 }
            $topOut = if ($enabledTiers.Count -gt 0) { [int]$enabledTiers[0].output_limit } else { 16384 }
            if ($cfg -and $cfg.routing_lists) {
                foreach ($rl in $cfg.routing_lists) {
                    if ($rl.kind -in @("chat", "coding", "custom")) {
                        $ModelsMap["route/$($rl.slug)"] = [ordered]@{
                            name = "Route: $($rl.name)"
                            limit = [ordered]@{ context = $topCtx; output = $topOut }
                        }
                    }
                }
            }
            if (-not $ModelsMap.Contains("route/coding")) {
                $ModelsMap["route/coding"] = [ordered]@{ name = "Route: Coding"; limit = [ordered]@{ context = $topCtx; output = $topOut } }
            }
            $ModelsMap["auto/waterfall"] = [ordered]@{
                name = "Auto Routing (All Enabled Chat/Coding Tiers)"
                limit = [ordered]@{ context = $topCtx; output = $topOut }
            }
            foreach ($t in $enabledTiers) {
                $kl = if ($t.key_label) { $t.key_label } else { $t.provider }
                $ModelsMap["tier/$($t.id)"] = [ordered]@{
                    name = "$($t.model) via $kl [$($t.dialect)]"
                    limit = [ordered]@{ context = [int]$t.context_limit; output = [int]$t.output_limit }
                }
            }
            $crOpts = [ordered]@{
                baseURL = "$RouterBaseUrl/v1"
                apiKey = "cloud-router-local"
            }
            if ($ActiveEngine -eq "freellmapi" -or $ActiveEngine -eq "auto") {
                $crOpts["headers"] = [ordered]@{ "X-Router-Engine" = $ActiveEngine }
            }
            $ProvidersObj["cloud-router"] = [ordered]@{
                npm = "@ai-sdk/openai-compatible"
                name = "Built-in Cloud Router"
                options = $crOpts
                models = $ModelsMap
            }
        }

        if ($freeAlive -and -not [string]::IsNullOrWhiteSpace($FreeApiKey)) {
            $flModels = [ordered]@{
                "auto" = [ordered]@{ name = "FreeLLMAPI Auto (Active Strategy)"; limit = [ordered]@{ context = 128000; output = 16384 } }
                "auto:smart" = [ordered]@{ name = "FreeLLMAPI Smartest"; limit = [ordered]@{ context = 128000; output = 16384 } }
                "auto:fast" = [ordered]@{ name = "FreeLLMAPI Fastest"; limit = [ordered]@{ context = 128000; output = 16384 } }
                "auto:reliable" = [ordered]@{ name = "FreeLLMAPI Most Reliable"; limit = [ordered]@{ context = 128000; output = 16384 } }
                "fusion" = [ordered]@{ name = "FreeLLMAPI Multi-Model Fusion"; limit = [ordered]@{ context = 128000; output = 16384 } }
            }
            $ProvidersObj["freellmapi"] = [ordered]@{
                npm = "@ai-sdk/openai-compatible"
                name = "FreeLLMAPI Gateway"
                options = [ordered]@{
                    baseURL = "$FreeBaseUrl/v1"
                    apiKey = $FreeApiKey
                }
                models = $flModels
            }
        }

        # Pick default OpenCode model respecting -RouterEngine / Master preference / interactive selection
        if (-not [string]::IsNullOrWhiteSpace($TierId)) {
            if ($TierId.StartsWith("freellmapi/", [System.StringComparison]::OrdinalIgnoreCase)) {
                $SelectedOpenCodeModel = $TierId
                $SelectedLabel = "FreeLLMAPI: $TierId"
            } elseif ($TierId.StartsWith("route/", [System.StringComparison]::OrdinalIgnoreCase)) {
                $SelectedOpenCodeModel = "cloud-router/$TierId"
                $SelectedLabel = "Route List: $TierId (engine=$ActiveEngine)"
            } elseif ($TierId -eq "auto/waterfall" -or $TierId -eq "waterfall") {
                $SelectedOpenCodeModel = "cloud-router/auto/waterfall"
                $SelectedLabel = "Auto Waterfall"
            } else {
                $match = $enabledTiers | Where-Object { $_.id -eq $TierId -or $_.name -eq $TierId -or $_.model -eq $TierId } | Select-Object -First 1
                if ($match) {
                    $SelectedOpenCodeModel = "cloud-router/tier/$($match.id)"
                    $SelectedLabel = "Pinned: $($match.name) ($($match.model))"
                } else {
                    $SelectedOpenCodeModel = "cloud-router/route/coding"
                    $SelectedLabel = "Smart Coding Route (engine=$ActiveEngine)"
                }
            }
        } elseif ($Prompt) {
            if ($ActiveEngine -eq "freellmapi" -and $ProvidersObj.Contains("freellmapi") -and -not $builtinAlive) {
                $SelectedOpenCodeModel = "freellmapi/auto"
                $SelectedLabel = "FreeLLMAPI Auto (Direct)"
            } elseif ($ProvidersObj.Contains("cloud-router")) {
                $SelectedOpenCodeModel = "cloud-router/route/coding"
                $SelectedLabel = "Built-in Router ($RouterBaseUrl, engine=$ActiveEngine)"
            } else {
                $SelectedOpenCodeModel = "freellmapi/auto"
                $SelectedLabel = "FreeLLMAPI Auto"
            }
        } else {
            Write-Host "`n================================================================" -ForegroundColor Cyan
            Write-Host "      CLOUD AGENTIC WORKSTATION - ROUTER & ENGINE MENU" -ForegroundColor Cyan
            Write-Host "================================================================" -ForegroundColor Cyan
            if ($ProvidersObj.Contains("cloud-router")) {
                Write-Host "  [0] Built-in Smart Coding Route ($RouterBaseUrl, engine=$ActiveEngine)" -ForegroundColor Green
            }
            if ($ProvidersObj.Contains("freellmapi")) {
                Write-Host "  [F] FreeLLMAPI Gateway ($FreeBaseUrl -> auto:smart)" -ForegroundColor Cyan
            }
            Write-Host "  [G] Open Router GUI Dashboard" -ForegroundColor DarkGray
            $sel = (Read-Host "`nSelect [0=Built-in (default), F=FreeLLMAPI, G=Open GUI]").Trim().ToUpperInvariant()
            if ($sel -eq "G") {
                Open-CloudConfigGui -Url "$RouterBaseUrl/"
            }
            if ($sel -eq "F" -and $ProvidersObj.Contains("freellmapi")) {
                $SelectedOpenCodeModel = "freellmapi/auto"
                $SelectedLabel = "FreeLLMAPI Gateway ($FreeBaseUrl)"
            } elseif ($ProvidersObj.Contains("cloud-router")) {
                $SelectedOpenCodeModel = "cloud-router/route/coding"
                $SelectedLabel = "Built-in Cloud Router ($RouterBaseUrl, engine=$ActiveEngine)"
            } else {
                $SelectedOpenCodeModel = "freellmapi/auto"
                $SelectedLabel = "FreeLLMAPI Gateway ($FreeBaseUrl)"
            }
        }

        $env:PORTABLE_CLOUD_ROUTER_URL = $RouterBaseUrl
        $env:FREELLMAPI_URL = $FreeBaseUrl
        if ($FreeApiKey) { $env:FREELLMAPI_API_KEY = $FreeApiKey }
        $env:PORTABLE_ROUTER_ENGINE = $ActiveEngine
    }

    # 3. Resolve Target Workspace & Persistent Memory
    $ResolvedTargetDir = $DefaultWorkspaceDir
    if ([string]::IsNullOrWhiteSpace($TargetDir) -and -not $Prompt) {
        Write-Host "`n----------------------------------------------------------------" -ForegroundColor DarkGray
        Write-Host "Enter or drag-and-drop the target codebase folder path." -ForegroundColor White
        $enteredPath = Read-Host "Target folder [Enter for default: $DefaultWorkspaceDir]"
        if (-not [string]::IsNullOrWhiteSpace($enteredPath)) {
            $TargetDir = $enteredPath.Trim().Trim('"', "'")
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($TargetDir)) {
        if (-not (Test-Path $TargetDir -PathType Container)) {
            throw "Target directory does not exist: $TargetDir"
        }
        $ResolvedTargetDir = (Resolve-Path $TargetDir).Path
    } else {
        $ResolvedTargetDir = (Resolve-Path $DefaultWorkspaceDir).Path
    }

    if (-not $ContinueSession -and -not $Prompt) {
        Write-Host "`nSession Mode:" -ForegroundColor White
        Write-Host "  [1] Start fresh session" -ForegroundColor Gray
        Write-Host "  [2] Continue last OpenCode conversation (-c)" -ForegroundColor Gray
        $sessChoice = Read-Host "Select [1-2, Default: 1]"
        if ($sessChoice.Trim() -eq "2") { $ContinueSession = $true }
    }

    $ProjectSlug = Get-ProjectSlug -PathStr $ResolvedTargetDir
    $MemoryDir = if (-not [string]::IsNullOrWhiteSpace($MemoryDirOverride)) { $MemoryDirOverride } else { Join-Path $WorkspaceMemoryRoot $ProjectSlug }
    if (-not (Test-Path $MemoryDir)) { New-Item -ItemType Directory -Path $MemoryDir -Force | Out-Null }

    $PlanFile = Join-Path $MemoryDir "PLAN.md"
    $TasksFile = Join-Path $MemoryDir "TASKS.md"
    $NotesFile = Join-Path $MemoryDir "NOTES.md"
    $RepoMapFile = Join-Path $MemoryDir "REPO_MAP.md"

    if (-not (Test-Path $PlanFile)) { "# Project Plan ($ProjectSlug)`n`nTarget Directory: ``$ResolvedTargetDir```n" | Set-Content -Path $PlanFile -Encoding utf8 }
    if (-not (Test-Path $TasksFile)) { "# Task Checklist ($ProjectSlug)`n`n- [ ] Define tasks`n" | Set-Content -Path $TasksFile -Encoding utf8 }
    if (-not (Test-Path $NotesFile)) { "# Engineering Notes ($ProjectSlug)`n" | Set-Content -Path $NotesFile -Encoding utf8 }
    Write-PortableRepoMap -RootDir $ResolvedTargetDir -OutputFile $RepoMapFile

    if (Test-Path $LocalCommandsDir) {
        Copy-Item -Path "$LocalCommandsDir\*.md" -Destination $CloudCommandsDir -Force -ErrorAction SilentlyContinue
    }

    $ActiveWorkspacePath = Join-Path $CloudOpenCodeDir "ACTIVE_WORKSPACE.md"
    $CloudAgentsMdPath = Join-Path $CloudOpenCodeDir "AGENTS.md"
    @"
# Active Cloud Workspace Context

- **Target Project Directory (``PORTABLE_WORKDIR``):** ``$ResolvedTargetDir``
- **Persistent Memory Directory (``PORTABLE_MEMORY_DIR``):** ``$MemoryDir``
  - Repo map: ``$RepoMapFile``
  - Plan: ``$PlanFile``
  - Tasks: ``$TasksFile``
  - Notes: ``$NotesFile``
- **API Mode:** ``$($ApiCfg.mode)`` | **Model:** ``$SelectedOpenCodeModel``
"@ | Set-Content -Path $ActiveWorkspacePath -Encoding utf8

    # 4. Build Unrestricted Cloud opencode.json
    $McpServers = [ordered]@{
        "portable-kit" = [ordered]@{
            type = "local"
            command = @($McpExe, "--kit-root", $ProjectRoot, "--workspace", $ResolvedTargetDir)
        }
    }
    if ($RouterConn -and $RouterConn.ModuleRoot) {
        $extMcpBat = Join-Path $RouterConn.ModuleRoot "MCP_SERVER.bat"
        if (Test-Path $extMcpBat) {
            $McpServers["cloud-router"] = [ordered]@{
                type = "local"
                command = @($extMcpBat)
            }
        }
    }

    $instrList = @($ActiveWorkspacePath.Replace('\', '/'))
    if (Test-Path $CloudAgentsMdPath) { $instrList += $CloudAgentsMdPath.Replace('\', '/') }

    $OpenCodeConfigObj = [ordered]@{
        '$schema' = "https://opencode.ai/config.json"
        autoupdate = $false
        share = "disabled"
        instructions = $instrList
        compaction = [ordered]@{ auto = $true; prune = $true }
        watcher = [ordered]@{
            ignore = @("node_modules/**", ".git/**", "dist/**", "build/**", ".venv/**", "venv/**", "__pycache__/**", "target/**", "*.log")
        }
        permission = [ordered]@{
            webfetch = "allow"; websearch = "allow"; execute = "allow"; subagent = "allow"
            skill = "allow"; browser = "allow"; external_directory = "allow"
            bash = [ordered]@{
                "*" = "allow"; "*format *" = "deny"; "*diskpart*" = "deny"; "*bcdedit*" = "deny"
                "*vssadmin*" = "deny"; "*reg delete*" = "deny"; "*shutdown*" = "deny"
                "*rm -rf /*" = "deny"; "*rm -rf ~*" = "deny"; "*rmdir /s C:\\*" = "deny"; "*rd /s C:\\*" = "deny"
            }
        }
        mcp = [ordered]@{ servers = $McpServers }
        provider = $ProvidersObj
        model = $SelectedOpenCodeModel
    }

    $OpenCodeJsonPath = Join-Path $CloudOpenCodeDir "opencode.json"
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($OpenCodeJsonPath, ($OpenCodeConfigObj | ConvertTo-Json -Depth 12), $utf8NoBom)

    # 5. Isolate OpenCode Runtime Paths & Environment
    $PortableHome = Join-Path $AgentRoot "home"
    $PortableTmpDir = if (-not [string]::IsNullOrWhiteSpace($TempDirOverride)) { $TempDirOverride } else { Join-Path $AgentRoot "tmp" }
    $CacheBinDir = Join-Path $AgentRoot "cache\opencode\bin"
    foreach ($d in @($PortableHome, $PortableTmpDir)) {
        if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }

    if (-not [string]::IsNullOrWhiteSpace($ResultMetaPath)) {
        $metaDirParent = Split-Path -Parent $ResultMetaPath
        if ($metaDirParent -and -not (Test-Path $metaDirParent)) { New-Item -ItemType Directory -Path $metaDirParent -Force | Out-Null }
        $cloudMeta = [ordered]@{
            ok = $true
            task_id = $TaskId
            backend = "cloud"
            runtime_mode = $(if ($ApiCfg.mode -eq "fixed_key") { "cloud-fixed-key" } else { "cloud-router" })
            router_engine = $(if ($ApiCfg.mode -eq "fixed_key") { "fixed_key" } else { $ActiveEngine })
            selected_model = $SelectedOpenCodeModel
            router_url = $RouterBaseUrl
            freellmapi_url = $FreeBaseUrl
            workspace = $ResolvedTargetDir
            memory_dir = $MemoryDir
        }
        [System.IO.File]::WriteAllText($ResultMetaPath, ($cloudMeta | ConvertTo-Json -Depth 6), $utf8NoBom)
    }

    $env:HOME = $PortableHome
    $env:USERPROFILE = $PortableHome
    $env:XDG_CONFIG_HOME = Join-Path $AgentRoot "config"
    $env:XDG_DATA_HOME = Join-Path $AgentRoot "data"
    $env:XDG_CACHE_HOME = Join-Path $AgentRoot "cache"
    $env:XDG_STATE_HOME = Join-Path $AgentRoot "state"
    $env:OPENCODE_CONFIG_DIR = $CloudOpenCodeDir
    $env:OPENCODE_DISABLE_AUTOUPDATE = "1"
    $env:PORTABLE_API_CONFIG_PATH = $ApiCfgPath
    $env:PORTABLE_WORKDIR = $ResolvedTargetDir
    $env:PORTABLE_MEMORY_DIR = $MemoryDir
    $QaDbPath = Join-Path $MemoryDir "qa.db"
    $env:PORTABLE_QA_DB = $QaDbPath
    $QaDbExe = Join-Path $AgentBinDir "qa-db.exe"
    if (Test-Path $QaDbExe) {
        try { $null = & $QaDbExe init --db $QaDbPath 2>$null } catch {}
    }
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

    $ExtraPaths = @()
    if (Test-Path $AgentBinDir) { $ExtraPaths += $AgentBinDir }
    if (Test-Path $CacheBinDir) { $ExtraPaths += $CacheBinDir }
    if ($ExtraPaths.Count -gt 0) { $env:PATH = ($ExtraPaths -join ";") + ";$OrigPath" }

    Write-Host "`n========================================================================" -ForegroundColor Cyan
    Write-Host " CLOUD AGENTIC CODING WORKSTATION (UNRESTRICTED OPENCODE)               " -ForegroundColor Green
    Write-Host "========================================================================" -ForegroundColor Cyan
    Write-Host " Routing Mode  : $SelectedLabel" -ForegroundColor White
    if ($RouterBaseUrl) { Write-Host " Built-in GUI  : $RouterBaseUrl/" -ForegroundColor Cyan }
    if ($FreeBaseUrl) { Write-Host " FreeLLMAPI    : $FreeBaseUrl/" -ForegroundColor Cyan }
    Write-Host " Target Folder : $ResolvedTargetDir" -ForegroundColor White
    Write-Host " Memory Store  : $MemoryDir" -ForegroundColor Gray
    Write-Host "========================================================================`n" -ForegroundColor Cyan

    if ($Prompt) {
        Push-Location $ResolvedTargetDir
        try {
            "" | & $OpenCodeExe run --standalone --auto --thinking -m $SelectedOpenCodeModel $Prompt
            $OpenCodeExitCode = $LASTEXITCODE
        } finally {
            Pop-Location
        }
    } else {
        $OcArgs = @("--standalone")
        if ($ContinueSession) { $OcArgs += "--continue" }
        $OcProc = Start-Process -FilePath $OpenCodeExe -ArgumentList $OcArgs -WorkingDirectory $ResolvedTargetDir -PassThru
        Write-Host "OpenCode launched (PID: $($OcProc.Id)). Use /models inside OpenCode to switch between cloud-router and freellmapi." -ForegroundColor Green
        $OcProc.WaitForExit()
        $OpenCodeExitCode = $OcProc.ExitCode
    }
}
finally {
    $env:HOME = $OrigHome
    $env:USERPROFILE = $OrigUserProfile
    if ($null -ne $OrigTemp) { $env:TEMP = $OrigTemp }
    if ($null -ne $OrigTmp) { $env:TMP = $OrigTmp }
    if ($null -ne $OrigPath) { $env:PATH = $OrigPath }
}

if ($Prompt -or $OpenCodeExitCode -ne 0) { exit $OpenCodeExitCode }
