<#
.SYNOPSIS
    Stops the portable Ollama server instance started by this package.
.DESCRIPTION
    Safely inspects the recorded PID file and active network port (11435), verifies
    process ownership and path to avoid touching any unrelated Ollama installation,
    and terminates the portable instance cleanly.
#>
[CmdletBinding()]
param (
    [int]$Port = 11435,
    [int]$ProxyPort = 11436,
    [switch]$Quiet
)

$ErrorActionPreference = "SilentlyContinue"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$LogsDir = Join-Path $ProjectRoot "logs"
$PidFile = Join-Path $LogsDir "server.pid"
$ProxyPidFile = Join-Path $LogsDir "proxy.pid"
$RuntimeExe = Join-Path $ProjectRoot "runtime\ollama.exe"

if (-not $Quiet) {
    Write-Host "========================================" -ForegroundColor Cyan
    Write-Host "     STOPPING PORTABLE OLLAMA SERVER    " -ForegroundColor Cyan
    Write-Host "========================================" -ForegroundColor Cyan
}

$StoppedAny = $false

# 1. Check PID file
if (Test-Path $PidFile) {
    $SavedPidRaw = (Get-Content -Path $PidFile -Raw).Trim()
    if ($SavedPidRaw -match '^\d+$') {
        $SavedPid = [int]$SavedPidRaw
        $TargetProc = Get-Process -Id $SavedPid -ErrorAction SilentlyContinue
        
        if ($TargetProc) {
            # Safety check: Verify this is indeed ollama and related to our kit
            $ProcPath = $TargetProc.Path
            $ProcName = $TargetProc.ProcessName
            
            $IsOurProcess = $false
            if ($ProcName -eq "ollama") {
                if ($ProcPath -and ($ProcPath -like "*$ProjectRoot*")) {
                    $IsOurProcess = $true
                } else {
                    # Alternatively check command line / connection
                    $Conn = Get-NetTCPConnection -LocalPort $Port -OwningProcess $SavedPid -ErrorAction SilentlyContinue
                    if ($Conn) {
                        $IsOurProcess = $true
                    }
                }
            }
            
            if ($IsOurProcess) {
                if (-not $Quiet) {
                    Write-Host "Stopping portable Ollama process (PID: $SavedPid)..." -ForegroundColor Yellow
                }
                Stop-Process -Id $SavedPid -Force -ErrorAction SilentlyContinue
                Start-Sleep -Milliseconds 800
                $TargetProc = Get-Process -Id $SavedPid -ErrorAction SilentlyContinue
                if ($TargetProc) {
                    $TargetProc.Kill()
                }
                $StoppedAny = $true
                if (-not $Quiet) {
                    Write-Host "Server process (PID: $SavedPid) terminated." -ForegroundColor Green
                }
            } else {
                if (-not $Quiet) {
                    Write-Warning "PID $SavedPid exists but does not match the portable Ollama runtime ($ProcPath). Skipping to avoid affecting host processes."
                }
            }
        } else {
            if (-not $Quiet) {
                Write-Host "Recorded PID ($SavedPid) is no longer active (stale PID file)." -ForegroundColor Gray
            }
        }
    }
    Remove-Item -Path $PidFile -Force -ErrorAction SilentlyContinue
}

# 2. Check Port 11435 listener as a secondary safeguard
$PortConns = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
if ($PortConns) {
    foreach ($conn in $PortConns) {
        $ListenerPid = $conn.OwningProcess
        $ListenerProc = Get-Process -Id $ListenerPid -ErrorAction SilentlyContinue
        if ($ListenerProc -and $ListenerProc.ProcessName -eq "ollama") {
            if (-not $Quiet) {
                Write-Host "Found lingering process on port $Port (PID: $ListenerPid). Terminating..." -ForegroundColor Yellow
            }
            Stop-Process -Id $ListenerPid -Force -ErrorAction SilentlyContinue
            $StoppedAny = $true
        }
    }
}

