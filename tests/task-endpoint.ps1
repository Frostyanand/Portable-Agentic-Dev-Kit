<#
.SYNOPSIS
    Checks run_agent_task's `endpoint` against a stand-in model server on this computer. No real model, no network.
.DESCRIPTION
    The task must go to the given address with the given key and model, need no api_config.json, and leave the key in no file and no output.
#>
param([int]$Port = 18765, [int]$Context = 131072)
$ErrorActionPreference = "Stop"
$Kit = (Resolve-Path "$PSScriptRoot\..").Path
$Key = "TEST-KEY-" + [guid]::NewGuid().ToString("N")
$script:Failed = 0
function Check([bool]$ok, [string]$what) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:Failed++ } }

$server = Start-Job -ArgumentList $Port {
    param($Port)
    $l = [System.Net.HttpListener]::new(); $l.Prefixes.Add("http://localhost:$Port/"); $l.Start()
    while ($true) {
        $c = $l.GetContext()
        if ($c.Request.Url.AbsolutePath -eq "/stop") { $c.Response.Close(); $l.Stop(); return }
        $body = [System.IO.StreamReader]::new($c.Request.InputStream).ReadToEnd()
        $model = try { ($body | ConvertFrom-Json).model } catch { "" }
        "$($c.Request.HttpMethod) $($c.Request.Url.AbsolutePath) | $($c.Request.Headers['Authorization']) | $model | $($body.Length) characters"
        $c.Response.ContentType = "text/event-stream"
        $text = 'data: {"id":"1","object":"chat.completion.chunk","model":"m","choices":[{"index":0,"delta":{"role":"assistant","content":"STAND-IN ANSWER"}}]}' + "`n`n" +
                'data: {"id":"1","object":"chat.completion.chunk","model":"m","choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":2,"total_tokens":7}}' + "`n`ndata: [DONE]`n`n"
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
    function Ask($endpoint, $extra = @{}) {
        $a = @{ goal = "Say hello."; workspace = $work; backend = "cloud"; timeout_sec = 90; endpoint = $endpoint } + $extra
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
    Check ($largest -lt 80000) "an empty task leaves room to work, whatever skills this Windows user has (largest request: $largest characters)"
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
} finally {
    try { Invoke-WebRequest "http://localhost:$Port/stop" -UseBasicParsing -TimeoutSec 5 | Out-Null } catch {} # Stop-Job alone waits two minutes for a listener
    Remove-Job $server -Force
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:Failed) { "$script:Failed failed"; exit 1 } else { "all passed" }
