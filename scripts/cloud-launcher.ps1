<#
.SYNOPSIS
    Unrestricted Cloud Agentic Workstation Launcher (OpenCode + Cloud Waterfall Router + Full MCP/Web/Browser/QA).
.DESCRIPTION
    Starts/reuses the local CloudRouterProxy (http://127.0.0.1:11437) which provides:
      1. A Single-Page Web Configuration GUI for all Cloud API dialects (OpenAI, Anthropic, Gemini, Azure, OpenRouter, etc.)
      2. An ordered Top-to-Bottom Waterfall Fallback Router with per-tier cooldowns and live failover
      3. An unrestricted OpenCode CLI environment with subagents, skills, deep web search, browser automation, and QA tools.
#>
[CmdletBinding()]
param (
    [string]$TargetDir = "",
    [string]$TierId = "",
    [int]$Port = 11437,
    [string]$Prompt = "",
    [switch]$ContinueSession,
    [switch]$OpenGuiOnly,
    [switch]$KeepRouterOnExit
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$LogsDir = Join-Path $ProjectRoot "logs"
$RouterPidFile = Join-Path $LogsDir "cloud_router.pid"
$RouterLog = Join-Path $LogsDir "cloud_router.log"

$AgentRoot = Join-Path $ProjectRoot "agent"
$AgentBinDir = Join-Path $AgentRoot "bin"
$OpenCodeExe = Join-Path $AgentBinDir "opencode.exe"
$CloudRouterExe = Join-Path $AgentBinDir "cloud-router.exe"
$CloudRouterSrc = Join-Path $ScriptDir "src\CloudRouterProxy.cs"
$McpExe = Join-Path $AgentBinDir "portable-mcp.exe"
$McpSrc = Join-Path $ScriptDir "src\PortableMcpServer.cs"
$UiHtmlPath = Join-Path $ScriptDir "ui\cloud-config.html"

$CloudConfigFile = Join-Path $AgentRoot "config\cloud_tiers.json"
$LocalCommandsDir = Join-Path $AgentRoot "config\opencode\commands"
$CloudOpenCodeDir = Join-Path $AgentRoot "config\opencode_cloud"
$CloudCommandsDir = Join-Path $CloudOpenCodeDir "commands"
$WorkspaceMemoryRoot = Join-Path $AgentRoot "workspace_memory"
$DefaultWorkspaceDir = Join-Path $ProjectRoot "workspace"

foreach ($d in @($LogsDir, $AgentBinDir, $CloudOpenCodeDir, $CloudCommandsDir, $WorkspaceMemoryRoot, $DefaultWorkspaceDir)) {
    if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
}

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

# 1. Ensure C# binaries & OpenCode CLI
Ensure-CSharpBinary -ExePath $CloudRouterExe -SrcPath $CloudRouterSrc -Label "CloudRouterProxy"
Ensure-CSharpBinary -ExePath $McpExe -SrcPath $McpSrc -Label "PortableMcpServer"

if (-not $OpenGuiOnly -and -not (Test-Path $OpenCodeExe)) {
    throw "Portable OpenCode CLI was not found at: $OpenCodeExe (run SETUP.bat first)."
}

# 2. Start or reuse CloudRouterProxy
$RouterBaseUrl = "http://127.0.0.1:$Port"
$RouterStartedByUs = $false
$RouterProc = $null
$routerAlive = $false
try {
    $hc = Invoke-RestMethod -Uri "$RouterBaseUrl/health" -TimeoutSec 1 -ErrorAction Stop
    if ($hc -and $hc.ok) { $routerAlive = $true }
} catch {}

if (-not $routerAlive) {
    Write-Host "Starting Cloud Waterfall Router on $RouterBaseUrl..." -NoNewline -ForegroundColor Yellow
    $RouterProc = Start-Process -FilePath $CloudRouterExe `
        -ArgumentList "--port", "$Port", "--config", "`"$CloudConfigFile`"", "--ui", "`"$UiHtmlPath`"", "--log", "`"$RouterLog`"" `
        -WorkingDirectory $ProjectRoot `
        -WindowStyle Hidden `
        -PassThru
    $RouterStartedByUs = $true
    $RouterProc.Id | Set-Content -Path $RouterPidFile -Force

    for ($i = 0; $i -lt 20; $i++) {
        try {
            $hc = Invoke-RestMethod -Uri "$RouterBaseUrl/health" -TimeoutSec 1 -ErrorAction Stop
            if ($hc -and $hc.ok) { $routerAlive = $true; break }
        } catch {}
        Start-Sleep -Milliseconds 250
    }
    if (-not $routerAlive) { throw "CloudRouterProxy failed to listen on $RouterBaseUrl" }
    Write-Host " [READY, PID: $($RouterProc.Id)]" -ForegroundColor Green
} else {
    Write-Host "Connected to running Cloud Waterfall Router at $RouterBaseUrl" -ForegroundColor Green
}

if ($OpenGuiOnly) {
    Write-Host "Opening Cloud API & Waterfall Config GUI at $RouterBaseUrl/ ..." -ForegroundColor Cyan
    Open-CloudConfigGui -Url "$RouterBaseUrl/"
    Write-Host "Router stays active in background (run STOP.bat to stop it later)." -ForegroundColor DarkGray
    exit 0
}

$OpenCodeExitCode = 0
$OrigHome = $env:HOME
$OrigUserProfile = $env:USERPROFILE
$OrigTemp = $env:TEMP
$OrigTmp = $env:TMP
$OrigPath = $env:PATH

try {
    # 3. Load configured cloud tiers (open GUI if none configured yet)
    $cfgResp = Invoke-RestMethod -Uri "$RouterBaseUrl/api/config" -TimeoutSec 5
    $cfg = $cfgResp.config
    $enabledTiers = @($cfg.tiers | Where-Object { $_.enabled -and $_.model -and $_.base_url })

    if ($enabledTiers.Count -eq 0 -and -not $Prompt) {
        Write-Host "`nNo enabled Cloud API tiers found yet. Opening Configuration GUI..." -ForegroundColor Yellow
        Open-CloudConfigGui -Url "$RouterBaseUrl/"
        while ($enabledTiers.Count -eq 0) {
            Read-Host "`nAdd & save at least one Cloud API tier in the GUI, then press Enter to continue"
            $cfgResp = Invoke-RestMethod -Uri "$RouterBaseUrl/api/config" -TimeoutSec 5
            $cfg = $cfgResp.config
            $enabledTiers = @($cfg.tiers | Where-Object { $_.enabled -and $_.model -and $_.base_url })
            if ($enabledTiers.Count -eq 0) {
                Write-Host "Still no enabled tiers saved in $CloudConfigFile." -ForegroundColor Red
            }
        }
    }
    if ($enabledTiers.Count -eq 0) {
        throw "No enabled cloud API tiers configured in $CloudConfigFile."
    }

    # 4. Session Routing Selection (Waterfall vs Pinned Tier)
    $SelectedOpenCodeModel = "cloud-router/auto/waterfall"
    $SelectedLabel = "Auto Waterfall (Top -> Bottom across $($enabledTiers.Count) tier(s))"

    if (-not [string]::IsNullOrWhiteSpace($TierId)) {
        if ($TierId -ne "auto/waterfall" -and $TierId -ne "waterfall") {
            $match = $enabledTiers | Where-Object { $_.id -eq $TierId -or $_.name -eq $TierId -or $_.model -eq $TierId } | Select-Object -First 1
            if (-not $match) { throw "Specified TierId '$TierId' was not found among enabled tiers." }
            $SelectedOpenCodeModel = "cloud-router/tier/$($match.id)"
            $SelectedLabel = "Pinned: $($match.name) ($($match.model))"
        }
    } elseif (-not $Prompt) {
        $chosen = $false
        while (-not $chosen) {
            $cfgResp = Invoke-RestMethod -Uri "$RouterBaseUrl/api/config" -TimeoutSec 5
            $cfg = $cfgResp.config
            $enabledTiers = @($cfg.tiers | Where-Object { $_.enabled -and $_.model -and $_.base_url })

            Write-Host "`n================================================================" -ForegroundColor Cyan
            Write-Host "         CLOUD AGENTIC WORKSTATION - TIER & FALLBACK MENU       " -ForegroundColor Cyan
            Write-Host "================================================================" -ForegroundColor Cyan
            Write-Host "  [0] Auto Waterfall (Top -> Bottom across all $($enabledTiers.Count) enabled tier(s))" -ForegroundColor Green
            Write-Host "----------------------------------------------------------------" -ForegroundColor DarkGray
            for ($i = 0; $i -lt $enabledTiers.Count; $i++) {
                $t = $enabledTiers[$i]
                $num = $i + 1
                $ctxK = [math]::Round(([int]$t.context_limit) / 1000)
                $kl = if ($t.key_label) { $t.key_label } else { $t.provider }
                Write-Host ("  [{0}] {1} via {2}  [{3} | {4}K ctx]" -f $num, $t.model, $kl, $t.dialect, $ctxK) -ForegroundColor White
            }
            Write-Host "----------------------------------------------------------------" -ForegroundColor DarkGray
            Write-Host "  [G] Open Single-Page Config GUI (Add/Edit/Reorder/Test Keys)" -ForegroundColor Cyan
            Write-Host "----------------------------------------------------------------" -ForegroundColor DarkGray

            $defChoice = if ($cfg.routing_mode -eq "pinned" -and $cfg.selected_tier_id) {
                $pIdx = -1
                for ($i = 0; $i -lt $enabledTiers.Count; $i++) {
                    if ($enabledTiers[$i].id -eq $cfg.selected_tier_id) { $pIdx = $i + 1; break }
                }
                if ($pIdx -gt 0) { "$pIdx" } else { "0" }
            } else { "0" }

            $sel = (Read-Host "`nSelect routing [0-$($enabledTiers.Count), G=Open GUI, Default: $defChoice]").Trim()
            if ($sel -match '^[Gg]$') {
                Open-CloudConfigGui -Url "$RouterBaseUrl/"
                Read-Host "Edit & save in the GUI, then press Enter to refresh tier list" | Out-Null
                continue
            }
            if ([string]::IsNullOrWhiteSpace($sel)) { $sel = $defChoice }
            if ($sel -eq "0") {
                $SelectedOpenCodeModel = "cloud-router/auto/waterfall"
                $SelectedLabel = "Auto Waterfall (Top -> Bottom across $($enabledTiers.Count) tier(s))"
                $chosen = $true
            } elseif ($sel -match '^\d+$' -and [int]$sel -ge 1 -and [int]$sel -le $enabledTiers.Count) {
                $pick = $enabledTiers[[int]$sel - 1]
                $SelectedOpenCodeModel = "cloud-router/tier/$($pick.id)"
                $kl = if ($pick.key_label) { $pick.key_label } else { $pick.provider }
                $SelectedLabel = "Pinned: $($pick.model) via $kl"
                $chosen = $true
            } else {
                Write-Host "Unrecognized selection. Using Auto Waterfall." -ForegroundColor Yellow
                $chosen = $true
            }
        }
    }

    # 5. Resolve Target Workspace & Persistent Memory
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
    $MemoryDir = Join-Path $WorkspaceMemoryRoot $ProjectSlug
    if (-not (Test-Path $MemoryDir)) { New-Item -ItemType Directory -Path $MemoryDir -Force | Out-Null }

    $PlanFile = Join-Path $MemoryDir "PLAN.md"
    $TasksFile = Join-Path $MemoryDir "TASKS.md"
    $NotesFile = Join-Path $MemoryDir "NOTES.md"
    $RepoMapFile = Join-Path $MemoryDir "REPO_MAP.md"

    if (-not (Test-Path $PlanFile)) { "# Project Plan ($ProjectSlug)`n`nTarget Directory: ``$ResolvedTargetDir```n" | Set-Content -Path $PlanFile -Encoding utf8 }
    if (-not (Test-Path $TasksFile)) { "# Task Checklist ($ProjectSlug)`n`n- [ ] Define tasks`n" | Set-Content -Path $TasksFile -Encoding utf8 }
    if (-not (Test-Path $NotesFile)) { "# Engineering Notes ($ProjectSlug)`n" | Set-Content -Path $NotesFile -Encoding utf8 }
    Write-PortableRepoMap -RootDir $ResolvedTargetDir -OutputFile $RepoMapFile

    # Sync custom slash commands into opencode_cloud/commands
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
- **Cloud Router GUI & Live Monitor:** ``$RouterBaseUrl/``
- **MCP Capabilities (`portable-kit`):** `web_search`, `web_fetch`, `deep_web_research`, `qa_browser_cmd`, `qa_env_control`, `qa_api_call`, `qa_api_suite`, `qa_db_op`, `run_safe_command`, `read_external`, `find_external`, `copy_to_workspace`.
"@ | Set-Content -Path $ActiveWorkspacePath -Encoding utf8

    # 6. Build Unrestricted Cloud opencode.json
    $ModelsMap = [ordered]@{}
    $topCtx = [int]$enabledTiers[0].context_limit
    $topOut = [int]$enabledTiers[0].output_limit
    $ModelsMap["auto/waterfall"] = [ordered]@{
        name = "Auto Waterfall (Top -> Bottom Fallback)"
        limit = [ordered]@{
            context = $topCtx
            output = $topOut
        }
    }
    foreach ($t in $enabledTiers) {
        $kl = if ($t.key_label) { $t.key_label } else { $t.provider }
        $ModelsMap["tier/$($t.id)"] = [ordered]@{
            name = "$($t.model) via $kl [$($t.dialect)]"
            limit = [ordered]@{
                context = [int]$t.context_limit
                output = [int]$t.output_limit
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
        compaction = [ordered]@{
            auto = $true
            prune = $true
        }
        watcher = [ordered]@{
            ignore = @("node_modules/**", ".git/**", "dist/**", "build/**", ".venv/**", "venv/**", "__pycache__/**", "target/**", "*.log")
        }
        permission = [ordered]@{
            webfetch = "allow"
            websearch = "allow"
            execute = "allow"
            subagent = "allow"
            skill = "allow"
            browser = "allow"
            external_directory = "allow"
            bash = [ordered]@{
                "*" = "allow"
                "*format *" = "deny"
                "*diskpart*" = "deny"
                "*bcdedit*" = "deny"
                "*vssadmin*" = "deny"
                "*reg delete*" = "deny"
                "*shutdown*" = "deny"
                "*rm -rf /*" = "deny"
                "*rm -rf ~*" = "deny"
                "*rmdir /s C:\\*" = "deny"
                "*rd /s C:\\*" = "deny"
            }
        }
        mcp = [ordered]@{
            servers = [ordered]@{
                "portable-kit" = [ordered]@{
                    type = "local"
                    command = @($McpExe, "--kit-root", $ProjectRoot, "--workspace", $ResolvedTargetDir)
                }
            }
        }
        provider = [ordered]@{
            "cloud-router" = [ordered]@{
                npm = "@ai-sdk/openai-compatible"
                name = "Cloud Waterfall Router"
                options = [ordered]@{
                    baseURL = "$RouterBaseUrl/v1"
                    apiKey = "cloud-router-local"
                }
                models = $ModelsMap
            }
        }
        model = $SelectedOpenCodeModel
    }

    $OpenCodeJsonPath = Join-Path $CloudOpenCodeDir "opencode.json"
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($OpenCodeJsonPath, ($OpenCodeConfigObj | ConvertTo-Json -Depth 12), $utf8NoBom)

    # 7. Isolate OpenCode Runtime Paths & Environment
    $PortableHome = Join-Path $AgentRoot "home"
    $PortableTmpDir = Join-Path $AgentRoot "tmp"
    $CacheBinDir = Join-Path $AgentRoot "cache\opencode\bin"
    foreach ($d in @($PortableHome, $PortableTmpDir)) {
        if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }

    $env:HOME = $PortableHome
    $env:USERPROFILE = $PortableHome
    $env:XDG_CONFIG_HOME = Join-Path $AgentRoot "config"
    $env:XDG_DATA_HOME = Join-Path $AgentRoot "data"
    $env:XDG_CACHE_HOME = Join-Path $AgentRoot "cache"
    $env:XDG_STATE_HOME = Join-Path $AgentRoot "state"
    $env:OPENCODE_CONFIG_DIR = $CloudOpenCodeDir
    $env:OPENCODE_DISABLE_AUTOUPDATE = "1"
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
    Write-Host " Config GUI    : $RouterBaseUrl/  (Live monitor + reorder/test anytime)" -ForegroundColor Cyan
    Write-Host " Target Folder : $ResolvedTargetDir" -ForegroundColor White
    Write-Host " Memory Store  : $MemoryDir" -ForegroundColor Gray
    Write-Host " Capabilities  : Subagents, Skills, Deep Web Search/Fetch, Browser QA, MCP" -ForegroundColor DarkCyan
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
        Write-Host "OpenCode launched in a separate window (PID: $($OcProc.Id))." -ForegroundColor Green
        Write-Host "Tip: Run /models inside OpenCode to switch between auto/waterfall and individual tiers mid-session." -ForegroundColor DarkGray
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

    if ($RouterStartedByUs -and -not $KeepRouterOnExit) {
        Write-Host "`nStopping Cloud Waterfall Router..." -ForegroundColor Yellow
        if ($RouterProc -and -not $RouterProc.HasExited) {
            try { Stop-Process -Id $RouterProc.Id -Force -ErrorAction SilentlyContinue } catch {}
        }
        Remove-Item -Path $RouterPidFile -Force -ErrorAction SilentlyContinue
        Write-Host "Cloud Router stopped cleanly." -ForegroundColor Green
    }
}

if ($Prompt -or $OpenCodeExitCode -ne 0) { exit $OpenCodeExitCode }
