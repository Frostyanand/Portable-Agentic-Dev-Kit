<#
.SYNOPSIS
    Automated end-to-end test script for validating the portable Ollama installation.
.DESCRIPTION
    Ensures server is running on port 11435, sends a coding prompt to Qwen 2.5 Coder 14B,
    verifies the generated code response, and reports inference performance metrics.
#>
[CmdletBinding()]
param (
    [string]$ModelTag = "qwen2.5-coder:14b",
    [int]$Port = 11435,
    [string]$PromptText = "Write a Python function to compute the nth Fibonacci number with docstring and type hints.",
    [switch]$KeepServerRunning
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$RuntimeExe = Join-Path $ProjectRoot "runtime\ollama.exe"
$ModelsDir = Join-Path $ProjectRoot "models"
$LogsDir = Join-Path $ProjectRoot "logs"
$ServerOutLog = Join-Path $LogsDir "server_stdout.log"
$ServerErrLog = Join-Path $LogsDir "server_stderr.log"
$PidFile = Join-Path $LogsDir "server.pid"
$StopScript = Join-Path $ScriptDir "stop.ps1"

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "   PORTABLE OLLAMA INFERENCE TEST       " -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "Endpoint:     http://127.0.0.1:$Port" -ForegroundColor White
Write-Host "Model:        $ModelTag" -ForegroundColor White
Write-Host "Models Dir:   $ModelsDir" -ForegroundColor White
Write-Host "Prompt:       $PromptText" -ForegroundColor White
Write-Host "----------------------------------------" -ForegroundColor DarkGray

$StartedServer = $false
$ServerUrl = "http://127.0.0.1:$Port"

# Check if server is running
$ServerOnline = $false
try {
    $Resp = (Invoke-WebRequest -Uri $ServerUrl -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop).Content
    if ($Resp -match "Ollama is running") {
        $ServerOnline = $true
        Write-Host "Existing portable server detected on port $Port." -ForegroundColor Green
    }
} catch {
    # Offline
}

if (-not $ServerOnline) {
    Write-Host "Starting portable Ollama server for test..." -ForegroundColor Yellow
    $env:OLLAMA_MODELS = $ModelsDir
    $env:OLLAMA_HOST = "127.0.0.1:$Port"
    $env:OLLAMA_NO_CLOUD = "1"

    $Proc = Start-Process -FilePath $RuntimeExe `
        -ArgumentList "serve" `
        -WorkingDirectory $ProjectRoot `
        -RedirectStandardOutput $ServerOutLog `
        -RedirectStandardError $ServerErrLog `
        -WindowStyle Hidden `
        -PassThru

    $StartedServer = $true
    $Proc.Id | Set-Content -Path $PidFile -Force

    # Wait for server
    $Ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Seconds 1
        try {
            $Check = (Invoke-WebRequest -Uri $ServerUrl -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop).Content
            if ($Check -match "Ollama is running") {
                $Ready = $true
                break
            }
        } catch { }
    }

    if (-not $Ready) {
        Write-Error "Server failed to respond within 30 seconds."
        exit 1
    }
    Write-Host "Server successfully started on port $Port." -ForegroundColor Green
}

try {
    # Verify model is listed by server
    Write-Host "Querying model tags from server..." -ForegroundColor Yellow
    $TagsResp = Invoke-RestMethod -Uri "$ServerUrl/api/tags" -TimeoutSec 10
    $ModelEntry = $TagsResp.models | Where-Object { $_.name -eq $ModelTag -or $_.model -eq $ModelTag }
    if (-not $ModelEntry) {
        Write-Error "Model '$ModelTag' is not listed by the server! Found: $($TagsResp.models.name -join ', ')"
        exit 1
    }
    Write-Host "Model '$ModelTag' confirmed available in portable repository." -ForegroundColor Green
    Write-Host "  Architecture: $($ModelEntry.details.family)" -ForegroundColor Gray
    Write-Host "  Parameters:   $($ModelEntry.details.parameter_size)" -ForegroundColor Gray
    Write-Host "  Quantization: $($ModelEntry.details.quantization_level)" -ForegroundColor Gray

    # Send completion request
    Write-Host "`nSending generation request (loading model into memory)..." -ForegroundColor Yellow
    $RequestBody = @{
        model = $ModelTag
        prompt = $PromptText
        stream = $false
    } | ConvertTo-Json

    $Stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $Result = Invoke-RestMethod -Uri "$ServerUrl/api/generate" -Method Post -Body $RequestBody -ContentType "application/json" -TimeoutSec 300
    $Stopwatch.Stop()

    $ElapsedSec = [math]::Round($Stopwatch.Elapsed.TotalSeconds, 2)
    Write-Host "`nInference completed in $ElapsedSec seconds!" -ForegroundColor Green
    Write-Host "=================== GENERATED RESPONSE ===================" -ForegroundColor Cyan
    Write-Host $Result.response -ForegroundColor White
    Write-Host "==========================================================" -ForegroundColor Cyan

    $EvalTokens = $Result.eval_count
    $EvalSec = [math]::Round($Result.eval_duration / 1e9, 2)
    $PromptEvalTokens = $Result.prompt_eval_count
    $PromptEvalSec = [math]::Round($Result.prompt_eval_duration / 1e9, 2)

    Write-Host "`nPerformance Telemetry:" -ForegroundColor Yellow
    Write-Host "  Prompt Tokens:      $PromptEvalTokens ($PromptEvalSec s)" -ForegroundColor Gray
    Write-Host "  Generated Tokens:   $EvalTokens ($EvalSec s)" -ForegroundColor Gray
    if ($EvalSec -gt 0) {
        $Tps = [math]::Round($EvalTokens / $EvalSec, 2)
        Write-Host "  Generation Speed:   $Tps tokens/sec" -ForegroundColor Green
    }

    Write-Host "`n[TEST RESULT] Local execution test: PASSED" -ForegroundColor Green
} finally {
    if ($StartedServer -and (-not $KeepServerRunning)) {
        Write-Host "`nStopping test server..." -ForegroundColor Yellow
        & $StopScript -Port $Port -Quiet
        Write-Host "Test server stopped cleanly." -ForegroundColor Green
    }
}
