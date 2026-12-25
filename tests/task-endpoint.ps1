<#
.SYNOPSIS
    Checks run_agent_task's `endpoint` against a stand-in model server on this computer. No real model, no network.
.DESCRIPTION
    The task must go to the given address with the given key and model, need no api_config.json, and leave the key in no file and no output.
    Then a task whose stand-in model searches for a skill and loads it, the way a real model would.
#>
param([int]$Port = 18765, [int]$Context = 131072)
$ErrorActionPreference = "Stop"
$Kit = (Resolve-Path "$PSScriptRoot\..").Path
$Key = "TEST-KEY-" + [guid]::NewGuid().ToString("N")
$script:Failed = 0
function Check([bool]$ok, [string]$what) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:Failed++ } }

$MasterFile = Join-Path ([System.IO.Path]::GetTempPath()) "kit-master-$Port.json"
Remove-Item $MasterFile -ErrorAction SilentlyContinue
$server = Start-Job -ArgumentList $Port, $MasterFile {
    param($Port, $MasterFile)
    $l = [System.Net.HttpListener]::new(); $l.Prefixes.Add("http://localhost:$Port/"); $l.Start()
    while ($true) {
        $c = $l.GetContext()
        if ($c.Request.Url.AbsolutePath -eq "/stop") { $c.Response.Close(); $l.Stop(); return }
        if ($c.Request.Url.AbsolutePath -eq "/v1/master") { # Core's record of who the master is
            $record = if (Test-Path $MasterFile) { [System.IO.File]::ReadAllText($MasterFile) } else { '{"who":"local","remote":null}' }
            "CORE $($c.Request.Url.Query)"
            $b = [System.Text.Encoding]::UTF8.GetBytes($record)
            $c.Response.ContentType = "application/json"
            $c.Response.OutputStream.Write($b, 0, $b.Length); $c.Response.Close(); continue
        }
        $body = [System.IO.StreamReader]::new($c.Request.InputStream).ReadToEnd()
        $model = try { ($body | ConvertFrom-Json).model } catch { "" }
        "$($c.Request.HttpMethod) $($c.Request.Url.AbsolutePath) | $($c.Request.Headers['Authorization']) | $model | $($body.Length) characters"
        $c.Response.ContentType = "text/event-stream"
        # A goal with TRY-SKILLS: search with the shell tool, then load, then answer with what arrived.
        $call = $null; $answer = "STAND-IN ANSWER"
        if ($body.Contains("TRY-SKILLS") -and $body.Contains('"tools"')) {
            if ($body.Contains("SKILL-TEXT-ARRIVED")) { $answer = "THE SKILL WAS LOADED" }
            elseif ($body -match '"role":"tool".*?([A-Z]:[^"<>|]*?folding-cranes\\\\SKILL\.md)') { $call = @{ name = "read"; arguments = '{"path":"' + $matches[1] + '"}' } }
            elseif (-not $body.Contains('"role":"tool"')) { $call = @{ name = "shell"; arguments = '{"command":"portable-mcp --find-skill \"paper cranes\""}' } }
            "SKILLS-SEEN: " + [regex]::Match($body, "## Skills.{0,900}").Value
        }
        $text = 'data: {"id":"1","object":"chat.completion.chunk","model":"m","choices":[{"index":0,"delta":{"role":"assistant","content":"' + $answer + '"}}]}' + "`n`n" +
                'data: {"id":"1","object":"chat.completion.chunk","model":"m","choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":2,"total_tokens":7}}' + "`n`ndata: [DONE]`n`n"
        if ($call) {
            $delta = @{ role = "assistant"; tool_calls = @(@{ index = 0; id = "call_$([guid]::NewGuid().ToString('N').Substring(0, 8))"; type = "function"; function = $call }) }
            $text = "data: " + (@{ id = "1"; object = "chat.completion.chunk"; model = "m"; choices = @(@{ index = 0; delta = $delta }) } | ConvertTo-Json -Depth 9 -Compress) + "`n`n" +
                    'data: {"id":"1","object":"chat.completion.chunk","model":"m","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}' + "`n`ndata: [DONE]`n`n"
        }
        $b = [System.Text.Encoding]::UTF8.GetBytes($text)
        $c.Response.OutputStream.Write($b, 0, $b.Length); $c.Response.Close()
    }
}
$started = [DateTime]::UtcNow
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("kit-endpoint-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory $work | Out-Null
try {
    $exe = Join-Path $Kit "agent\bin\portable-mcp.exe"
    $src = Join-Path $Kit "scripts\src\PortableMcpServer.cs"
    if (-not (Test-Path $exe) -or (Get-Item $src).LastWriteTimeUtc -gt (Get-Item $exe).LastWriteTimeUtc) {
        & "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe "/out:$exe" /r:System.Web.Extensions.dll $src
        if ($LASTEXITCODE -ne 0) { throw "the MCP server does not compile" }
    }
    function Ask($endpoint, $extra = @{}, $Goal = "Say hello.") {
        $a = @{ goal = $Goal; workspace = $work; backend = "cloud"; timeout_sec = 90 }
        if ($endpoint) { $a.endpoint = $endpoint }
        foreach ($k in $extra.Keys) { $a[$k] = $extra[$k] }
        $lines = @(
            (@{ jsonrpc = "2.0"; id = 1; method = "initialize"; params = @{ protocolVersion = "2024-11-05"; capabilities = @{}; clientInfo = @{ name = "t"; version = "1" } } } | ConvertTo-Json -Depth 8 -Compress),
            (@{ jsonrpc = "2.0"; id = 2; method = "tools/call"; params = @{ name = "run_agent_task"; arguments = $a } } | ConvertTo-Json -Depth 8 -Compress))
        return ($lines | & $exe --kit-root $Kit | Out-String)
    }
    $good = @{ base_url = "http://localhost:$Port/v1"; api_key = $Key; model = "stand-in-model"; context_limit = $Context }
    $out = Ask $good @{ harness = "auto" }
    $seen = (Receive-Job $server | Out-String)
    "      requests: " + (($seen.Trim() -split "`r?`n" | ForEach-Object { ($_ -split " \| ")[-1] }) -join ", ")
    $largest = ($seen.Trim() -split "`r?`n" | ForEach-Object { [int](($_ -split " \| ")[-1] -replace " characters", "") } | Measure-Object -Maximum).Maximum
    Check ($largest -lt 40000) "an empty task leaves room to work, whatever skills this Windows user has (largest request: $largest characters)"
    Check ($out -match "STAND-IN ANSWER") "the answer comes from the given address"
    Check ($seen -match [regex]::Escape("| Bearer $Key | stand-in-model")) "it gets the given key and model"
    Check ($out -match 'task-endpoint') "the report says which kind of model did it"
    $where = @(Get-ChildItem -Path (Join-Path $Kit "agent"), (Join-Path $Kit "workspace"), (Join-Path $Kit "logs"), $work -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTimeUtc -ge $started -and $_.Length -lt 50MB -and $_.Extension -ne ".exe" } | Where-Object {
            $f = [System.IO.File]::Open($_.FullName, "Open", "Read", "ReadWrite, Delete")
            try { [System.IO.StreamReader]::new($f).ReadToEnd().Contains($Key) } finally { $f.Dispose() }
        })
    Check ($where.Count -eq 0) "the key is written to no file $($where.FullName -join ', ')"
    Check (-not $out.Contains($Key)) "and is not in the result"
    foreach ($bad in @(@{ base_url = "file:///c:/x"; api_key = $Key; model = "m" }, @{ base_url = "http://localhost:$Port/v1"; api_key = $Key })) {
        $r = Ask $bad
        Check ($r -match "endpoint needs" -and -not $r.Contains($Key)) "an unusable endpoint is refused before anything runs"
    }
    Check (-not (Receive-Job $server | Out-String).Trim()) "and nothing was sent for it"

    # With a remote master, a task that was given no address takes the one Core names.
    $keyFile = "$work-local.key"; Set-Content $keyFile $Key -Encoding ascii
    @{ who = "remote"; remote = @{ url = "http://localhost:$Port/v1"; key_file = $keyFile; model = "master-model"; context = $Context; module_context = 65536 } } |
        ConvertTo-Json -Compress | Set-Content $MasterFile -Encoding ascii
    $previousCore = $env:JARVIS_CORE_URL; $env:JARVIS_CORE_URL = "http://localhost:$Port"
    try {
        $out = Ask $null
        $seen = (Receive-Job $server | Out-String)
        Check ($seen -match "CORE \?module=agentic-dev-kit" -and $seen -match [regex]::Escape("| Bearer $Key | master-model")) "a task asks Core who the master is and uses it"
        Check (-not $out.Contains($Key)) "without showing its key"
        Remove-Item $MasterFile
        $null = Ask $null @{ backend = "local"; use_core = "standalone"; timeout_sec = 30; model = "no-such-model" }
        Check (-not ((Receive-Job $server | Out-String) -match "master-model")) "a local task never goes to it"
    } finally { $env:JARVIS_CORE_URL = $previousCore; Remove-Item $keyFile, $MasterFile -ErrorAction SilentlyContinue }
    $previousDirs = $env:PORTABLE_SKILL_DIRS; $env:PORTABLE_SKILL_DIRS = "$work-skills"
    foreach ($s in @("folding-cranes", "Fold paper cranes."), @("other-thing", "Something else.")) {
        New-Item -ItemType Directory "$work-skills\$($s[0])" | Out-Null
        "---`nname: $($s[0])`ndescription: $($s[1])`n---`nSKILL-TEXT-ARRIVED" | Set-Content "$work-skills\$($s[0])\SKILL.md" -Encoding utf8
    }
    try { $out = Ask $good @{ harness = "opencode" } "TRY-SKILLS: help me fold paper cranes." } finally { $env:PORTABLE_SKILL_DIRS = $previousDirs }
    $seen = (Receive-Job $server | Out-String)
    Check ($seen -match "SKILLS-SEEN: ## Skills" -and $seen -match "folding-cranes: Fold paper cranes" -and $seen -match "Names in [^:]+:[^:]+: other-thing") "a task starts with the fitting skill and the names of the others"
    Check ($out -match "THE SKILL WAS LOADED") "the model can search for a skill and load it"
} finally {
    try { Invoke-WebRequest "http://localhost:$Port/stop" -UseBasicParsing -TimeoutSec 5 | Out-Null } catch {} # Stop-Job alone waits two minutes for a listener
    Remove-Job $server -Force
    Remove-Item $work, "$work-skills" -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:Failed) { "$script:Failed failed"; exit 1 } else { "all passed" }
