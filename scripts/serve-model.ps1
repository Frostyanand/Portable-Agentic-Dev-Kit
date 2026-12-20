<#
.SYNOPSIS
    Run any model on demand, by path, through Jarvis Core.
.DESCRIPTION
    Jarvis Core owns the model runtime (Ollama binaries, GPU/RAM leases, worker lifecycle).
    This script is a thin client of Core's /v1/runtime/acquire so the kit (or anything that
    calls it) can serve a model that lives anywhere:
      -ModelsDir <dir>   an Ollama model store (manifests/ + blobs/), in or outside this kit
      -GgufPath  <file>  a raw .gguf; Core imports it once into -ModelsDir under -ModelTag
    Core leases an isolated worker, preloads the model into VRAM and this script prints ONE line:
      {"ok":true,"lease_id":"...","endpoint_url":"http://127.0.0.1:114xx","execution_mode":"gpu",
       "gpu_pct":100,"vram_mb":5110,"load_sec":12.5,...}
    Release with:  serve-model.ps1 -Release -LeaseId <id>
    (Standalone use without Core is still available through the kit's own launcher.)
.EXAMPLE
    serve-model.ps1 -ModelTag ornith-uncensored:9b -VramEstMb 5400
.EXAMPLE
    serve-model.ps1 -ModelTag my-model:q4 -ModelsDir D:\models\store -GgufPath D:\downloads\model.gguf
#>
[CmdletBinding()]
param(
    [string]$ModelTag = "",
    [string]$ModelsDir = "",
    [string]$GgufPath = "",
    [string]$Module = "agentic-dev-kit",
    [string]$Domain = "",
    [int]$NumCtx = 8192,
    [int]$Priority = 70,
    [int]$VramEstMb = 0,
    [ValidateSet("auto", "gpu", "gpu_cpu_offload", "cpu_ram")]
    [string]$RuntimePreference = "gpu",
    [int]$TtlSec = 1800,
    [string]$CoreUrl = "http://127.0.0.1:11440",
    [switch]$NoWarm,
    [switch]$Release,
    [string]$LeaseId = ""
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
[System.Net.WebRequest]::DefaultWebProxy = $null
if ($env:JARVIS_CORE_URL) { $CoreUrl = $env:JARVIS_CORE_URL }
$CoreUrl = $CoreUrl.TrimEnd('/')

function Out-Json($obj) { [Console]::Out.WriteLine(($obj | ConvertTo-Json -Compress -Depth 6)) }

function Invoke-Core([string]$Path, $Body, [int]$TimeoutSec = 30) {
    $req = [System.Net.HttpWebRequest]::Create("$CoreUrl$Path")
    $req.Method = "POST"; $req.Proxy = $null
    $req.Timeout = $TimeoutSec * 1000; $req.ReadWriteTimeout = $TimeoutSec * 1000
    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Compress -Depth 6))
    $req.ContentType = "application/json; charset=utf-8"; $req.ContentLength = $bytes.Length
    $s = $req.GetRequestStream(); $s.Write($bytes, 0, $bytes.Length); $s.Close()
    try { $resp = [System.Net.HttpWebResponse]$req.GetResponse() }
    catch [System.Net.WebException] { $resp = [System.Net.HttpWebResponse]$_.Exception.Response; if (-not $resp) { throw } }
    $sr = New-Object System.IO.StreamReader($resp.GetResponseStream()); $txt = $sr.ReadToEnd(); $sr.Close()
    $parsed = $null; try { $parsed = $txt | ConvertFrom-Json } catch {}
    return @{ status = [int]$resp.StatusCode; body = $parsed; raw = $txt }
}

try {
    try { $null = Invoke-RestMethod "$CoreUrl/health" -TimeoutSec 2 } catch { throw "Jarvis Core is not reachable at $CoreUrl (start it with core\START_CORE.bat)" }

    if ($Release) {
        if (-not $LeaseId) { throw "-Release needs -LeaseId" }
        $r = Invoke-Core "/v1/runtime/release" @{ lease_id = $LeaseId; reason = "caller_release" } 30
        Out-Json @{ ok = ($r.status -lt 300); lease_id = $LeaseId; status = $r.status }
        exit 0
    }
    if (-not $ModelTag) { throw "-ModelTag is required" }

    $payload = @{
        module = $Module; engine = "ollama"; model = $ModelTag
        num_ctx = $NumCtx; kv_cache_type = "q8_0"; flash_attention = $true; num_parallel = 1
        priority = $Priority; ttl_sec = $TtlSec
        runtime_preference = $RuntimePreference; allow_gpu_cpu_offload = $true; allow_cpu_fallback = $true
        preload = (-not $NoWarm)
    }
    if ($ModelsDir) { $payload.models_dir = [System.IO.Path]::GetFullPath($ModelsDir) }
    if ($GgufPath) {
        if (-not $ModelsDir) { throw "-GgufPath needs -ModelsDir (where Core keeps the imported model)" }
        $payload.gguf_path = [System.IO.Path]::GetFullPath($GgufPath)
    }
    if ($Domain) { $payload.domain = $Domain }
    if ($VramEstMb -gt 0) { $payload.vram_est_mb = $VramEstMb }

    $acq = Invoke-Core "/v1/runtime/acquire" $payload 900
    if ($acq.status -eq 409 -and $RuntimePreference -eq "gpu") {
        $payload.runtime_preference = "auto"
        $acq = Invoke-Core "/v1/runtime/acquire" $payload 900
    }
    if ($acq.status -ne 200 -or -not $acq.body -or -not $acq.body.ok) {
        $msg = if ($acq.body -and $acq.body.error) { $acq.body.error } else { $acq.raw }
        throw "Core lease failed ($($acq.status)): $msg"
    }
    $l = $acq.body
    $p = $l.preload
    if ($p -and -not $p.ok) { throw "Core leased $($l.lease_id) but the model failed to load: $($p.error)" }
    Out-Json @{
        ok = $true; lease_id = $l.lease_id; endpoint_url = $l.endpoint_url
        model = $(if ($l.base_model) { $l.base_model } else { $l.model })
        num_ctx = $l.num_ctx; execution_mode = $l.execution_mode; runtime_tier_reason = $l.runtime_tier_reason
        size_mb = $(if ($p) { $p.size_mb } else { 0 }); vram_mb = $(if ($p) { $p.vram_mb } else { 0 })
        gpu_pct = $(if ($p) { $p.gpu_pct } else { 0 }); load_sec = $(if ($p) { $p.load_sec } else { 0 })
    }
} catch {
    Out-Json @{ ok = $false; error = "$($_.Exception.Message)" }
    exit 1
}
