<#
.SYNOPSIS
    Checks the skill search of the MCP server: find_skill, use_skill, and the suggestions the launcher adds to a task.
.DESCRIPTION
    Works offline on skills made for the test. With -Quality it also runs tests\skill-search-cases.txt on the skills of this Windows user
    and reports how often a fitting skill is found.
#>
param([switch]$Quality, [switch]$ShowMisses, [string[]]$Sets = @("tune", "check", "fresh"))
$ErrorActionPreference = "Stop"
$Sets = @($Sets -split ",")
$OutputEncoding = [System.Text.UTF8Encoding]::new($false); [Console]::OutputEncoding = $OutputEncoding
$Kit = (Resolve-Path "$PSScriptRoot\..").Path
$script:Failed = 0
function Check([bool]$ok, [string]$what) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:Failed++ } }

$exe = Join-Path $Kit "agent\bin\portable-mcp.exe"; $src = Join-Path $Kit "scripts\src\PortableMcpServer.cs"
New-Item -ItemType Directory -Force (Split-Path $exe) | Out-Null
if (-not (Test-Path $exe) -or (Get-Item $src).LastWriteTimeUtc -gt (Get-Item $exe).LastWriteTimeUtc) {
    & "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe "/out:$exe" /r:System.Web.Extensions.dll $src
    if ($LASTEXITCODE -ne 0) { throw "the MCP server does not compile" }
}
# Runs the calls in one server and returns the text of each answer.
function Invoke-Tools([object[]]$Calls, [string]$Workspace = $Kit) {
    $i = 0
    $lines = $Calls | ForEach-Object { $i++; @{ jsonrpc = "2.0"; id = $i; method = "tools/call"; params = @{ name = $_[0]; arguments = $_[1] } } | ConvertTo-Json -Depth 8 -Compress }
    @($lines | & $exe --kit-root $Kit --workspace $Workspace | ForEach-Object { ($_ | ConvertFrom-Json).result.content[0].text })
}
function Get-Names([string]$text) { @([regex]::Matches($text, '(?m)^- ([^:\s]+):') | ForEach-Object { $_.Groups[1].Value }) }

