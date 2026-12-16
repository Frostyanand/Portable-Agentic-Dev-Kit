function Get-PortableApiConfigPath {
    param([string]$KitRoot)
    return (Join-Path $KitRoot "agent\config\api_config.json")
}

function Resolve-ExternalRouterModuleRoot {
    param([string]$KitRoot, [string]$RelPath = "../cloud-router")
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($RelPath)) {
        try {
            $p = [System.IO.Path]::GetFullPath((Join-Path $KitRoot $RelPath))
            $candidates += $p
        } catch {}
    }
    $parent = Split-Path -Parent $KitRoot
    if ($parent) {
        $candidates += (Join-Path $parent "cloud-router")
    }
    foreach ($c in $candidates) {
        if ((Test-Path (Join-Path $c "START.bat")) -or (Test-Path (Join-Path $c "bin\cloud-router.exe")) -or (Test-Path (Join-Path $c "builtin-router\CloudRouterProxy.cs"))) {
            return $c
        }
    }
    return $null
}

function Get-PortableApiConfig {
    param([string]$KitRoot)
    $cfgPath = Get-PortableApiConfigPath -KitRoot $KitRoot
    if (Test-Path $cfgPath) {
        try {
            $raw = Get-Content -Path $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($raw) { return $raw }
        } catch {}
    }
    return [pscustomobject]@{
        mode = "unconfigured"
        router = [pscustomobject]@{
            preference = "master"
            default_engine = "builtin"
            builtin_url = "http://127.0.0.1:11437"
            freellmapi_url = "http://127.0.0.1:3001"
            freellmapi_api_key = ""
            auto_start_module = $true
            module_rel_path = "../cloud-router"
        }
        fixed_key = [pscustomobject]@{
            provider = "openai"
            dialect = "openai"
            base_url = "https://api.openai.com/v1"
            api_key = ""
            model = "gpt-4.1"
            context_limit = 128000
            output_limit = 16384
        }
        offline_confirmed = $false
    }
}

function Save-PortableApiConfig {
    param([string]$KitRoot, $Cfg)
    $cfgPath = Get-PortableApiConfigPath -KitRoot $KitRoot
    $dir = Split-Path -Parent $cfgPath
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($cfgPath, ($Cfg | ConvertTo-Json -Depth 10), $utf8NoBom)
}

function Test-PortableApiConfigured {
    param([string]$KitRoot, $Cfg)
    if (-not $Cfg -or -not $Cfg.mode -or $Cfg.mode -eq "unconfigured") { return $false }
    if ($Cfg.mode -eq "fixed_key") {
        $fk = $Cfg.fixed_key
        return ($fk -and -not [string]::IsNullOrWhiteSpace($fk.api_key) -and -not [string]::IsNullOrWhiteSpace($fk.base_url) -and -not [string]::IsNullOrWhiteSpace($fk.model))
    }
    if ($Cfg.mode -eq "router") {
        $r = $Cfg.router
        if (-not $r) { return $false }
        if (-not [string]::IsNullOrWhiteSpace($r.builtin_url) -or -not [string]::IsNullOrWhiteSpace($r.freellmapi_url)) { return $true }
        return ($null -ne (Resolve-ExternalRouterModuleRoot -KitRoot $KitRoot -RelPath $r.module_rel_path))
    }
    return $false
}

