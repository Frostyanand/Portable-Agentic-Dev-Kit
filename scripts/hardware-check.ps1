<#
.SYNOPSIS
    Detects and reports system hardware capabilities for running portable Ollama.
.DESCRIPTION
    Inspects Windows version, CPU architecture, system RAM, NVIDIA GPU availability,
    VRAM, driver version, and provides recommendations for running Qwen 2.5 Coder 14B.
#>
[CmdletBinding()]
param (
    [switch]$Json,
    [switch]$Quiet
)

$ErrorActionPreference = "SilentlyContinue"

# 1. OS & Memory Details
$OS = Get-CimInstance Win32_OperatingSystem
$OSName = $OS.Caption
$OSVersion = $OS.Version
$TotalRamMB = [math]::Round($OS.TotalVisibleMemorySize / 1024, 0)
$FreeRamMB = [math]::Round($OS.FreePhysicalMemory / 1024, 0)
$TotalRamGB = [math]::Round($TotalRamMB / 1024, 2)
$FreeRamGB = [math]::Round($FreeRamMB / 1024, 2)

# 2. CPU Details
$CPU = Get-CimInstance Win32_Processor | Select-Object -First 1
$CPUName = ($CPU.Name -replace '\s+', ' ').Trim()
$CPUCores = $CPU.NumberOfCores
$CPULogical = $CPU.NumberOfLogicalProcessors

# 3. GPU Detection
$NvidiaGpu = $null
$GpuControllers = Get-CimInstance Win32_VideoController
foreach ($gpu in $GpuControllers) {
    if ($gpu.Name -match "NVIDIA|GeForce|RTX|GTX|Quadro|Tesla") {
        $NvidiaGpu = $gpu
        break
    }
}

$NvidiaSmiFound = $false
$SmiOutput = ""
$VramMB = 0
$FreeVramMB = 0
$NvidiaDriverVersion = ""
$GpuName = ""

if ($NvidiaGpu) {
    $GpuName = $NvidiaGpu.Name
    $NvidiaDriverVersion = $NvidiaGpu.DriverVersion
}

# Check nvidia-smi
$SmiCmd = Get-Command nvidia-smi -ErrorAction SilentlyContinue
if (-not $SmiCmd) {
    $sysSmi = Join-Path $env:SystemRoot "System32\nvidia-smi.exe"
    $pfSmi = Join-Path $env:ProgramFiles "NVIDIA Corporation\NVSMI\nvidia-smi.exe"
    if (Test-Path $sysSmi) { $SmiCmd = $sysSmi }
    elseif (Test-Path $pfSmi) { $SmiCmd = $pfSmi }
}
if ($SmiCmd) {
    $NvidiaSmiFound = $true
    try {
        $smiExe = if ($SmiCmd -is [string]) { $SmiCmd } else { $SmiCmd.Source }
        $SmiQuery = & $smiExe --query-gpu=name,driver_version,memory.total,memory.free --format=csv,noheader,nounits 2>$null
        if ($SmiQuery) {
            $firstLine = ($SmiQuery -split "`r?`n" | Where-Object { $_ -and $_.Trim() } | Select-Object -First 1)
            $Parts = $firstLine -split ','
            if ($Parts.Count -ge 4) {
                $GpuName = $Parts[0].Trim()
                $NvidiaDriverVersion = $Parts[1].Trim()
                $VramMB = [int]$Parts[2].Trim()
                $FreeVramMB = [int]$Parts[3].Trim()
            } elseif ($Parts.Count -ge 3) {
                $GpuName = $Parts[0].Trim()
                $NvidiaDriverVersion = $Parts[1].Trim()
                $VramMB = [int]$Parts[2].Trim()
                $FreeVramMB = $VramMB
            }
        }
    } catch {
        # Fallback to WMI if nvidia-smi query fails
    }
}

if ($VramMB -eq 0 -and $NvidiaGpu -and $NvidiaGpu.AdapterRAM) {
    # WMI AdapterRAM is 32-bit unsigned and caps at 4GB for modern GPUs, but gives a hint
    $VramMB = [math]::Round($NvidiaGpu.AdapterRAM / 1MB, 0)
    $FreeVramMB = $VramMB
}

