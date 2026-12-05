# Downloader for Qwen 2.5 Math and DeepSeek R1 7B GGUF models into the user's Downloads\models folder
param (
    [string]$TargetDir = (Join-Path $env:USERPROFILE "Downloads\models")
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $TargetDir)) {
    New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
}

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " DOWNLOADING REASONING & MATH MODELS TO DOWNLOADS FOLDER    " -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "Target Directory: $TargetDir" -ForegroundColor White
Write-Host ""

$models = @(
    @{
        Name = "DeepSeek-R1-Distill-Qwen-7B-Q4_K_M.gguf"
        Url  = "https://huggingface.co/unsloth/DeepSeek-R1-Distill-Qwen-7B-GGUF/resolve/main/DeepSeek-R1-Distill-Qwen-7B-Q4_K_M.gguf"
        ExpectedSize = 4683073248
        Desc = "DeepSeek R1 Distill Qwen 7B (State-of-the-Art Reasoning & Math)"
    },
    @{
        Name = "Qwen2.5-Math-7B-Instruct-Q4_K_M.gguf"
        Url  = "https://huggingface.co/bartowski/Qwen2.5-Math-7B-Instruct-GGUF/resolve/main/Qwen2.5-Math-7B-Instruct-Q4_K_M.gguf"
        ExpectedSize = 4683074272
        Desc = "Qwen 2.5 Math 7B Instruct (Mathematical Reasoning & Statistics)"
    }
)

function Download-ModelFile {
    param (
        [hashtable]$ModelInfo,
        [string]$DestinationDir
    )

    $destPath = Join-Path $DestinationDir $ModelInfo.Name
    $partPath = "$destPath.part"

    Write-Host "------------------------------------------------------------" -ForegroundColor Cyan
    Write-Host "Model: $($ModelInfo.Desc)" -ForegroundColor Yellow
    Write-Host "File:  $($ModelInfo.Name)" -ForegroundColor White
    Write-Host "URL:   $($ModelInfo.Url)" -ForegroundColor DarkGray
    Write-Host "Size:  $([math]::Round($ModelInfo.ExpectedSize / 1GB, 2)) GB" -ForegroundColor Gray

    # Check if complete file already exists
    if (Test-Path $destPath) {
        $existingSize = (Get-Item $destPath).Length
        if ($existingSize -eq $ModelInfo.ExpectedSize) {
            Write-Host "[ALREADY DOWNLOADED] File exists and size matches perfectly. Skipping." -ForegroundColor Green
            return
        } else {
            Write-Host "[NOTICE] Existing file size mismatch ($existingSize vs $($ModelInfo.ExpectedSize)). Re-downloading..." -ForegroundColor Yellow
            Remove-Item -Path $destPath -Force -ErrorAction SilentlyContinue
        }
    }

    $existingPartBytes = 0
    if (Test-Path $partPath) {
        $existingPartBytes = (Get-Item $partPath).Length
        Write-Host "Resuming partial download from byte $existingPartBytes ($([math]::Round($existingPartBytes / 1MB, 1)) MB already downloaded)..." -ForegroundColor Cyan
    }

    $req = [System.Net.HttpWebRequest]::Create($ModelInfo.Url)
    $req.Method = "GET"
    $req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) PortableOllama/1.0"
    $req.AllowAutoRedirect = $true
    $req.Timeout = 600000

    if ($existingPartBytes -gt 0) {
        $req.AddRange([int64]$existingPartBytes)
    }

    $resp = $req.GetResponse()
    $totalBytesToDownload = $resp.ContentLength
    $stream = $resp.GetResponseStream()

    $fileMode = if ($existingPartBytes -gt 0) { [System.IO.FileMode]::Append } else { [System.IO.FileMode]::Create }
    $fileStream = [System.IO.File]::Open($partPath, $fileMode, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)

    $bufferSize = 4MB
    $buffer = New-Object byte[] $bufferSize
    $downloadedThisSession = 0
    $lastReport = [System.Diagnostics.Stopwatch]::StartNew()
    $sessionSw = [System.Diagnostics.Stopwatch]::StartNew()

    try {
        while ($true) {
            $bytesRead = $stream.Read($buffer, 0, $bufferSize)
            if ($bytesRead -le 0) { break }

            $fileStream.Write($buffer, 0, $bytesRead)
            $downloadedThisSession += $bytesRead

            if ($lastReport.ElapsedMilliseconds -gt 2000) {
                $totalDone = $existingPartBytes + $downloadedThisSession
                $pct = [math]::Round(($totalDone / $ModelInfo.ExpectedSize) * 100, 1)
                $speedMBs = [math]::Round(($downloadedThisSession / 1MB) / [math]::Max(0.001, $sessionSw.Elapsed.TotalSeconds), 1)
                $doneGB = [math]::Round($totalDone / 1GB, 2)
                $totalGB = [math]::Round($ModelInfo.ExpectedSize / 1GB, 2)
                Write-Host "  Progress: $pct% ($doneGB / $totalGB GB @ $speedMBs MB/s)" -ForegroundColor White
                $lastReport.Restart()
            }
        }
    } finally {
        $fileStream.Flush()
        $fileStream.Close()
        $stream.Close()
        $resp.Close()
    }

    $finalPartSize = (Get-Item $partPath).Length
    if ($finalPartSize -ge $ModelInfo.ExpectedSize) {
        Move-Item -Path $partPath -Destination $destPath -Force
        Write-Host "[SUCCESS] Download completed and verified: $destPath ($([math]::Round((Get-Item $destPath).Length / 1GB, 2)) GB)" -ForegroundColor Green
    } else {
        Write-Warning "Download paused or incomplete: $finalPartSize of $($ModelInfo.ExpectedSize) bytes. Can be resumed."
    }
}

$index = 1
$totalModels = $models.Count
foreach ($m in $models) {
    Write-Host "`n[$index/$totalModels] Processing $($m.Name)..." -ForegroundColor Yellow
    Download-ModelFile -ModelInfo $m -DestinationDir $TargetDir
    $index++
}

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host " ALL MODEL DOWNLOADS COMPLETE!                              " -ForegroundColor Green
Write-Host " Location: $TargetDir                                       " -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Get-ChildItem -Path $TargetDir | Select-Object Name, @{N='SizeGB';E={[math]::Round($_.Length/1GB, 2)}}, LastWriteTime