function Resolve-RouterConnectionDetails {
    param([string]$KitRoot, $Cfg, [string]$RequestedEngine = "")
    $r = if ($Cfg -and $Cfg.router) { $Cfg.router } else { $null }
    $modRoot = Resolve-ExternalRouterModuleRoot -KitRoot $KitRoot -RelPath $(if ($r) { $r.module_rel_path } else { "../cloud-router" })

    $bUrl = if ($env:PORTABLE_CLOUD_ROUTER_URL) { $env:PORTABLE_CLOUD_ROUTER_URL.TrimEnd('/') } elseif ($r -and $r.builtin_url) { $r.builtin_url.TrimEnd('/') } else { "http://127.0.0.1:11437" }
    if (-not $env:PORTABLE_CLOUD_ROUTER_URL -and $modRoot) {
        $bpFile = Join-Path $modRoot "logs\cloud_router.port"
        if (Test-Path $bpFile) {
            $bpRaw = (Get-Content $bpFile -Raw -ErrorAction SilentlyContinue).Trim()
            if ($bpRaw -match '^\d+$') { $bUrl = "http://127.0.0.1:$bpRaw" }
        }
    }
    $fUrl = if ($env:FREELLMAPI_URL) { $env:FREELLMAPI_URL.TrimEnd('/') } elseif ($r -and $r.freellmapi_url) { $r.freellmapi_url.TrimEnd('/') } else { "http://127.0.0.1:3001" }
    $fKey = if ($env:FREELLMAPI_API_KEY) { $env:FREELLMAPI_API_KEY.Trim() } elseif ($r -and $r.freellmapi_api_key) { $r.freellmapi_api_key.Trim() } else { "" }

    if ([string]::IsNullOrWhiteSpace($fKey) -and $modRoot) {
        $fc = Join-Path $modRoot "config\freellmapi_client.json"
        if (Test-Path $fc) {
            try {
                $fd = Get-Content $fc -Raw | ConvertFrom-Json
                if ($fd -and $fd.api_key) { $fKey = [string]$fd.api_key }
                if ($fd -and $fd.url -and -not $env:FREELLMAPI_URL) { $fUrl = ([string]$fd.url).TrimEnd('/') }
            } catch {}
        }
    }

    $engine = "builtin"
    if (-not [string]::IsNullOrWhiteSpace($RequestedEngine)) {
        $engine = $RequestedEngine.Trim().ToLowerInvariant()
    } elseif (-not [string]::IsNullOrWhiteSpace($env:PORTABLE_ROUTER_ENGINE)) {
        $engine = $env:PORTABLE_ROUTER_ENGINE.Trim().ToLowerInvariant()
    } elseif ($r -and -not [string]::IsNullOrWhiteSpace($r.default_engine)) {
        $engine = ([string]$r.default_engine).Trim().ToLowerInvariant()
    }
    if (@("builtin", "freellmapi", "auto") -notcontains $engine) { $engine = "builtin" }

    return [pscustomobject]@{
        ModuleRoot = $modRoot
        BuiltinUrl = $bUrl
        FreeLlmApiUrl = $fUrl
        FreeLlmApiKey = $fKey
        Engine = $engine
        AutoStart = if ($r -and $null -ne $r.auto_start_module) { [bool]$r.auto_start_module } else { $true }
    }
}