if (-not $StoppedAny) {
    if (-not $Quiet) {
        Write-Host "No active portable Ollama server was running on port $Port." -ForegroundColor Gray
    }
} else {
    if (-not $Quiet) {
        Write-Host "Portable Ollama server on port $Port successfully stopped." -ForegroundColor Green
    }
}

# 3. Stop Portable Tool Proxy if active
if (Test-Path $ProxyPidFile) {
    $ProxyPidRaw = (Get-Content -Path $ProxyPidFile -Raw).Trim()
    if ($ProxyPidRaw -match '^\d+$') {
        $ProxyPid = [int]$ProxyPidRaw
        $ProxyProc = Get-Process -Id $ProxyPid -ErrorAction SilentlyContinue
        if ($ProxyProc -and $ProxyProc.ProcessName -eq "ollama-tool-proxy") {
            Stop-Process -Id $ProxyPid -Force -ErrorAction SilentlyContinue
            if (-not $Quiet) { Write-Host "Stopped portable tool proxy (PID: $ProxyPid)." -ForegroundColor Green }
        }
    }
    Remove-Item -Path $ProxyPidFile -Force -ErrorAction SilentlyContinue
}

$ProxyConns = Get-NetTCPConnection -LocalPort $ProxyPort -State Listen -ErrorAction SilentlyContinue
if ($ProxyConns) {
    foreach ($pconn in $ProxyConns) {
        $pProc = Get-Process -Id $pconn.OwningProcess -ErrorAction SilentlyContinue
        if ($pProc -and $pProc.ProcessName -eq "ollama-tool-proxy") {
            Stop-Process -Id $pProc.Id -Force -ErrorAction SilentlyContinue
            if (-not $Quiet) { Write-Host "Stopped lingering portable tool proxy on port $ProxyPort (PID: $($pProc.Id))." -ForegroundColor Green }
        }
    }
}

# 4. Stop any orphaned llama-server / opencode / agent-browser binaries belonging to this portable root
Get-Process -Name "llama-server","opencode","agent-browser" -ErrorAction SilentlyContinue | Where-Object {
    $_.Path -and ($_.Path -like "*$ProjectRoot*")
} | Stop-Process -Force -ErrorAction SilentlyContinue

# 5. Stop any background QA dev servers started via qa-env
$MemRoot = Join-Path $ProjectRoot "agent\workspace_memory"
if (Test-Path $MemRoot) {
    Get-ChildItem -Path $MemRoot -Filter "qa_server.json" -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            $srvInfo = Get-Content -Path $_.FullName -Raw | ConvertFrom-Json
            if ($srvInfo.pid) {
                $null = & taskkill.exe /F /T /PID ([int]$srvInfo.pid) 2>$null
                if (-not $Quiet) { Write-Host "Stopped QA dev server (PID: $($srvInfo.pid), Port: $($srvInfo.port))." -ForegroundColor Green }
            }
            Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue
        } catch {}
    }
}

# 6. Release any active Jarvis Core runtime leases owned by agentic-dev-kit (unloads GPU VRAM)
$CoreUrl = if ($env:JARVIS_CORE_URL) { $env:JARVIS_CORE_URL.TrimEnd('/') } else { "http://127.0.0.1:11440" }
try {
    $relBody = '{"module":"agentic-dev-kit","unload":true}'
    $relResp = Invoke-RestMethod -Uri "$CoreUrl/v1/runtime/release" -Method Post -ContentType "application/json" -Body $relBody -TimeoutSec 5 -ErrorAction Stop
    if ($relResp -and $relResp.released -and $relResp.released.Count -gt 0) {
        if (-not $Quiet) { Write-Host "Released $($relResp.released.Count) Jarvis Core lease(s) and unloaded VRAM." -ForegroundColor Green }
    }
} catch {}

if (-not $Quiet) {
    Write-Host "========================================`n" -ForegroundColor Cyan
}

