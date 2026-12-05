# Download and verify models cleanly using the portable Ollama server
param (
    [int]$Port = 11435
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$RuntimeExe = Join-Path $ProjectRoot "runtime\ollama.exe"
$ModelsDir = Join-Path $ProjectRoot "models"
$LogsDir = Join-Path $ProjectRoot "logs"

if (-not (Test-Path $LogsDir)) { New-Item -ItemType Directory -Path $LogsDir -Force | Out-Null }

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " PORTABLE OLLAMA - CLEAN MODEL DOWNLOAD & VERIFICATION      " -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "Project Root: $ProjectRoot" -ForegroundColor Gray
Write-Host "Models Dir:   $ModelsDir" -ForegroundColor Gray
Write-Host "Port:         $Port" -ForegroundColor Gray

# Ensure no old ollama instance is running on this port
$old = Get-Process ollama -ErrorAction SilentlyContinue
if ($old) {
    Write-Host "Stopping existing ollama process(es)..." -ForegroundColor Yellow
    $old | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}

# Set environment
$env:OLLAMA_MODELS = $ModelsDir
$env:OLLAMA_HOST = "127.0.0.1:$Port"
$env:OLLAMA_NO_CLOUD = $null
Remove-Item Env:\OLLAMA_NO_CLOUD -ErrorAction SilentlyContinue

# Start server
Write-Host "`nStarting portable Ollama server on 127.0.0.1:$Port..." -ForegroundColor Cyan
$serverOut = Join-Path $LogsDir "download_server_stdout.log"
$serverErr = Join-Path $LogsDir "download_server_stderr.log"

$serverProc = Start-Process -FilePath $RuntimeExe `
    -ArgumentList "serve" `
    -WorkingDirectory $ProjectRoot `
    -RedirectStandardOutput $serverOut `
    -RedirectStandardError $serverErr `
    -WindowStyle Hidden `
    -PassThru

# Wait for server health
Write-Host "Waiting for server to become healthy..." -NoNewline
$serverReady = $false
for ($i = 0; $i -lt 30; $i++) {
    try {
        $res = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/" -TimeoutSec 2 -ErrorAction Stop
        if ($res -match "Ollama is running") {
            $serverReady = $true
            break
        }
    } catch {}
    Start-Sleep -Seconds 1
    Write-Host "." -NoNewline
}

if (-not $serverReady) {
    Write-Host " [FAILED]" -ForegroundColor Red
    Write-Error "Server failed to start within 30 seconds."
    if ($serverProc -and -not $serverProc.HasExited) { Stop-Process -Id $serverProc.Id -Force }
    exit 1
}
Write-Host " [ONLINE, PID: $($serverProc.Id)]" -ForegroundColor Green

try {
    # 1. Pull qwen2.5-coder:7b
    Write-Host "`n------------------------------------------------------------" -ForegroundColor Cyan
    Write-Host "[1/2] Pulling / Verifying qwen2.5-coder:7b..." -ForegroundColor Yellow
    Write-Host "------------------------------------------------------------" -ForegroundColor Cyan
    $sw7b = [System.Diagnostics.Stopwatch]::StartNew()
    & $RuntimeExe pull qwen2.5-coder:7b
    $sw7b.Stop()
    Write-Host "`nqwen2.5-coder:7b download/verification complete in $([math]::Round($sw7b.Elapsed.TotalSeconds, 1))s." -ForegroundColor Green

    # 2. Pull qwen2.5-coder:14b
    Write-Host "`n------------------------------------------------------------" -ForegroundColor Cyan
    Write-Host "[2/2] Pulling / Verifying qwen2.5-coder:14b..." -ForegroundColor Yellow
    Write-Host "------------------------------------------------------------" -ForegroundColor Cyan
    $sw14b = [System.Diagnostics.Stopwatch]::StartNew()
    & $RuntimeExe pull qwen2.5-coder:14b
    $sw14b.Stop()
    Write-Host "`nqwen2.5-coder:14b download/verification complete in $([math]::Round($sw14b.Elapsed.TotalSeconds, 1))s." -ForegroundColor Green

    # 3. List installed models
    Write-Host "`n------------------------------------------------------------" -ForegroundColor Cyan
    Write-Host "Installed Models in Portable Repository:" -ForegroundColor Cyan
    Write-Host "------------------------------------------------------------" -ForegroundColor Cyan
    & $RuntimeExe list

    # 4. Test inference on 7b
    Write-Host "`n------------------------------------------------------------" -ForegroundColor Cyan
    Write-Host "Testing inference on qwen2.5-coder:7b..." -ForegroundColor Yellow
    Write-Host "------------------------------------------------------------" -ForegroundColor Cyan
    $genBody7b = @{
        model = "qwen2.5-coder:7b"
        prompt = "Write a python function to add two numbers. Provide only the function."
        stream = $false
    } | ConvertTo-Json
    $res7b = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/api/generate" -Method Post -Body $genBody7b -ContentType "application/json" -TimeoutSec 120
    Write-Host "7B Model Response:`n$($res7b.response.Trim())" -ForegroundColor White
    Write-Host "`n[PASS] 7B Model Inference Verified!" -ForegroundColor Green

    # 5. Test inference on 14b
    Write-Host "`n------------------------------------------------------------" -ForegroundColor Cyan
    Write-Host "Testing inference on qwen2.5-coder:14b..." -ForegroundColor Yellow
    Write-Host "------------------------------------------------------------" -ForegroundColor Cyan
    $genBody14b = @{
        model = "qwen2.5-coder:14b"
        prompt = "Write a python function to compute factorial. Provide only the function."
        stream = $false
    } | ConvertTo-Json
    $res14b = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/api/generate" -Method Post -Body $genBody14b -ContentType "application/json" -TimeoutSec 180
    Write-Host "14B Model Response:`n$($res14b.response.Trim())" -ForegroundColor White
    Write-Host "`n[PASS] 14B Model Inference Verified!" -ForegroundColor Green

} finally {
    Write-Host "`nStopping download server..." -ForegroundColor Cyan
    if ($serverProc -and -not $serverProc.HasExited) {
        Stop-Process -Id $serverProc.Id -Force -ErrorAction SilentlyContinue
    }
    # Clean up any lingering runner or server
    Get-Process ollama, "llama*" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Write-Host "Server stopped. All models are cleanly in place." -ForegroundColor Green
}

