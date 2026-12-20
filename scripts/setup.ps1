# Fresh-Clone Bootstrapper for Portable Ollama + OpenCode Agentic Coding Workstation
param(
    [switch]$UpdateRuntimes,
    [switch]$SkipModelPrompt
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path

$RuntimeDir = Join-Path $ProjectRoot "runtime"
$RuntimeExe = Join-Path $RuntimeDir "ollama.exe"
$ModelsDir = Join-Path $ProjectRoot "models"
$ImportsDir = Join-Path $ModelsDir "imports"
$LogsDir = Join-Path $ProjectRoot "logs"
$WorkspaceDir = Join-Path $ProjectRoot "workspace"
$McpWorkspaceDir = Join-Path $WorkspaceDir "mcp_tasks"
$ParentDir = Split-Path -Parent $ProjectRoot
$GrandParentDir = if ($ParentDir) { Split-Path -Parent $ParentDir } else { "" }
$OuterWsRoot = @($GrandParentDir, $ParentDir) | Where-Object { $_ -and (Test-Path (Join-Path $_ "workspaces")) } | Select-Object -First 1
$JarvisWorkspacesRoot = if ($OuterWsRoot) { Join-Path $OuterWsRoot "workspaces\agentic-dev-kit" } else { "" }

$AgentRoot = Join-Path $ProjectRoot "agent"
$AgentBinDir = Join-Path $AgentRoot "bin"
$OpenCodeExe = Join-Path $AgentBinDir "opencode.exe"
$ClaudePrefixDir = Join-Path $AgentRoot "claude_code"
$ClaudeLocalCmd = Join-Path $ClaudePrefixDir "node_modules\.bin\claude.cmd"
$ClaudeCloudConfigDir = Join-Path $AgentRoot "config\claude_cloud"
$ProxySrc = Join-Path $ScriptDir "src\OllamaToolProxy.cs"
$ProxyExe = Join-Path $AgentBinDir "ollama-tool-proxy.exe"
$AgentBrowserExe = Join-Path $AgentBinDir "agent-browser.exe"
$SqliteExe = Join-Path $AgentBinDir "sqlite3.exe"
$QaSrc = Join-Path $ScriptDir "src\PortableQaKit.cs"
$QaKitExe = Join-Path $AgentBinDir "qa-kit.exe"
$CacheBinDir = Join-Path $AgentRoot "cache\opencode\bin"
$RgExe = Join-Path $CacheBinDir "rg.exe"
$OpenCodeConfigDir = Join-Path $AgentRoot "config\opencode"
$TmpDir = Join-Path $AgentRoot "tmp"

Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "   PORTABLE OLLAMA + OPENCODE WORKSTATION - REPOSITORY SETUP    " -ForegroundColor Green
Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "Root: $ProjectRoot`n" -ForegroundColor Gray

# 1. Create Complete Portable Directory Structure
Write-Host "[1/6] Creating portable directory structure..." -ForegroundColor Yellow
$RequiredDirs = @(
    $RuntimeDir,
    (Join-Path $RuntimeDir "lib"),
    $ModelsDir,
    (Join-Path $ModelsDir "blobs"),
    (Join-Path $ModelsDir "manifests"),
    (Join-Path $ModelsDir "manifests-v2"),
    (Join-Path $ModelsDir "metadata"),
    $ImportsDir,
    $LogsDir,
    $WorkspaceDir,
    $McpWorkspaceDir,
    $AgentRoot,
    $AgentBinDir,
    $CacheBinDir,
    $OpenCodeConfigDir,
    (Join-Path $OpenCodeConfigDir "commands"),
    (Join-Path $AgentRoot "config\opencode_cloud"),
    (Join-Path $AgentRoot "config\opencode_cloud\commands"),
    $ClaudePrefixDir,
    $ClaudeCloudConfigDir,
    (Join-Path $AgentRoot "data"),
    (Join-Path $AgentRoot "home"),
    (Join-Path $AgentRoot "state"),
    $TmpDir,
    (Join-Path $AgentRoot "workspace_memory")
)
foreach ($d in $RequiredDirs) {
    if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
}
if ($JarvisWorkspacesRoot -and -not (Test-Path $JarvisWorkspacesRoot)) {
    New-Item -ItemType Directory -Path $JarvisWorkspacesRoot -Force | Out-Null
}
$importsReadme = Join-Path $ImportsDir "README.txt"
if (-not (Test-Path $importsReadme)) {
    "Drop any external *.gguf model file into this folder and re-run SETUP.bat to automatically register it into models\ and connect it to Jarvis Core & MCP." | Set-Content -Path $importsReadme -Encoding UTF8
}
Write-Host "  [OK] All directories (including MCP workspace folders) ready." -ForegroundColor Green

# Load resumable .NET downloader + catalog helpers
$CatalogScript = Join-Path $ScriptDir "model-catalog.ps1"
if (-not (Test-Path $CatalogScript)) { throw "Missing required script: $CatalogScript" }
. $CatalogScript -NonInteractive

function Get-GitHubReleaseAssetUrl {
    param([string]$Repo, [string]$AssetRegex, [string]$FallbackUrl = "")
    try {
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12 -bor [System.Net.SecurityProtocolType]::Tls13
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/latest" -Headers @{"User-Agent"="PortableOllamaSetup"} -TimeoutSec 20
        $asset = $rel.assets | Where-Object { $_.name -match $AssetRegex } | Select-Object -First 1
        if ($asset) { return @{ Url = $asset.browser_download_url; Tag = $rel.tag_name; Name = $asset.name } }
    } catch {
        Write-Host "  [WARN] GitHub API lookup for $Repo fell back to direct latest URL ($($_.Exception.Message))" -ForegroundColor DarkYellow
    }
    if ($FallbackUrl) { return @{ Url = $FallbackUrl; Tag = "latest"; Name = (Split-Path -Leaf $FallbackUrl) } }
    throw "Could not resolve download asset ($AssetRegex) for GitHub repo $Repo"
}

# 2. Download & Extract Portable Ollama Windows Runtime
Write-Host "`n[2/6] Checking Portable Ollama Windows runtime..." -ForegroundColor Yellow
if (-not (Test-Path $RuntimeExe) -or $UpdateRuntimes) {
    $olInfo = Get-GitHubReleaseAssetUrl -Repo "ollama/ollama" -AssetRegex "^ollama-windows-amd64\.zip$" -FallbackUrl "https://github.com/ollama/ollama/releases/latest/download/ollama-windows-amd64.zip"
    $olZip = Join-Path $TmpDir "ollama-windows-amd64.zip"
    Write-Host "  Downloading Ollama $($olInfo.Tag) ($($olInfo.Name))..." -ForegroundColor Cyan
    Invoke-ResumableDownload -Url $olInfo.Url -DestPath $olZip
    Write-Host "  Extracting into runtime\..." -ForegroundColor Gray
    Expand-Archive -Path $olZip -DestinationPath $RuntimeDir -Force
    Remove-Item $olZip -Force -ErrorAction SilentlyContinue
    if (-not (Test-Path $RuntimeExe)) { throw "Extraction failed: $RuntimeExe not found." }
    Write-Host "  [OK] Ollama runtime installed ($(& $RuntimeExe --version 2>&1 | Select-Object -First 1))." -ForegroundColor Green
} else {
    Write-Host "  [SKIP] runtime\ollama.exe already present (pass -UpdateRuntimes to refresh)." -ForegroundColor DarkGreen
}

# 3. Download & Extract OpenCode Windows x64 CLI + Ripgrep (rg.exe)
Write-Host "`n[3/6] Checking OpenCode CLI & offline search helpers (ripgrep)..." -ForegroundColor Yellow
if (-not (Test-Path $OpenCodeExe) -or $UpdateRuntimes) {
    $ocInfo = Get-GitHubReleaseAssetUrl -Repo "anomalyco/opencode" -AssetRegex "^opencode-windows-x64-baseline\.zip$" -FallbackUrl "https://github.com/anomalyco/opencode/releases/latest/download/opencode-windows-x64-baseline.zip"
    $ocZip = Join-Path $TmpDir "opencode-windows-x64-baseline.zip"
    $ocExtract = Join-Path $TmpDir "opencode_extract"
    if (Test-Path $ocExtract) { Remove-Item $ocExtract -Recurse -Force }
    Write-Host "  Downloading OpenCode $($ocInfo.Tag)..." -ForegroundColor Cyan
    Invoke-ResumableDownload -Url $ocInfo.Url -DestPath $ocZip
    Expand-Archive -Path $ocZip -DestinationPath $ocExtract -Force
    $foundOc = Get-ChildItem -Path $ocExtract -Filter "opencode.exe" -Recurse -File | Select-Object -First 1
    if (-not $foundOc) { throw "opencode.exe not found inside archive." }
    Copy-Item -Path $foundOc.FullName -Destination $OpenCodeExe -Force
    Remove-Item $ocZip, $ocExtract -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "  [OK] OpenCode CLI installed ($(& $OpenCodeExe --version 2>&1))." -ForegroundColor Green
} else {
    Write-Host "  [SKIP] agent\bin\opencode.exe already present." -ForegroundColor DarkGreen
}

# 3b. Embedded Isolated Claude Code Cloud Harness (agent\claude_code + agent\config\claude_cloud)
Write-Host "`n[3b/6] Checking isolated Claude Code cloud harness..." -ForegroundColor Yellow
$ClaudeOnboardingFile = Join-Path $ClaudeCloudConfigDir ".claude.json"
if (-not (Test-Path $ClaudeOnboardingFile)) {
    [System.IO.File]::WriteAllText($ClaudeOnboardingFile, '{"hasCompletedOnboarding":true}', [System.Text.UTF8Encoding]::new($false))
}
$sysClaude = Get-Command claude -ErrorAction SilentlyContinue
$npmCmd = Get-Command npm -ErrorAction SilentlyContinue
if (-not (Test-Path $ClaudeLocalCmd) -or $UpdateRuntimes) {
    if ($npmCmd) {
        Write-Host "  Installing @anthropic-ai/claude-code cleanly into agent\claude_code..." -ForegroundColor Cyan
        & $npmCmd.Source install --prefix $ClaudePrefixDir "@anthropic-ai/claude-code" --no-audit --no-fund --loglevel=error
        if ($LASTEXITCODE -eq 0 -and (Test-Path $ClaudeLocalCmd)) {
            Write-Host "  [OK] Isolated Claude Code harness ready inside agent\claude_code\." -ForegroundColor Green
        } elseif ($sysClaude) {
            Write-Host "  [OK] Using system Claude Code CLI ($($sysClaude.Source)) with isolated CLAUDE_CONFIG_DIR." -ForegroundColor Green
        } else {
            Write-Host "  [WARN] Could not install @anthropic-ai/claude-code via npm (OpenCode remains available)." -ForegroundColor Yellow
        }
    } elseif ($sysClaude) {
        Write-Host "  [OK] System Claude Code CLI detected ($($sysClaude.Source)); isolated under agent\config\claude_cloud." -ForegroundColor Green
    } else {
        Write-Host "  [INFO] Node/npm and claude CLI not found; install Node.js or Claude Code CLI to enable claude_code cloud harness." -ForegroundColor DarkGray
    }
} else {
    Write-Host "  [SKIP] Isolated Claude Code harness already installed at agent\claude_code\." -ForegroundColor DarkGreen
}

if (-not (Test-Path $RgExe) -or $UpdateRuntimes) {
    $rgInfo = Get-GitHubReleaseAssetUrl -Repo "BurntSushi/ripgrep" -AssetRegex "x86_64-pc-windows-msvc\.zip$"
    $rgZip = Join-Path $TmpDir "ripgrep-windows.zip"
    $rgExtract = Join-Path $TmpDir "rg_extract"
    if (Test-Path $rgExtract) { Remove-Item $rgExtract -Recurse -Force }
    Write-Host "  Downloading ripgrep $($rgInfo.Tag)..." -ForegroundColor Cyan
    Invoke-ResumableDownload -Url $rgInfo.Url -DestPath $rgZip
    Expand-Archive -Path $rgZip -DestinationPath $rgExtract -Force
    $foundRg = Get-ChildItem -Path $rgExtract -Filter "rg.exe" -Recurse -File | Select-Object -First 1
    if (-not $foundRg) { throw "rg.exe not found inside ripgrep archive." }
    Copy-Item -Path $foundRg.FullName -Destination $RgExe -Force
    Remove-Item $rgZip, $rgExtract -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "  [OK] ripgrep cached at agent\cache\opencode\bin\rg.exe." -ForegroundColor Green
} else {
    Write-Host "  [SKIP] agent\cache\opencode\bin\rg.exe already present." -ForegroundColor DarkGreen
}

if (-not (Test-Path $AgentBrowserExe) -or $UpdateRuntimes) {
    $abInfo = Get-GitHubReleaseAssetUrl -Repo "vercel-labs/agent-browser" -AssetRegex "^agent-browser-win32-x64\.exe$" -FallbackUrl "https://github.com/vercel-labs/agent-browser/releases/latest/download/agent-browser-win32-x64.exe"
    Write-Host "  Downloading agent-browser $($abInfo.Tag)..." -ForegroundColor Cyan
    Invoke-ResumableDownload -Url $abInfo.Url -DestPath $AgentBrowserExe
    Write-Host "  [OK] agent-browser ready ($(& $AgentBrowserExe --version 2>&1))." -ForegroundColor Green
} else {
    Write-Host "  [SKIP] agent\bin\agent-browser.exe already present." -ForegroundColor DarkGreen
}

if (-not (Test-Path $SqliteExe) -or $UpdateRuntimes) {
    $sqUrl = "https://www.sqlite.org/2026/sqlite-tools-win-x64-3540100.zip"
    try {
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
        $dlHtml = (Invoke-WebRequest -Uri "https://www.sqlite.org/download.html" -UseBasicParsing -TimeoutSec 12).Content
        if ($dlHtml -match "(\d{4}/sqlite-tools-win-x64-\d+\.zip)") {
            $sqUrl = "https://www.sqlite.org/" + $Matches[1]
        }
    } catch {}
    $sqZip = Join-Path $TmpDir "sqlite-tools.zip"
    $sqExtract = Join-Path $TmpDir "sqlite_extract"
    if (Test-Path $sqExtract) { Remove-Item $sqExtract -Recurse -Force }
    Write-Host "  Downloading SQLite CLI tools..." -ForegroundColor Cyan
    Invoke-ResumableDownload -Url $sqUrl -DestPath $sqZip
    Expand-Archive -Path $sqZip -DestinationPath $sqExtract -Force
    $foundSq = Get-ChildItem -Path $sqExtract -Filter "sqlite3.exe" -Recurse -File | Select-Object -First 1
    if (-not $foundSq) { throw "sqlite3.exe not found inside archive." }
    Copy-Item -Path $foundSq.FullName -Destination $SqliteExe -Force
    Remove-Item $sqZip, $sqExtract -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "  [OK] SQLite CLI ready ($(& $SqliteExe --version 2>&1))." -ForegroundColor Green
} else {
    Write-Host "  [SKIP] agent\bin\sqlite3.exe already present." -ForegroundColor DarkGreen
}

# 4. Compile Offline Tool-Call Proxy + QA Toolkit (from C# source using Windows built-in .NET 4.0)
Write-Host "`n[4/6] Compiling Offline Tool Proxy & QA Toolkit..." -ForegroundColor Yellow
if (-not (Test-Path $ProxySrc)) { throw "Missing C# source: $ProxySrc" }
$cscCandidates = @(
    "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$cscExe = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $cscExe) { throw ".NET Framework 4.0 csc.exe was not found in C:\Windows\Microsoft.NET." }
& $cscExe /nologo /target:exe "/out:$ProxyExe" /r:System.Web.Extensions.dll $ProxySrc
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $ProxyExe)) {
    throw "Failed to compile OllamaToolProxy.cs (exit $LASTEXITCODE)"
}
Write-Host "  [OK] Built agent\bin\ollama-tool-proxy.exe cleanly." -ForegroundColor Green