$VramGB = [math]::Round($VramMB / 1024, 2)
$FreeVramGB = [math]::Round($FreeVramMB / 1024, 2)

# Evaluate suitability for Qwen 2.5 Coder 14B (~9.0 GB weights + KV cache)
# Ideal: >= 16 GB System RAM (if CPU), >= 12 GB VRAM (for full GPU offload), or 6-8 GB VRAM (partial offload)
$GpuAccelerationStatus = "Unavailable"
if ($NvidiaGpu) {
    if ($VramMB -ge 12000) {
        $GpuAccelerationStatus = "Optimal (Full GPU VRAM offload possible)"
    } elseif ($VramMB -ge 4000) {
        $GpuAccelerationStatus = "Supported (Hybrid GPU/CPU offload - partial VRAM offload)"
    } else {
        $GpuAccelerationStatus = "Limited (Low VRAM - primary CPU fallback likely)"
    }
}

$MemoryWarning = $null
if ($TotalRamGB -lt 16 -and $VramGB -lt 12) {
    $MemoryWarning = "Total system RAM ($TotalRamGB GB) is under the 16 GB recommended threshold for smooth 14B model inference. Inference may run slowly or utilize disk paging if memory pressure occurs."
}

$Result = [PSCustomObject]@{
    OSName = $OSName
    OSVersion = $OSVersion
    CPU = $CPUName
    CPUCores = $CPUCores
    CPULogicalProcessors = $CPULogical
    TotalRamGB = $TotalRamGB
    FreeRamGB = $FreeRamGB
    NvidiaGpuFound = [bool]$NvidiaGpu
    NvidiaGpuName = if ($GpuName) { $GpuName } else { "None detected" }
    NvidiaDriverVersion = if ($NvidiaDriverVersion) { $NvidiaDriverVersion } else { "N/A" }
    NvidiaVramGB = $VramGB
    FreeVramGB = $FreeVramGB
    NvidiaVramMB = $VramMB
    FreeVramMB = $FreeVramMB
    NvidiaSmiAccessible = $NvidiaSmiFound
    GpuAccelerationStatus = $GpuAccelerationStatus
    MemoryWarning = $MemoryWarning
}

if ($Json) {
    $Result | ConvertTo-Json -Depth 4
    return
}

if (-not $Quiet) {
    Write-Host "========================================" -ForegroundColor Cyan
    Write-Host "       HARDWARE ENVIRONMENT AUDIT       " -ForegroundColor Cyan
    Write-Host "========================================" -ForegroundColor Cyan
    Write-Host "OS:           $OSName (Build $OSVersion)" -ForegroundColor White
    Write-Host "CPU:          $CPUName ($CPUCores Cores, $CPULogical Threads)" -ForegroundColor White
    Write-Host "System RAM:   $TotalRamGB GB total ($FreeRamGB GB currently free)" -ForegroundColor White
    Write-Host "NVIDIA GPU:   $($Result.NvidiaGpuName)" -ForegroundColor $(if ($NvidiaGpu) { "Green" } else { "DarkGray" })
    if ($NvidiaGpu) {
        Write-Host "VRAM:         $VramGB GB ($VramMB MB)" -ForegroundColor White
        Write-Host "Driver:       $($Result.NvidiaDriverVersion) (nvidia-smi: $(if ($NvidiaSmiFound) { 'Ready' } else { 'Not in PATH' }))" -ForegroundColor White
        Write-Host "Acceleration: $GpuAccelerationStatus" -ForegroundColor Yellow
    } else {
        Write-Host "Acceleration: CPU only (No supported NVIDIA GPU detected)" -ForegroundColor Yellow
    }

    if ($MemoryWarning) {
        Write-Host "`n[NOTICE] $MemoryWarning" -ForegroundColor Yellow
    } else {
        Write-Host "`nSystem hardware meets recommended baseline for Qwen 2.5 Coder 14B." -ForegroundColor Green
    }
    Write-Host "========================================`n" -ForegroundColor Cyan
}

return $Result

