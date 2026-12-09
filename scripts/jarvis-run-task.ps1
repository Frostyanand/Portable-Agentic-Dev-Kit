param(
    [Parameter(Mandatory=$true)]
    [string]$Goal,
    [string]$Model = "qwen3.5:9b",
    [string]$TaskId = "",
    [string]$Workspace = "",
    [string]$CoreUrl = "http://127.0.0.1:11440",
    [ValidateSet("Auto", "Core", "Standalone")]
    [string]$RuntimeProvider = "Auto",
    [ValidateSet("auto", "gpu", "gpu_cpu_offload", "cpu_ram", "wait")]
    [string]$RuntimePreference = "auto",
    [int]$WaitTimeoutSec = 30,
    [switch]$KeepWarm
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$KitRoot = (Resolve-Path "$ScriptDir\..").Path
$ParentDir = Split-Path -Parent $KitRoot
$GrandParentDir = if ($ParentDir) { Split-Path -Parent $ParentDir } else { "" }
$OuterWorkspaces = @($GrandParentDir, $ParentDir) | Where-Object { $_ -and (Test-Path (Join-Path $_ "workspaces")) } | Select-Object -First 1
$WorkspacesRoot = if ($OuterWorkspaces) { Join-Path $OuterWorkspaces "workspaces\agentic-dev-kit" } else { Join-Path $KitRoot "workspace\mcp_tasks" }

if ([string]::IsNullOrWhiteSpace($TaskId)) {
    $TaskId = "task-" + (Get-Date).ToString("yyyyMMdd-HHmmss") + "-" + ([guid]::NewGuid().ToString("N").Substring(0, 4))
} else {
    $TaskId = ($TaskId.Trim() -replace '[^a-zA-Z0-9._-]', '-').Trim('-')
}

$TaskRoot = Join-Path $WorkspacesRoot $TaskId
$WorkDir = if ([string]::IsNullOrWhiteSpace($Workspace)) { Join-Path $TaskRoot "work" } else { [System.IO.Path]::GetFullPath($Workspace) }
$MetaDir = Join-Path $TaskRoot "meta"
$TmpDir = Join-Path $TaskRoot "tmp"
$MetaJson = Join-Path $MetaDir "launch_meta.json"
$ReportJson = Join-Path $MetaDir "task_report.json"

foreach ($d in @($WorkDir, $MetaDir, $TmpDir)) {
    if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
}

$launcher = Join-Path $ScriptDir "launcher.ps1"
$argsList = @{
    Mode = "LOCAL"
    LaunchTarget = "Agent"
    ModelTag = $Model
    TargetDir = $WorkDir
    RuntimeProvider = $RuntimeProvider
    RuntimePreference = $RuntimePreference
    WaitTimeoutSec = $WaitTimeoutSec
    CoreUrl = $CoreUrl
    MemoryDirOverride = $MetaDir
    TempDirOverride = $TmpDir
    ResultMetaPath = $MetaJson
    TaskId = $TaskId
    Prompt = $Goal
}
if ($KeepWarm) {
    $argsList["ReuseWarmServices"] = $true
    $argsList["KeepWarmOnExit"] = $true
}

$before = @{}
Get-ChildItem -Path $WorkDir -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
    $before[$_.FullName] = "$($_.LastWriteTimeUtc.Ticks):$($_.Length)"
}

& $launcher @argsList
$exitCode = $LASTEXITCODE

$changed = @()
Get-ChildItem -Path $WorkDir -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
    $sig = "$($_.LastWriteTimeUtc.Ticks):$($_.Length)"
    if (-not $before.ContainsKey($_.FullName) -or $before[$_.FullName] -ne $sig) {
        $changed += $_.FullName.Substring($WorkDir.Length).TrimStart('\', '/')
    }
}

$launchMeta = if (Test-Path $MetaJson) { Get-Content $MetaJson -Raw | ConvertFrom-Json } else { $null }
$report = [ordered]@{
    ok = ($exitCode -eq 0)
    task_id = $TaskId
    model = $Model
    runtime_mode = if ($launchMeta) { $launchMeta.runtime_mode } else { "core-leased" }
    core_lease = $launchMeta
    workspace = $WorkDir
    memory_dir = $MetaDir
    exit_code = $exitCode
    changed_files = $changed
}
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
[System.IO.File]::WriteAllText($ReportJson, ($report | ConvertTo-Json -Depth 8), $utf8NoBom)
Write-Output "`n=== JARVIS TASK REPORT ==="
Write-Output ($report | ConvertTo-Json -Depth 8)
exit $exitCode