if (Test-Path $QaSrc) {
    & $cscExe /nologo /target:exe "/out:$QaKitExe" /r:System.Web.Extensions.dll $QaSrc
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $QaKitExe)) {
        throw "Failed to compile PortableQaKit.cs (exit $LASTEXITCODE)"
    }
    foreach ($alias in @("safe-shell.exe", "qa-env.exe", "qa-api.exe", "qa-db.exe")) {
        Copy-Item -Path $QaKitExe -Destination (Join-Path $AgentBinDir $alias) -Force
    }
    Write-Host "  [OK] Built QA tools: safe-shell.exe, qa-env.exe, qa-api.exe, qa-db.exe." -ForegroundColor Green
}

$McpSrc = Join-Path $PSScriptRoot "src\PortableMcpServer.cs"
$McpExe = Join-Path $AgentBinDir "portable-mcp.exe"
if (Test-Path $McpSrc) {
    & $cscExe /nologo /target:exe "/out:$McpExe" /r:System.Web.Extensions.dll $McpSrc
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $McpExe)) {
        throw "Failed to compile PortableMcpServer.cs (exit $LASTEXITCODE)"
    }
    Write-Host "  [OK] Built MCP server: agent\bin\portable-mcp.exe." -ForegroundColor Green
}

$ApiExample = Join-Path $AgentRoot "config\api_config.example.json"
$ApiJson = Join-Path $AgentRoot "config\api_config.json"
if ((Test-Path $ApiExample) -and -not (Test-Path $ApiJson)) {
    Copy-Item $ApiExample $ApiJson -Force
}