function Get-First([string]$text) { @(Get-Names $text) + '' | Select-Object -First 1 }

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("kit-skills-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
$utf8 = [System.Text.UTF8Encoding]::new($false)
function New-Skill([string]$root, [string]$folder, [string]$text) {
    New-Item -ItemType Directory -Force "$root\$folder" | Out-Null
    [System.IO.File]::WriteAllText("$root\$folder\SKILL.md", $text, $utf8)
}
$previous = $env:PORTABLE_SKILL_DIRS
try {
    $lib = "$tmp\library"
    New-Skill $lib "pdf-tools" "---`nname: pdf-tools`ndescription: `"Read, fill and merge PDF files.`"`n---`n# PDF`nUse scripts/fill.py.`n"
    New-Item -ItemType Directory "$lib\pdf-tools\scripts" | Out-Null; "x" | Set-Content "$lib\pdf-tools\scripts\fill.py"
    New-Skill $lib "sheets" "---`nname: sheets`ndescription: >-`n  Edit spreadsheets (.xlsx)`n  and their formulas.`n---`n# Sheets`n"
    New-Skill $lib "vague" "---`nname: vague`ndescription: `"Use when working with vague tasks.`"`n---`n# Kubernetes rollout`nHow to roll back a Kubernetes deployment.`n"
    New-Skill $lib "long" ("---`nname: long`ndescription: Glassblowing guide.`n---`nSTART " + ("gr$([char]0xFC)n 'quoted' <b> line of text`n" * 2500) + "THE-END")
    New-Skill $lib "private" "---`nname: private`ndescription: Zeppelin secrets.`ndisable-model-invocation: true`n---`nx"
    New-Skill $lib "group\nested" "---`nname: nested`ndescription: Beekeeping calendar.`n---`nx"
    New-Skill $lib "no-header" "# Origami`nFolding paper cranes.`n"
    New-Skill "$tmp\work\.agents\skills" "sheets" "---`nname: sheets`ndescription: Spreadsheet rules of this project.`n---`nPROJECT VERSION"
    $env:PORTABLE_SKILL_DIRS = "$lib;$tmp\does-not-exist"

    $a = Invoke-Tools @(
        @("find_skill", @{ query = "fill in a pdf form" }), @("find_skill", @{ query = "spreadsheet formulas" }), @("find_skill", @{ query = "roll back kubernetes" }),
        @("find_skill", @{ query = "beekeeping" }), @("find_skill", @{ query = "origami" }), @("find_skill", @{ query = "zeppelin secrets" }),
        @("find_skill", @{ query = "qqqq wwww" }), @("find_skill", @{ query = "" }), @("find_skill", @{ query = "PDFs" }))
    Check ((Get-First $a[0]) -eq "pdf-tools") "a search finds the skill by what it does"
    Check ((Get-First $a[1]) -eq "sheets" -and $a[1] -match "Edit spreadsheets \(\.xlsx\) and their formulas") "a description over several lines is read whole"
    Check ((Get-First $a[2]) -eq "vague") "a skill with an empty phrase as description is found by its text"
    Check ((Get-First $a[3]) -eq "nested") "skills in sub-folders are found"
    Check ((Get-First $a[4]) -eq "no-header") "and skills without a header"
    Check ((Get-Names $a[5]) -notcontains "private") "a skill that models may not start is left out"
    Check ($a[6] -match "No skill" -and -not (Get-Names $a[6])) "no match says so"
    Check ($a[7] -match "query") "an empty search explains what is missing"
    Check ((Get-First $a[8]) -eq "pdf-tools") "plural and capital letters do not matter"
    Check (($a | Measure-Object Length -Maximum).Maximum -lt 1500) "every answer is short"

    $b = Invoke-Tools @(@("use_skill", @{ name = "pdf-tools" }), @("use_skill", @{ name = "long" }), @("use_skill", @{ name = "..\..\secret" }),
        @("use_skill", @{ name = "pdf-tool" }), @("use_skill", @{ name = "PDF-Tools" }), @("use_skill", @{ name = "private" }))
    Check ($b[0] -match "Use scripts/fill\.py" -and $b[0] -notmatch "description:") "use_skill gives the instructions without the header"
    Check ($b[0].Contains("$lib\pdf-tools") -and $b[0] -match "scripts[\\/]fill\.py") "and names the folder and its files"
    Check ($b[1].Length -lt 21000 -and $b[1] -match "part=2") "a long skill comes in parts"
    Check ($b[1].Contains("gr$([char]0xFC)n 'quoted' <b>")) "special characters arrive unchanged"
    $rest = 2..6 | ForEach-Object { , @("use_skill", @{ name = "long"; part = $_ }) }
    $parts = Invoke-Tools $rest
    $joined = ($b[1] + ($parts -join ""))
    Check (([regex]::Matches($joined, "gr$([char]0xFC)n 'quoted' <b> line of text")).Count -ge 2495 -and $joined.Contains("THE-END")) "all parts together are the whole skill"
    Check ($parts[-1] -match "no part" ) "a part after the end says so"
    Check ($b[2] -match "No skill named" ) "a path is not accepted as a name"
    Check ($b[3] -match "No skill named" -and (Get-Names $b[3]) -contains "pdf-tools") "a wrong name gets the closest ones"
    Check ($b[4] -match "Use scripts/fill\.py") "capital letters in the name do not matter"
    Check ($b[5] -match "No skill named") "a skill that models may not start is not loaded"

    $c = @(Invoke-Tools @(, @("use_skill", @{ name = "sheets" })) "$tmp\work")
    Check ($c[0] -match "PROJECT VERSION") "a skill of the project wins over one with the same name"

    $hint = "Please fill in the pdf form" | & $exe --kit-root $Kit --suggest-skills | Out-String
    Check ((Get-Names $hint) -contains "pdf-tools" -and $hint.Contains("$lib\pdf-tools\SKILL.md")) "a task starts with the skills that fit it and their files"
    $list = [regex]::Match($hint, "(?m)^Names in (.+): (.+)$")
    $names = @($list.Groups[2].Value.Trim() -split ", ")
    Check ($names -contains "sheets" -and $names -notcontains "pdf-tools" -and $hint -notmatch "private") "and the names of the others, each once"
    Check (@($names | Where-Object { -not (Test-Path (Join-Path $list.Groups[1].Value "$_\SKILL.md")) }).Count -eq 0) "every name leads to its file"
    $two = "Please fill in the pdf form" | & $exe --kit-root $Kit --workspace "$tmp\work" --suggest-skills | Out-String
    Check ($two.Contains("Names in $tmp\work\.agents\skills: sheets") -and [regex]::Matches($two, "\bsheets\b").Count -eq 1) "skills of the project are listed with their own folder"
    $found = & $exe --workspace "$tmp\work" --find-skill "roll back kubernetes" | Out-String
    Check ($found.Contains("$lib\vague\SKILL.md")) "the search works as a command too and gives the file"
    $file = Invoke-Tools @(@("find_skill", @{ query = "Delete the empty line in main.ts" }), @("find_skill", @{ query = "Read invoice.pdf" }))
    Check ($file[0] -match "No skill") "the ending of a code file is not a search word"
    Check ((Get-First $file[1]) -eq "pdf-tools") "but the ending of a document is"
    New-Skill $lib "nextjs-routes" "---`nname: nextjs-routes`ndescription: Routing rules.`n---`nx"
    $js = @(Invoke-Tools @(, @("find_skill", @{ query = "Add a page to our Next.js site" })))
    Check ((Get-First $js[0]) -eq "nextjs-routes") "Next.js is a name, not a code file"
    $none = "Say hello." | & $exe --kit-root $Kit --suggest-skills | Out-String
    Check (-not (Get-Names $none) -and $none -match "(?m)^Names in .*\bpdf-tools\b") "a task that needs none gets only the names"
    1..300 | ForEach-Object { New-Skill "$tmp\many" "some-longer-skill-name-$_" "---`ndescription: Number $_.`n---`nx" }
    $env:PORTABLE_SKILL_DIRS = "$tmp\many"
    $many = "Say hello." | & $exe --kit-root $Kit --suggest-skills | Out-String
    Check ($many.Length -lt 600 -and $many -match "300 skills" -and $many -match "--find-skill") "a large collection is only counted, and searched when needed"
    $env:PORTABLE_SKILL_DIRS = "$tmp\does-not-exist"
    $d = @(Invoke-Tools @(, @("find_skill", @{ query = "pdf" })))
    Check ($d[0] -match "No skill" -and -not ("pdf" | & $exe --kit-root $Kit --suggest-skills | Out-String).Trim()) "a computer without skills works too"
} finally {
    $env:PORTABLE_SKILL_DIRS = $previous
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

if ($Quality) {
    $cases = Get-Content "$PSScriptRoot\skill-search-cases.txt" -Encoding UTF8 | Where-Object { $_ -and $_ -notmatch "^#" } | ForEach-Object {
        $p = $_ -split " \| "; [pscustomobject]@{ Set = $p[0]; Task = $p[1]; Good = @($p[2].Trim() -split "\s+") } } | Where-Object { $Sets -contains $_.Set }
    $found = Invoke-Tools @($cases | ForEach-Object { , @("find_skill", @{ query = $_.Task }) })
    $clock = [System.Diagnostics.Stopwatch]::StartNew(); $times = @()
    for ($i = 0; $i -lt $cases.Count; $i++) {
        $clock.Restart(); $s = $cases[$i].Task | & $exe --kit-root $Kit --suggest-skills | Out-String; $times += $clock.ElapsedMilliseconds
        $names = @(Get-Names $found[$i]); $hints = @(Get-Names $s)
        $cases[$i] | Add-Member Found (@($names | Where-Object { $cases[$i].Good -contains $_ }).Count -gt 0)
        $cases[$i] | Add-Member First ($names.Count -gt 0 -and $cases[$i].Good -contains $names[0])
        $cases[$i] | Add-Member Hinted (@($hints | Where-Object { $cases[$i].Good -contains $_ }).Count -gt 0)
        $cases[$i] | Add-Member Hints $hints; $cases[$i] | Add-Member Names $names
    }
    foreach ($set in $Sets) {
        $yes = @($cases | Where-Object { $_.Set -eq $set -and $_.Good[0] -ne "-" }); $no = @($cases | Where-Object { $_.Set -eq $set -and $_.Good[0] -eq "-" })
        "{0,-5}  find_skill: {1}/{2} (first place {3})   suggested at the start: {4}/{2}   wrongly suggested: {5}/{6}" -f $set, @($yes | Where-Object Found).Count, $yes.Count,
            @($yes | Where-Object First).Count, @($yes | Where-Object Hinted).Count, @($no | Where-Object { $_.Hints.Count }).Count, $no.Count
    }
    "suggestions take {0} ms on average" -f [int]($times | Measure-Object -Average).Average
    if ($ShowMisses) {
        $cases | Where-Object { ($_.Good[0] -ne "-" -and (-not $_.Found -or -not $_.Hinted)) -or ($_.Good[0] -eq "-" -and $_.Hints.Count) } |
            ForEach-Object { "  [$($_.Set)] $($_.Task)`n      found: $($_.Names -join ', ')`n      hints: $($_.Hints -join ', ')" }
    }
}
if ($script:Failed) { "$script:Failed failed"; exit 1 } else { "all passed" }
