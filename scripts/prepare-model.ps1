<#
.SYNOPSIS
    Discovers, verifies, and extracts an existing Ollama model into the portable models repository.
.DESCRIPTION
    Inspects the local Ollama installation's model repository, parses the requested model manifest,
    identifies all required layers and config blobs, verifies their presence, and copies them
    to the portable project structure without modifying the source.
.PARAMETER ModelTag
    The Ollama model tag to extract (default: "qwen2.5-coder:14b").
.PARAMETER SourceModelsDir
    Optional custom source directory. If omitted, checks $env:OLLAMA_MODELS or "$env:USERPROFILE\.ollama\models".
.PARAMETER TargetModelsDir
    Target models folder inside the portable project. Defaults to "<ProjectRoot>\models".
#>
[CmdletBinding()]
param (
    [string]$ModelTag = "qwen2.5-coder:14b",
    [string]$SourceModelsDir = "",
    [string]$TargetModelsDir = ""
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path

if (-not $TargetModelsDir) {
    $TargetModelsDir = Join-Path $ProjectRoot "models"
}

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "   OLLAMA PORTABLE MODEL PREPARATION    " -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "Target Model: $ModelTag" -ForegroundColor Yellow

# Step 1: Resolve Source Directory
if (-not $SourceModelsDir) {
    if ($env:OLLAMA_MODELS -and (Test-Path $env:OLLAMA_MODELS)) {
        $SourceModelsDir = $env:OLLAMA_MODELS
        Write-Host "Found source via OLLAMA_MODELS: $SourceModelsDir" -ForegroundColor Green
    } else {
        $DefaultDir = Join-Path $env:USERPROFILE ".ollama\models"
        if (Test-Path $DefaultDir) {
            $SourceModelsDir = $DefaultDir
            Write-Host "Found source via default location: $SourceModelsDir" -ForegroundColor Green
        } else {
            Write-Error "Could not locate Ollama model repository. Checked '$DefaultDir' and OLLAMA_MODELS."
            exit 1
        }
    }
} else {
    if (-not (Test-Path $SourceModelsDir)) {
        Write-Error "Specified SourceModelsDir does not exist: $SourceModelsDir"
        exit 1
    }
}

# Step 2: Parse Model Tag & Locate Manifest
# Tags can be formatted as: "model", "model:tag", or "registry/library/model:tag"
$Registry = "registry.ollama.ai"
$Library = "library"
$ModelName = ""
$Tag = "latest"

if ($ModelTag -match "^((?<registry>[^/:]+)/)?((?<library>[^/:]+)/)?(?<model>[^/:]+)(:(?<tag>.+))?$") {
    if ($Matches.registry) { $Registry = $Matches.registry }
    if ($Matches.library) { $Library = $Matches.library }
    if ($Matches.model) { $ModelName = $Matches.model }
    if ($Matches.tag) { $Tag = $Matches.tag }
} else {
    Write-Error "Invalid model tag format: $ModelTag"
    exit 1
}

$ManifestRelPath = Join-Path "manifests" (Join-Path $Registry (Join-Path $Library (Join-Path $ModelName $Tag)))
$SourceManifestPath = Join-Path $SourceModelsDir $ManifestRelPath

Write-Host "Looking for manifest at: $SourceManifestPath" -ForegroundColor Gray

if (-not (Test-Path $SourceManifestPath)) {
    Write-Error "Model manifest not found at '$SourceManifestPath'. Please verify that '$ModelTag' is downloaded."
    exit 1
}

Write-Host "Manifest located successfully!" -ForegroundColor Green

# Step 3: Parse Manifest and Identify Blobs
try {
    $ManifestContent = Get-Content -Path $SourceManifestPath -Raw | ConvertFrom-Json
} catch {
    Write-Error "Failed to parse manifest JSON: $_"
    exit 1
}

$BlobsToCopy = [System.Collections.Generic.List[PSCustomObject]]::new()

# Config blob
if ($ManifestContent.config -and $ManifestContent.config.digest) {
    $Digest = $ManifestContent.config.digest
    $BlobFilename = $Digest -replace ":", "-"
    $BlobSize = $ManifestContent.config.size
    $BlobsToCopy.Add([PSCustomObject]@{
        Role = "config"
        Digest = $Digest
        Filename = $BlobFilename
        ExpectedSize = $BlobSize
    })
}

# Layer blobs
if ($ManifestContent.layers) {
    foreach ($Layer in $ManifestContent.layers) {
        $Digest = $Layer.digest
        $BlobFilename = $Digest -replace ":", "-"
        $BlobSize = $Layer.size
        $Role = if ($Layer.mediaType) { $Layer.mediaType -replace "application/vnd.ollama.image.", "" } else { "layer" }
        $BlobsToCopy.Add([PSCustomObject]@{
            Role = $Role
            Digest = $Digest
            Filename = $BlobFilename
            ExpectedSize = $BlobSize
        })
    }
}

Write-Host "Referenced blobs identified: $($BlobsToCopy.Count)" -ForegroundColor Cyan
foreach ($b in $BlobsToCopy) {
    $SizeMB = [math]::Round($b.ExpectedSize / 1MB, 2)
    Write-Host " - [$($b.Role)] $($b.Filename) ($SizeMB MB)" -ForegroundColor Gray
}

# Step 4: Verify Source Blobs Exist
$SourceBlobsDir = Join-Path $SourceModelsDir "blobs"
$MissingBlobs = @()
foreach ($b in $BlobsToCopy) {
    $SrcBlobPath = Join-Path $SourceBlobsDir $b.Filename
    if (-not (Test-Path $SrcBlobPath)) {
        $MissingBlobs += $b.Filename
    } else {
        $ActualSize = (Get-Item $SrcBlobPath).Length
        if ($b.ExpectedSize -gt 0 -and $ActualSize -ne $b.ExpectedSize) {
            Write-Warning "Blob size mismatch for $($b.Filename): Expected $($b.ExpectedSize) bytes, found $ActualSize bytes. Model may still be downloading!"
            $MissingBlobs += $b.Filename
        }
    }
}

if ($MissingBlobs.Count -gt 0) {
    Write-Error "Missing or incomplete blobs detected ($($MissingBlobs.Count)). Aborting copy."
    exit 1
}

Write-Host "All source blobs verified and complete." -ForegroundColor Green

# Step 5: Copy Manifest and Blobs to Target
$TargetManifestDir = Split-Path -Parent (Join-Path $TargetModelsDir $ManifestRelPath)
if (-not (Test-Path $TargetManifestDir)) {
    New-Item -ItemType Directory -Path $TargetManifestDir -Force | Out-Null
}
$TargetManifestPath = Join-Path $TargetModelsDir $ManifestRelPath

Write-Host "Copying manifest to $TargetManifestPath..." -ForegroundColor Yellow
Copy-Item -Path $SourceManifestPath -Destination $TargetManifestPath -Force

$TargetBlobsDir = Join-Path $TargetModelsDir "blobs"
if (-not (Test-Path $TargetBlobsDir)) {
    New-Item -ItemType Directory -Path $TargetBlobsDir -Force | Out-Null
}

$TotalBytesToCopy = ($BlobsToCopy | Measure-Object -Property ExpectedSize -Sum).Sum
$TotalMB = [math]::Round($TotalBytesToCopy / 1MB, 2)
Write-Host "Copying $($BlobsToCopy.Count) blobs (Total: $TotalMB MB)..." -ForegroundColor Yellow

$BlobIndex = 0
foreach ($b in $BlobsToCopy) {
    $BlobIndex++
    $SrcBlobPath = Join-Path $SourceBlobsDir $b.Filename
    $DstBlobPath = Join-Path $TargetBlobsDir $b.Filename

    if (Test-Path $DstBlobPath) {
        $ExistingSize = (Get-Item $DstBlobPath).Length
        if ($ExistingSize -eq $b.ExpectedSize) {
            Write-Host "[$BlobIndex/$($BlobsToCopy.Count)] Skipping existing blob: $($b.Filename)" -ForegroundColor DarkGray
            continue
        }
    }

    $SizeMB = [math]::Round($b.ExpectedSize / 1MB, 2)
    Write-Host "[$BlobIndex/$($BlobsToCopy.Count)] Copying $($b.Role): $($b.Filename) ($SizeMB MB)..." -ForegroundColor Cyan
    Copy-Item -Path $SrcBlobPath -Destination $DstBlobPath -Force
}

# Step 6: Post-Copy Validation
Write-Host "`nValidating target portable repository..." -ForegroundColor Yellow
if (-not (Test-Path $TargetManifestPath)) {
    Write-Error "Target manifest missing after copy!"
    exit 1
}

$AllValid = $true
foreach ($b in $BlobsToCopy) {
    $DstBlobPath = Join-Path $TargetBlobsDir $b.Filename
    if (-not (Test-Path $DstBlobPath)) {
        Write-Error "Blob missing in target: $($b.Filename)"
        $AllValid = $false
    } else {
        $CopiedSize = (Get-Item $DstBlobPath).Length
        if ($CopiedSize -ne $b.ExpectedSize) {
            Write-Error "Blob size mismatch in target: $($b.Filename) (Expected $($b.ExpectedSize), got $CopiedSize)"
            $AllValid = $false
        }
    }
}

if (-not $AllValid) {
    Write-Error "Target repository verification failed."
    exit 1
}

Write-Host "========================================" -ForegroundColor Green
Write-Host " Model '$ModelTag' successfully packaged! " -ForegroundColor Green
Write-Host " Location: $TargetModelsDir" -ForegroundColor Green
Write-Host " Total Size: $TotalMB MB" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Green