# 5. Initialize Default Portable Configs
Write-Host "`n[5/6] Initializing default OpenCode portable configs..." -ForegroundColor Yellow
$ActiveWorkspacePath = Join-Path $OpenCodeConfigDir "ACTIVE_WORKSPACE.md"
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$activeWsText = @"
# Active Portable Workspace Context

- **Target Project Directory:** (Set automatically on launch via RUN_AGENT_LOCAL.bat)
- **Persistent Memory Directory (``PORTABLE_MEMORY_DIR``):** ``(Set automatically per target project)``
  - ``REPO_MAP.md`` - Auto-generated symbol/file map refreshed on launch
  - ``PLAN.md`` - High-level goal, architecture, files, step-by-step plan
  - ``TASKS.md`` - Live task checklist
  - ``NOTES.md`` - Bugs discovered, root causes, test commands, decisions
"@
[System.IO.File]::WriteAllText($ActiveWorkspacePath, $activeWsText, $utf8NoBom)

$OpenCodeJsonPath = Join-Path $OpenCodeConfigDir "opencode.json"
$defaultCfg = [ordered]@{
    '$schema' = "https://opencode.ai/config.json"
    autoupdate = $false
    share = "disabled"
    instructions = @($ActiveWorkspacePath.Replace('\', '/'))
    disabled_providers = @("opencode")
    compaction = [ordered]@{ auto = $true; prune = $true }
    watcher = [ordered]@{
        ignore = @("node_modules/**", ".git/**", "dist/**", "build/**", ".venv/**", "venv/**", "__pycache__/**", "target/**", "*.log")
    }
    permission = [ordered]@{
        webfetch = "deny"; websearch = "deny"; execute = "deny"; subagent = "deny"; skill = "deny"
        "automation_*" = "deny"; "opencode_*" = "deny"
    }
    provider = [ordered]@{
        ollama = [ordered]@{
            npm = "@ai-sdk/openai-compatible"
            name = "Ollama (Portable Local)"
            options = [ordered]@{ baseURL = "http://127.0.0.1:11436/v1"; apiKey = "ollama-local" }
            models = [ordered]@{}
        }
    }
} | ConvertTo-Json -Depth 10
[System.IO.File]::WriteAllText($OpenCodeJsonPath, $defaultCfg, $utf8NoBom)
Write-Host "  [OK] Configs initialized inside agent\config\opencode\." -ForegroundColor Green

# Check & initialize Jarvis Core broker (prefer outer Jarvis core if inside Jarvis-Automation, or embedded .\core\)
$CoreSetupCandidates = @(
    (Join-Path $GrandParentDir "core\scripts\setup.ps1"),
    (Join-Path $ParentDir "core\scripts\setup.ps1"),
    (Join-Path $ProjectRoot "core\scripts\setup.ps1")
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
$CoreSetupScript = $CoreSetupCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $CoreSetupScript) {
    $SiblingCoreDir = Join-Path $ParentDir "core"
    $gitCmdCore = Get-Command git -ErrorAction SilentlyContinue
    if ($gitCmdCore -and -not (Test-Path $SiblingCoreDir)) {
        Write-Host "`n[5b/6] Jarvis Core not found one folder up ($SiblingCoreDir). Cloning core/ from Jarvis-Automation-Fabric..." -ForegroundColor Yellow
        $tmpCoreClone = Join-Path $TmpDir "fabric_core_sparse"
        if (Test-Path $tmpCoreClone) { Remove-Item $tmpCoreClone -Recurse -Force -ErrorAction SilentlyContinue }
        & $gitCmdCore.Source clone --depth 1 --filter=blob:none --sparse "https://github.com/Frostyanand/Jarvis-Automation-Fabric.git" "$tmpCoreClone" 2>$null
        if ($LASTEXITCODE -ne 0) {
            & $gitCmdCore.Source clone --depth 1 --filter=blob:none --sparse "git@github-Frostyanand:Frostyanand/Jarvis-Automation-Fabric.git" "$tmpCoreClone" 2>$null
        }
        if (Test-Path $tmpCoreClone) {
            & $gitCmdCore.Source -C "$tmpCoreClone" sparse-checkout set core 2>$null | Out-Null
            if (Test-Path (Join-Path $tmpCoreClone "core\scripts\setup.ps1")) {
                robocopy (Join-Path $tmpCoreClone "core") $SiblingCoreDir /E /XD .git | Out-Null
                $CoreSetupScript = Join-Path $SiblingCoreDir "scripts\setup.ps1"
            }
            Remove-Item $tmpCoreClone -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
if ($CoreSetupScript) {
    $CoreDir = Split-Path -Parent (Split-Path -Parent $CoreSetupScript)
    $CoreExeTarget = Join-Path $CoreDir "bin\jarvis-core.exe"
    if (-not (Test-Path $CoreExeTarget) -or $UpdateRuntimes) {
        Write-Host "`n[5b/6] Building & configuring Jarvis Core ($CoreDir)..." -ForegroundColor Yellow
        & $CoreSetupScript -SkipUvDownload
    } else {
        Write-Host "  [SKIP] Jarvis Core already built at $CoreExeTarget." -ForegroundColor DarkGreen
    }
}

# 5c. Companion Dual-Engine Cloud Router (..\cloud-router) for standalone clones
$SiblingRouterDir = Join-Path (Split-Path -Parent $ProjectRoot) "cloud-router"
if (-not (Test-Path $SiblingRouterDir)) {
    Write-Host "`n[5c/6] Companion Cloud Router not found at $SiblingRouterDir. Cloning Jarvis-Cloud-Router..." -ForegroundColor Yellow
    $gitCmd = Get-Command git -ErrorAction SilentlyContinue
    if ($gitCmd) {
        & git clone "https://github.com/Frostyanand/Jarvis-Cloud-Router.git" "$SiblingRouterDir" 2>$null
        if ($LASTEXITCODE -ne 0) {
            & git clone "git@github-Frostyanand:Frostyanand/Jarvis-Cloud-Router.git" "$SiblingRouterDir" 2>$null
        }
    }
}
if (Test-Path (Join-Path $SiblingRouterDir "SETUP.bat")) {
    if (-not (Test-Path (Join-Path $SiblingRouterDir "bin\cloud-router.exe")) -or $UpdateRuntimes) {
        Write-Host "  Running Cloud Router setup ($SiblingRouterDir)..." -ForegroundColor Cyan
        & cmd.exe /c "`"$(Join-Path $SiblingRouterDir 'SETUP.bat')`""
    } else {
        Write-Host "  [SKIP] Companion Cloud Router already built at $SiblingRouterDir." -ForegroundColor DarkGreen
    }
}

# 6. Hardware Audit, Auto-Import GGUFs from models\imports\, & Interactive Model Manager
Write-Host "`n[6/6] Auditing hardware, checking models\imports\, & verifying models..." -ForegroundColor Yellow
$HwScript = Join-Path $ScriptDir "hardware-check.ps1"
$TotalRamGB = 16.0; $VramGB = 0.0
if (Test-Path $HwScript) {
    $hw = & $HwScript -Json | ConvertFrom-Json
    $TotalRamGB = [double]$hw.TotalRamGB
    if ($hw.NvidiaGpuFound) { $VramGB = [double]$hw.NvidiaVramGB }
    Write-Host "  Hardware: RAM=${TotalRamGB} GB | VRAM=${VramGB} GB ($($hw.GpuAccelerationStatus))" -ForegroundColor DarkGray
}

$importedNew = @(Import-DropInGgufsToStore -TargetPort 11435)
Invoke-CoreRescanIfAvailable

$installedSet = Get-InstalledModelTagsSet
if (-not $SkipModelPrompt) {
    Invoke-SetupModelManager -TotalRamGB $TotalRamGB -VramGB $VramGB -Port 11435 -JustImportedTags $importedNew
} else {
    Write-Host "  [OK] Found $($installedSet.Count) library model(s) ready in models\." -ForegroundColor Green
}

Write-Host "`nRunning verification audit (check.ps1)..." -ForegroundColor Cyan
$checkScript = Join-Path $ScriptDir "check.ps1"
$checkOk = if ($SkipModelPrompt -or $installedSet.Count -eq 0) { & $checkScript -NoLogFile -AllowNoModels } else { & $checkScript -NoLogFile }
if (-not $checkOk) {
    Write-Host "Setup verification reported an action item above." -ForegroundColor Yellow
}
Write-Host "`nSetup complete! Launch Local via RUN_AGENT_LOCAL.bat / RUN_CHAT.bat, Cloud via RUN_AGENT_CLOUD.bat (GUI: CLOUD_CONFIG.bat), or MCP+Core via MCP_SERVER.bat." -ForegroundColor Green
