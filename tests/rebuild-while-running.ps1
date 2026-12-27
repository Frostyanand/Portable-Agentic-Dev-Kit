<#
.SYNOPSIS
    Checks that the launcher can rebuild one of its programs while the old copy is running, as Jarvis's tool server is.
.DESCRIPTION
    Uses the launcher's own Ensure-CSharpBinary on a small program in a temporary folder. No model, no network.
#>
$ErrorActionPreference = "Stop"
$script:Failed = 0
function Check([bool]$ok, [string]$what) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:Failed++ } }

$launcher = (Resolve-Path "$PSScriptRoot\..\scripts\cloud-launcher.ps1").Path
$ast = [System.Management.Automation.Language.Parser]::ParseFile($launcher, [ref]$null, [ref]$null)
$fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq "Ensure-CSharpBinary" }, $true)
Invoke-Expression $fn.Extent.Text

$dir = Join-Path ([System.IO.Path]::GetTempPath()) ("kit-rebuild-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $dir | Out-Null
$src = Join-Path $dir "p.cs"; $exe = Join-Path $dir "p.exe"
$code = 'class P { static void Main(string[] a) { if (a.Length > 0) System.Threading.Thread.Sleep(60000); else System.Console.Write("VERSION"); } }'
$running = $null
try {
    Set-Content $src ($code -replace "VERSION", "one")
    Ensure-CSharpBinary -ExePath $exe -SrcPath $src -Label "p" | Out-Null
    Check ((& $exe) -eq "one") "a missing program is built"

    $running = Start-Process $exe -ArgumentList "hold" -PassThru -WindowStyle Hidden
    Start-Sleep -Milliseconds 500
    Set-Content $src ($code -replace "VERSION", "two")
    (Get-Item $src).LastWriteTimeUtc = (Get-Date).ToUniversalTime().AddSeconds(5)
    $err = ""
    try { Ensure-CSharpBinary -ExePath $exe -SrcPath $src -Label "p" | Out-Null } catch { $err = "$_" }
    Check ($err -eq "") "rebuilding while the old copy runs does not fail $err"
    Check ((& $exe) -eq "two") "the new version is what starts next"
    Check (-not $running.HasExited) "the running copy is left alone"

    Set-Content $src "this is not C#"
    (Get-Item $src).LastWriteTimeUtc = (Get-Date).ToUniversalTime().AddSeconds(10)
    $err = ""
    try { Ensure-CSharpBinary -ExePath $exe -SrcPath $src -Label "p" *> $null } catch { $err = "$_" }
    Check ($err -like "Failed to compile*") "source that does not compile is still reported"
    Check ((& $exe) -eq "two") "and the last good program stays"
} finally {
    if ($running -and -not $running.HasExited) { Stop-Process -Id $running.Id -Force; $running.WaitForExit() }
    Start-Sleep -Milliseconds 300
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:Failed) { "$script:Failed FAILED"; exit 1 } else { "ALL PASS" }