function Prompt-ConfigurePortableApi {
    param([string]$KitRoot, $Cfg, [switch]$AllowOfflineSkip)
    $modRoot = Resolve-ExternalRouterModuleRoot -KitRoot $KitRoot -RelPath "../cloud-router"

    Write-Host "`n================================================================" -ForegroundColor Cyan
    Write-Host "  PORTABLE AGENTIC DEV KIT - API / ROUTER CONFIGURATION" -ForegroundColor Yellow
    Write-Host "================================================================" -ForegroundColor Cyan
    Write-Host "No active API configuration found in: agent\config\api_config.json" -ForegroundColor Gray
    Write-Host ""
    Write-Host "  [1] Router Mode       - Connect to Jarvis Cloud Routers (Built-in + FreeLLMAPI)" -ForegroundColor Green
    Write-Host "  [2] Fixed API Key     - Enter a single direct provider key (Standalone mode)" -ForegroundColor White
    if ($AllowOfflineSkip) {
        Write-Host "  [S] Skip (Offline)    - Stay strictly offline on local Ollama models" -ForegroundColor DarkGray
    }
    Write-Host ""

    $promptTxt = if ($AllowOfflineSkip) { "Select option [1/2/S]" } else { "Select option [1/2]" }
    $pick = (Read-Host $promptTxt).Trim().ToUpperInvariant()

    if ($AllowOfflineSkip -and $pick -eq "S") {
        $Cfg.offline_confirmed = $true
        Save-PortableApiConfig -KitRoot $KitRoot -Cfg $Cfg
        Write-Host "Saved offline-only preference in agent\config\api_config.json." -ForegroundColor Gray
        return $Cfg
    }

    if ($pick -eq "1") {
        $defB = "http://127.0.0.1:11437"
        $defF = "http://127.0.0.1:3001"
        $bIn = (Read-Host "Built-in Router URL [Enter for $defB]").Trim()
        if ([string]::IsNullOrWhiteSpace($bIn)) { $bIn = $defB }
        $fIn = (Read-Host "FreeLLMAPI URL [Enter for $defF]").Trim()
        if ([string]::IsNullOrWhiteSpace($fIn)) { $fIn = $defF }
        $engIn = (Read-Host "Default Router Engine (builtin / freellmapi / auto) [Enter for builtin]").Trim().ToLowerInvariant()
        if (@("builtin", "freellmapi", "auto") -notcontains $engIn) { $engIn = "builtin" }

        $Cfg.mode = "router"
        $Cfg.offline_confirmed = $false
        $Cfg.router = [pscustomobject]@{
            preference = "master"
            default_engine = $engIn
            builtin_url = $bIn.TrimEnd('/')
            freellmapi_url = $fIn.TrimEnd('/')
            freellmapi_api_key = ""
            auto_start_module = $true
            module_rel_path = "../cloud-router"
        }
        Save-PortableApiConfig -KitRoot $KitRoot -Cfg $Cfg
        Write-Host "Saved Router configuration to agent\config\api_config.json." -ForegroundColor Green
        return $Cfg
    }

    if ($pick -eq "2") {
        Write-Host "`nEnter standalone Cloud API credentials (stored locally in agent\config\api_config.json):" -ForegroundColor Cyan
        $dialect = (Read-Host "Dialect (openai / anthropic / gemini) [Enter for openai]").Trim().ToLowerInvariant()
        if (@("openai", "anthropic", "gemini") -notcontains $dialect) { $dialect = "openai" }
        $defUrl = switch ($dialect) {
            "anthropic" { "https://api.anthropic.com" }
            "gemini" { "https://generativelanguage.googleapis.com/v1beta" }
            default { "https://api.openai.com/v1" }
        }
        $defModel = switch ($dialect) {
            "anthropic" { "claude-sonnet-4-6" }
            "gemini" { "gemini-2.5-flash" }
            default { "gpt-4.1" }
        }
        $bUrl = (Read-Host "Base URL [Enter for $defUrl]").Trim()
        if ([string]::IsNullOrWhiteSpace($bUrl)) { $bUrl = $defUrl }
        $mdl = (Read-Host "Model ID [Enter for $defModel]").Trim()
        if ([string]::IsNullOrWhiteSpace($mdl)) { $mdl = $defModel }
        $key = (Read-Host "API Key").Trim()
        if ([string]::IsNullOrWhiteSpace($key)) {
            throw "API Key cannot be empty in Fixed API Key mode."
        }
        $ctx = (Read-Host "Context window tokens [Enter for 128000]").Trim()
        $out = (Read-Host "Max output tokens [Enter for 16384]").Trim()

        $Cfg.mode = "fixed_key"
        $Cfg.offline_confirmed = $false
        $Cfg.fixed_key = [pscustomobject]@{
            provider = $dialect
            dialect = $dialect
            base_url = $bUrl.TrimEnd('/')
            api_key = $key
            model = $mdl
            context_limit = $(if ($ctx -match '^\d+$') { [int]$ctx } else { 128000 })
            output_limit = $(if ($out -match '^\d+$') { [int]$out } else { 16384 })
        }
        Save-PortableApiConfig -KitRoot $KitRoot -Cfg $Cfg
        Write-Host "Saved Fixed API Key configuration to agent\config\api_config.json." -ForegroundColor Green
        return $Cfg
    }

    throw "Unrecognized selection '$pick'."
}

function Ensure-PortableApiConfig {
    param(
        [string]$KitRoot,
        [switch]$AllowOfflineSkip,
        [switch]$RequireCloudConfig,
        [switch]$NonInteractive
    )
    $cfg = Get-PortableApiConfig -KitRoot $KitRoot
    if (Test-PortableApiConfigured -KitRoot $KitRoot -Cfg $cfg) {
        return $cfg
    }
    if ($AllowOfflineSkip -and $cfg.offline_confirmed -eq $true) {
        return $cfg
    }
    if ($NonInteractive) {
        if ($AllowOfflineSkip) { return $cfg }
        throw "No API configuration found in $(Get-PortableApiConfigPath -KitRoot $KitRoot). Run interactively or populate api_config.json."
    }
    return (Prompt-ConfigurePortableApi -KitRoot $KitRoot -Cfg $cfg -AllowOfflineSkip:$AllowOfflineSkip)
}
