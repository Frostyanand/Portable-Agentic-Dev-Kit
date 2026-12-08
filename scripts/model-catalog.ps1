# Curated Top-10 Portable Model Catalog + Fast HuggingFace / Ollama Downloader
param(
    [double]$TotalRamGB = 16.0,
    [double]$VramGB = 0.0,
    [int]$Port = 11435,
    [switch]$NonInteractive,
    [string]$SelectIndexOrTag = ""
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path "$ScriptDir\..").Path
$RuntimeExe = Join-Path $ProjectRoot "runtime\ollama.exe"
$ModelsDir = Join-Path $ProjectRoot "models"
$ImportsDir = Join-Path $ModelsDir "imports"
$LogsDir = Join-Path $ProjectRoot "logs"
$StopScript = Join-Path $ScriptDir "stop.ps1"

if (-not (Test-Path $ImportsDir)) { New-Item -ItemType Directory -Path $ImportsDir -Force | Out-Null }
if (-not (Test-Path $LogsDir)) { New-Item -ItemType Directory -Path $LogsDir -Force | Out-Null }

function Get-Qwen25CoderTemplateBlock {
    return @'
TEMPLATE """{{- if .Suffix }}<|fim_prefix|>{{ .Prompt }}<|fim_suffix|>{{ .Suffix }}<|fim_middle|>
{{- else if .Messages }}
{{- if or .System .Tools }}<|im_start|>system
{{- if .System }}
{{ .System }}
{{- end }}
{{- if .Tools }}

# Tools

You may call one or more functions to assist with the user query.

You are provided with function signatures within <tools></tools> XML tags:
<tools>
{{- range .Tools }}
{"type": "function", "function": {{ .Function }}}
{{- end }}
</tools>

For each function call, return a json object with function name and arguments within <tool_call></tool_call> XML tags:
<tool_call>
{"name": <function-name>, "arguments": <args-json-object>}
</tool_call>
{{- end }}<|im_end|>
{{ end }}
{{- range $i, $_ := .Messages }}
{{- $last := eq (len (slice $.Messages $i)) 1 -}}
{{- if eq .Role "user" }}<|im_start|>user
{{ .Content }}<|im_end|>
{{ else if eq .Role "assistant" }}<|im_start|>assistant
{{- if .Content }}
{{ .Content }}
{{- else if .ToolCalls }}
{{- range .ToolCalls }}
<tool_call>
{"name": "{{ .Function.Name }}", "arguments": {{ .Function.Arguments }}}
</tool_call>
{{- end }}
{{- end }}{{ if not $last }}<|im_end|>
{{ end }}
{{- else if eq .Role "tool" }}<|im_start|>user
<tool_response>
{{ .Content }}
</tool_response><|im_end|>
{{ end }}
{{- if and (ne .Role "assistant") $last }}<|im_start|>assistant
{{ end }}
{{- end }}
{{- else }}
{{- if .System }}<|im_start|>system
{{ .System }}<|im_end|>
{{ end }}{{ if .Prompt }}<|im_start|>user
{{ .Prompt }}<|im_end|>
{{ end }}<|im_start|>assistant
{{ end }}{{ .Response }}{{ if .Response }}<|im_end|>{{ end }}"""
PARAMETER stop "<|im_start|>"
PARAMETER stop "<|im_end|>"
'@
}

function Get-CuratedModelCatalog {
    return @(
        [PSCustomObject]@{
            Index = 1
            Tag = "qwen2.5-coder:7b"
            Name = "Qwen2.5-Coder 7B (Q4_K_M)"
            SizeGB = 4.36
            MinRamGB = 8
            RecVramGB = 6
            Role = "Fast Coding Agent (~17 tok/s on 6GB GPU)"
            Method = "HF"
            Url = "https://huggingface.co/bartowski/Qwen2.5-Coder-7B-Instruct-GGUF/resolve/main/Qwen2.5-Coder-7B-Instruct-Q4_K_M.gguf?download=true"
            FileName = "Qwen2.5-Coder-7B-Instruct-Q4_K_M.gguf"
            TemplateType = "qwen25coder"
        },
        [PSCustomObject]@{
            Index = 2
            Tag = "qwen3.5:9b"
            Name = "Qwen3.5 9B (Q4_K_M, Latest Compact)"
            SizeGB = 5.29
            MinRamGB = 12
            RecVramGB = 8
            Role = "Latest Compact Hybrid Thinking + Tools"
            Method = "HF"
            Url = "https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/main/Qwen3.5-9B-Q4_K_M.gguf?download=true"
            FileName = "Qwen3.5-9B-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 3
            Tag = "qwen3.5:4b"
            Name = "Qwen3.5 4B (Q4_K_M, Ultra-Light)"
            SizeGB = 2.55
            MinRamGB = 8
            RecVramGB = 4
            Role = "Ultra-Fast 4-6GB VRAM Agent + Tools"
            Method = "HF"
            Url = "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/main/Qwen3.5-4B-Q4_K_M.gguf?download=true"
            FileName = "Qwen3.5-4B-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 4
            Tag = "qwen3:8b"
            Name = "Qwen3 8B (Q4_K_M)"
            SizeGB = 4.68
            MinRamGB = 10
            RecVramGB = 6
            Role = "Balanced Coding + Reasoning + Tools"
            Method = "HF"
            Url = "https://huggingface.co/unsloth/Qwen3-8B-GGUF/resolve/main/Qwen3-8B-Q4_K_M.gguf?download=true"
            FileName = "Qwen3-8B-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 5
            Tag = "qwen2.5-coder:14b"
            Name = "Qwen2.5-Coder 14B (Q4_K_M)"
            SizeGB = 8.37
            MinRamGB = 15
            RecVramGB = 12
            Role = "Reliable Multi-File Coding & Debugging"
            Method = "HF"
            Url = "https://huggingface.co/bartowski/Qwen2.5-Coder-14B-Instruct-GGUF/resolve/main/Qwen2.5-Coder-14B-Instruct-Q4_K_M.gguf?download=true"
            FileName = "Qwen2.5-Coder-14B-Instruct-Q4_K_M.gguf"
            TemplateType = "qwen25coder"
        },
        [PSCustomObject]@{
            Index = 6
            Tag = "qwen3:14b"
            Name = "Qwen3 14B (Q4_K_M)"
            SizeGB = 8.38
            MinRamGB = 15
            RecVramGB = 12
            Role = "Strong 14B Qwen3 Reasoning + Agent Tools"
            Method = "HF"
            Url = "https://huggingface.co/unsloth/Qwen3-14B-GGUF/resolve/main/Qwen3-14B-Q4_K_M.gguf?download=true"
            FileName = "Qwen3-14B-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 7
            Tag = "deepseek-r1-8b-qwen3:latest"
            Name = "DeepSeek-R1-0528-Qwen3 8B (Q4_K_M)"
            SizeGB = 4.68
            MinRamGB = 10
            RecVramGB = 6
            Role = "Math, Probability & Step-by-Step Chat"
            Method = "HF"
            Url = "https://huggingface.co/unsloth/DeepSeek-R1-0528-Qwen3-8B-GGUF/resolve/main/DeepSeek-R1-0528-Qwen3-8B-Q4_K_M.gguf?download=true"
            FileName = "DeepSeek-R1-0528-Qwen3-8B-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 8
            Tag = "devstral-small-2:24b"
            Name = "Devstral Small 2 24B (Q4_K_M)"
            SizeGB = 13.35
            MinRamGB = 24
            RecVramGB = 16
            Role = "Dedicated SWE Coding Agent (High-Spec)"
            Method = "HF"
            Url = "https://huggingface.co/unsloth/Devstral-Small-2-24B-Instruct-2512-GGUF/resolve/main/Devstral-Small-2-24B-Instruct-2512-Q4_K_M.gguf?download=true"
            FileName = "Devstral-Small-2-24B-Instruct-2512-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 9
            Tag = "qwen3-coder:30b-a3b"
            Name = "Qwen3-Coder 30B-A3B MoE (UD-Q4_K_XL)"
            SizeGB = 16.45
            MinRamGB = 24
            RecVramGB = 20
            Role = "Fast 30B MoE (~3B active) Coder (24GB+)"
            Method = "HF"
            Url = "https://huggingface.co/unsloth/Qwen3-Coder-30B-A3B-Instruct-GGUF/resolve/main/Qwen3-Coder-30B-A3B-Instruct-UD-Q4_K_XL.gguf?download=true"
            FileName = "Qwen3-Coder-30B-A3B-Instruct-UD-Q4_K_XL.gguf"
            TemplateType = "auto"
        },
                [PSCustomObject]@{
            Index = 10
            Tag = "qwen4:latest"
            Name = "Qwen4 35B-A3B MoE (Dec 2026 Flagship)"
            SizeGB = 36.0
            MinRamGB = 48
            RecVramGB = 36
            Role = "Flagship 1M-Ctx Workstation Hybrid MoE"
            Category = "Standard"
            Method = "OllamaPull"
            Url = "https://ollama.com/library/qwen4"
            FileName = ""
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 11
            Tag = "qwen3.5-rana:9b"
            Name = "Qwen3.5-9B RANA Abliterated (Q4_K_M)"
            SizeGB = 5.24
            MinRamGB = 12
            RecVramGB = 8
            Role = "[Uncensored] General Coding + Tools (RANA Ablation)"
            Category = "Uncensored"
            Method = "HF"
            Url = "https://huggingface.co/abliterant/Qwen3.5-9B-RANA-abliterated-GGUF/resolve/main/Qwen3.5-9B-RANA-abliterated-Q4_K_M.gguf?download=true"
            FileName = "Qwen3.5-9B-RANA-abliterated-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 12
            Tag = "omnicoder-abliterated:9b"
            Name = "Huihui OmniCoder 9B Abliterated (Q4_K_M)"
            SizeGB = 5.24
            MinRamGB = 12
            RecVramGB = 8
            Role = "[Uncensored] Agentic Coding Specialist (425K OpenCode Traj)"
            Category = "Uncensored"
            Method = "HF"
            Url = "https://huggingface.co/mradermacher/Huihui-OmniCoder-9B-abliterated-GGUF/resolve/main/Huihui-OmniCoder-9B-abliterated.Q4_K_M.gguf?download=true"
            FileName = "Huihui-OmniCoder-9B-abliterated.Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 13
            Tag = "izumxai-v6:9b"
            Name = "IzumxAI 9B v6 Cyber-Abliterated (Q4_K_M)"
            SizeGB = 5.24
            MinRamGB = 12
            RecVramGB = 8
            Role = "[Uncensored] Cybersecurity / Tool-Use Specialist"
            Category = "Uncensored"
            Method = "HF"
            Url = "https://huggingface.co/Izumx/IzumxAI-9B-v6/resolve/main/izumxai-9b-v6-Q4_K_M.gguf?download=true"
            FileName = "izumxai-9b-v6-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 14
            Tag = "ornith-uncensored:9b"
            Name = "Ornith 1.5 9B Uncensored (vonvonhero Q4_K_M)"
            SizeGB = 5.24
            MinRamGB = 12
            RecVramGB = 8
            Role = "[Uncensored] SWE/Terminal Coding Challenger"
            Category = "Uncensored"
            Method = "HF"
            Url = "https://huggingface.co/vonvonhero/Ornith-1.5-9B-Uncensored-GGUF/resolve/main/Ornith-1.5-9B-Uncensored-Q4_K_M.gguf?download=true"
            FileName = "Ornith-1.5-9B-Uncensored-Q4_K_M.gguf"
            TemplateType = "auto"
        },
        [PSCustomObject]@{
            Index = 15
            Tag = "cyber-ornith:9b"
            Name = "Cyber-Ornith 1.5 9B Obliterated v3 (Q4_K_M)"
            SizeGB = 5.24
            MinRamGB = 12
            RecVramGB = 8
            Role = "[Uncensored] Cyber / CLI / Function-Calling Specialist"
            Category = "Uncensored"
            Method = "HF"
            Url = "https://huggingface.co/DuoNeural/Cyber-Ornith-1.5-9B-OBLITERATED-GGUF/resolve/main/Cyber-Ornith-1.5-9B-OBLITERATED-Q4_K_M.gguf?download=true"
            FileName = "Cyber-Ornith-1.5-9B-OBLITERATED-Q4_K_M.gguf"
            TemplateType = "auto"
        }
    )
}

function Get-InstalledModelTagsSet {
    $set = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($root in @((Join-Path $ModelsDir "manifests-v2"), (Join-Path $ModelsDir "manifests"))) {
        if (-not (Test-Path $root)) { continue }
        Get-ChildItem -Path $root -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch "schema\.json" } | ForEach-Object {
            $rel = $_.FullName.Substring($root.Length).TrimStart("\/")
            $parts = $rel -split "[\\/]"
            if ($parts.Count -ge 4) {
                $tag = if ($parts[1] -eq "library") { "$($parts[2]):$($parts[3])" } else { "$($parts[1])/$($parts[2]):$($parts[3])" }
                [void]$set.Add($tag)
            }
            elseif ($parts.Count -ge 2) { [void]$set.Add(($parts[0..($parts.Count - 1)]) -join ":") }
        }
    }
    return $set
}

function Start-TempDownloadOllamaServer {
    param([int]$TargetPort = 11435, [bool]$AllowCloud = $false)
    $existing = Get-NetTCPConnection -LocalPort $TargetPort -State Listen -ErrorAction SilentlyContinue
    if ($existing) { return $null }

    $env:OLLAMA_MODELS = $ModelsDir
    $env:OLLAMA_HOST = "127.0.0.1:$TargetPort"
    if ($AllowCloud) { Remove-Item Env:\OLLAMA_NO_CLOUD -ErrorAction SilentlyContinue }
    else { $env:OLLAMA_NO_CLOUD = "1" }

    $outLog = Join-Path $LogsDir "catalog_server_stdout.log"
    $errLog = Join-Path $LogsDir "catalog_server_stderr.log"
    $proc = Start-Process -FilePath $RuntimeExe -ArgumentList "serve" -WorkingDirectory $ProjectRoot -RedirectStandardOutput $outLog -RedirectStandardError $errLog -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $res = (Invoke-WebRequest -Uri "http://127.0.0.1:$TargetPort/" -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop).Content
            if ($res -match "Ollama is running") { return $proc }
        } catch {}
        Start-Sleep -Seconds 1
    }
    if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
    throw "Timed out starting Ollama server on 127.0.0.1:$TargetPort for model registration."
}

function Invoke-ResumableDownload {
    param(
        [Parameter(Mandatory=$true)][string]$Url,
        [Parameter(Mandatory=$true)][string]$DestPath
    )
    $partPath = "$DestPath.part"
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12 -bor [System.Net.SecurityProtocolType]::Tls13
    $existingBytes = if (Test-Path $partPath) { (Get-Item $partPath).Length } else { [int64]0 }

    $req = [System.Net.HttpWebRequest]::Create($Url)
    $req.UserAgent = "PortableOllama/2.0"
    $req.Timeout = 30000
    $req.ReadWriteTimeout = 60000
    $req.AllowAutoRedirect = $true
    if ($existingBytes -gt 0) {
        $req.AddRange($existingBytes)
        Write-Host "  Resuming partial download from $([math]::Round($existingBytes / 1MB, 1)) MB..." -ForegroundColor Yellow
    }

    $resp = $null
    try {
        $resp = [System.Net.HttpWebResponse]$req.GetResponse()
    } catch [System.Net.WebException] {
        # If Range not satisfiable (416), restart clean
        if ($_.Exception.Response -and ([int]$_.Exception.Response.StatusCode -eq 416)) {
            $_.Exception.Response.Close()
            Remove-Item $partPath -Force -ErrorAction SilentlyContinue
            $existingBytes = 0
            $req = [System.Net.HttpWebRequest]::Create($Url)
            $req.UserAgent = "PortableOllama/2.0"
            $req.AllowAutoRedirect = $true
            $resp = [System.Net.HttpWebResponse]$req.GetResponse()
        } else {
            throw
        }
    }

    try {
        $totalBytes = if ($resp.StatusCode -eq [System.Net.HttpStatusCode]::PartialContent) {
            $existingBytes + $resp.ContentLength
        } else {
            if ($existingBytes -gt 0) { Remove-Item $partPath -Force -ErrorAction SilentlyContinue; $existingBytes = 0 }
            $resp.ContentLength
        }

        $mode = if ($existingBytes -gt 0) { [System.IO.FileMode]::Append } else { [System.IO.FileMode]::Create }
        $inStream = $resp.GetResponseStream()
        $outStream = [System.IO.File]::Open($partPath, $mode, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        $buf = New-Object byte[] 1048576
        $downloaded = $existingBytes
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $lastPrint = 0.0
        try {
            while (($read = $inStream.Read($buf, 0, $buf.Length)) -gt 0) {
                $outStream.Write($buf, 0, $read)
                $downloaded += $read
                $elapsed = $sw.Elapsed.TotalSeconds
                if ($elapsed - $lastPrint -ge 2.0) {
                    $lastPrint = $elapsed
                    $mbps = [math]::Round(($downloaded - $existingBytes) / 1MB / [math]::Max($elapsed, 0.1), 1)
                    if ($totalBytes -gt 0) {
                        $pct = [math]::Round(($downloaded * 100.0) / $totalBytes, 1)
                        Write-Host ("`r  Progress: {0}% ({1} / {2} MB) @ {3} MB/s   " -f $pct, [math]::Round($downloaded/1MB,1), [math]::Round($totalBytes/1MB,1), $mbps) -NoNewline -ForegroundColor Gray
                    } else {
                        Write-Host ("`r  Downloaded: {0} MB @ {1} MB/s   " -f [math]::Round($downloaded/1MB,1), $mbps) -NoNewline -ForegroundColor Gray
                    }
                }
            }
        } finally {
            $outStream.Close()
            $inStream.Close()
        }
        Write-Host "`n  Download complete: $([math]::Round($downloaded/1MB, 1)) MB in $([math]::Round($sw.Elapsed.TotalSeconds, 1))s." -ForegroundColor Green
    } finally {
        if ($resp) { $resp.Close() }
    }

    Move-Item -Path $partPath -Destination $DestPath -Force
}

function Install-ModelFromEntry {
    param(
        [PSCustomObject]$Entry,
        [int]$TargetPort = 11435
    )

    if (-not (Test-Path $RuntimeExe)) {
        throw "Portable Ollama runtime missing at $RuntimeExe. Run SETUP.bat first."
    }

    $startedProc = $null
    $tempGgufPath = $null
    $modelfilePath = $null

    try {
        if ($Entry.Method -eq "HF") {
            $tempGgufPath = Join-Path $ImportsDir $Entry.FileName
            Write-Host "`nDownloading $($Entry.Name) from HuggingFace CDN..." -ForegroundColor Cyan
            Write-Host "  URL : $($Entry.Url)" -ForegroundColor DarkGray
            Write-Host "  Dest: $tempGgufPath" -ForegroundColor DarkGray

            if (-not (Test-Path $tempGgufPath)) {
                Invoke-ResumableDownload -Url $Entry.Url -DestPath $tempGgufPath
            } else {
                Write-Host "  Found existing GGUF at $tempGgufPath; reusing it." -ForegroundColor Yellow
            }

            Write-Host "`nRegistering $($Entry.Tag) into portable models\ store..." -ForegroundColor Cyan
            $startedProc = Start-TempDownloadOllamaServer -TargetPort $TargetPort
            $env:OLLAMA_MODELS = $ModelsDir
            $env:OLLAMA_HOST = "127.0.0.1:$TargetPort"

            $modelfilePath = Join-Path $LogsDir ("Modelfile." + ($Entry.Tag -replace "[:/\\]", "_") + ".tmp")
            $mfLines = [System.Collections.Generic.List[string]]::new()
            $mfLines.Add("FROM `"$($tempGgufPath.Replace('\', '/'))`"")
            if ($Entry.TemplateType -eq "qwen25coder") {
                $mfLines.Add((Get-Qwen25CoderTemplateBlock))
            }
            $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
            [System.IO.File]::WriteAllText($modelfilePath, ($mfLines -join "`n") + "`n", $utf8NoBom)

            & $RuntimeExe create $Entry.Tag -f $modelfilePath
            if ($LASTEXITCODE -ne 0) { throw "ollama create $($Entry.Tag) failed ($LASTEXITCODE)." }

            # Remove temp GGUF after verifying Ollama registered blobs cleanly so disk isn't doubled
            $installedNow = (& $RuntimeExe list 2>&1) -join "`n"
            if ($installedNow -match [regex]::Escape(($Entry.Tag -split ':')[0])) {
                Remove-Item -Path $tempGgufPath -Force -ErrorAction SilentlyContinue
                Write-Host "Removed temporary GGUF (blobs cleanly stored inside models\blobs\)." -ForegroundColor DarkGray
            }
        } elseif ($Entry.Method -eq "OllamaPull") {
            Write-Host "`nPulling $($Entry.Tag) via Ollama CDN..." -ForegroundColor Cyan
            $startedProc = Start-TempDownloadOllamaServer -TargetPort $TargetPort -AllowCloud $true
            $env:OLLAMA_MODELS = $ModelsDir
            $env:OLLAMA_HOST = "127.0.0.1:$TargetPort"
            & $RuntimeExe pull $Entry.Tag
            if ($LASTEXITCODE -ne 0) { throw "ollama pull $($Entry.Tag) failed ($LASTEXITCODE)." }
        }
        Write-Host "`n[SUCCESS] $($Entry.Tag) is installed and ready for offline use!" -ForegroundColor Green
        return $Entry.Tag
    } finally {
        if ($modelfilePath -and (Test-Path $modelfilePath)) { Remove-Item -Path $modelfilePath -Force -ErrorAction SilentlyContinue }
        if ($startedProc) {
            & $StopScript -Port $TargetPort -ProxyPort ($TargetPort + 1) -Quiet
        }
    }
}

function Invoke-InteractiveModelCatalog {
    param(
        [double]$TotalRamGB = 16.0,
        [double]$VramGB = 0.0,
        [int]$Port = 11435
    )

    $catalog = Get-CuratedModelCatalog
    $installed = Get-InstalledModelTagsSet

    Write-Host "`n========================================================================" -ForegroundColor Cyan
    Write-Host "      CURATED PORTABLE MODEL CATALOG (STANDARD + UNCENSORED LAB)       " -ForegroundColor Green
    Write-Host "========================================================================" -ForegroundColor Cyan
    Write-Host " Detected Hardware: RAM=${TotalRamGB} GB | GPU VRAM=${VramGB} GB" -ForegroundColor DarkGray
    Write-Host "------------------------------------------------------------------------" -ForegroundColor DarkGray

    $printedUncensoredHeader = $false
    foreach ($c in $catalog) {
        if ($c.PSObject.Properties['Category'] -and $c.Category -eq "Uncensored" -and -not $printedUncensoredHeader) {
            Write-Host " --- Uncensored / Abliterated Research & Security Lab Models ---" -ForegroundColor Magenta
            $printedUncensoredHeader = $true
        }
        $isInst = $installed.Contains($c.Tag)
        $fitBadge = if ($isInst) { "[Installed]" }
                    elseif ($VramGB -ge $c.RecVramGB) { "[Fits GPU]" }
                    elseif ($TotalRamGB -ge $c.MinRamGB) { "[Hybrid CPU+GPU]" }
                    else { "[Needs $($c.MinRamGB)GB+ RAM]" }
        $color = if ($isInst) { "DarkGreen" }
                 elseif ($fitBadge -eq "[Fits GPU]") { "Green" }
                 elseif ($fitBadge -eq "[Hybrid CPU+GPU]") { "Yellow" }
                 else { "DarkGray" }

        $numStr = "[$($c.Index)]".PadLeft(4)
        $tagStr = $c.Tag.PadRight(26)
        $szStr  = ("$($c.SizeGB) GB").PadRight(8)
        $fitStr = $fitBadge.PadRight(18)
        Write-Host " $numStr " -NoNewline -ForegroundColor White
        Write-Host "$tagStr " -NoNewline -ForegroundColor $color
        Write-Host "$szStr " -NoNewline -ForegroundColor Gray
        Write-Host "$fitStr " -NoNewline -ForegroundColor $color
        Write-Host "$($c.Role)" -ForegroundColor DarkCyan
    }

    Write-Host "------------------------------------------------------------------------" -ForegroundColor DarkGray
    Write-Host "  [C] Custom Download (paste HuggingFace .gguf URL or Ollama tag)" -ForegroundColor Cyan
    Write-Host "  [B] Back / Cancel" -ForegroundColor DarkGray
    Write-Host "========================================================================" -ForegroundColor Cyan

    $pick = (Read-Host "Choose model to download [1-$($catalog.Count), C, B]").Trim()
    if ([string]::IsNullOrWhiteSpace($pick) -or $pick -match '^[Bb]$') { return $null }

    if ($pick -match '^[Cc]$') {
        $customInput = (Read-Host "Enter HuggingFace GGUF URL (https://...) OR Ollama tag (e.g. llama3.2:3b)").Trim()
        if ([string]::IsNullOrWhiteSpace($customInput)) { return $null }
        if ($customInput -match '^https?://') {
            $urlNoQuery = ($customInput -split '\?')[0]
            $fname = [System.IO.Path]::GetFileName($urlNoQuery)
            if (-not ($fname -match '\.gguf$')) { $fname = "custom-model.gguf" }
            $defaultTag = ([System.IO.Path]::GetFileNameWithoutExtension($fname).ToLower() -replace "[^a-z0-9_\-\.]", "-").Trim("-")
            $customTag = (Read-Host "Local model tag name [Default: $defaultTag]").Trim()
            if ([string]::IsNullOrWhiteSpace($customTag)) { $customTag = $defaultTag }
            $customEntry = [PSCustomObject]@{
                Tag = $customTag; Name = $fname; Method = "HF"; Url = $customInput; FileName = $fname; TemplateType = "auto"
            }
            return (Install-ModelFromEntry -Entry $customEntry -TargetPort $Port)
        } else {
            $customEntry = [PSCustomObject]@{
                Tag = $customInput; Name = $customInput; Method = "OllamaPull"; Url = ""; FileName = ""; TemplateType = "auto"
            }
            return (Install-ModelFromEntry -Entry $customEntry -TargetPort $Port)
        }
    }

    $idx = 0
    if ([int]::TryParse($pick, [ref]$idx) -and $idx -ge 1 -and $idx -le $catalog.Count) {
        $chosen = $catalog[$idx - 1]
        if ($TotalRamGB -lt $chosen.MinRamGB) {
            Write-Host "`n[WARNING] $($chosen.Name) recommends $($chosen.MinRamGB)+ GB RAM (detected $TotalRamGB GB)." -ForegroundColor Yellow
            $confirm = (Read-Host "Continue download anyway? (y/N)").Trim()
            if ($confirm -notmatch '^[Yy]') { return $null }
        }
        return (Install-ModelFromEntry -Entry $chosen -TargetPort $Port)
    }

    Write-Host "Invalid selection." -ForegroundColor Red
    return $null
}

function Invoke-CoreRescanIfAvailable {
    $parentDir = Split-Path -Parent $ProjectRoot
    $grandParentDir = if ($parentDir) { Split-Path -Parent $parentDir } else { "" }
    $coreExe = @((Join-Path $grandParentDir "core\bin\jarvis-core.exe"), (Join-Path $parentDir "core\bin\jarvis-core.exe"), (Join-Path $ProjectRoot "core\bin\jarvis-core.exe")) |
        Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $coreExe) { return }
    try { $null = & $coreExe scan 2>&1 } catch {}
    try {
        $null = Invoke-RestMethod -Uri "http://127.0.0.1:11440/v1/models/scan" -Method Post -ContentType "application/json" -Body "{}" -TimeoutSec 2 -ErrorAction SilentlyContinue
    } catch {}
}

function Import-DropInGgufsToStore {
    param([int]$TargetPort = 11435)
    $addedTags = [System.Collections.Generic.List[string]]::new()
    if (-not (Test-Path $ImportsDir)) { return $addedTags }
    $ggufs = @(Get-ChildItem -Path $ImportsDir -Filter "*.gguf" -File -ErrorAction SilentlyContinue)
    if ($ggufs.Count -eq 0) { return $addedTags }
    if (-not (Test-Path $RuntimeExe)) {
        Write-Host "  [WARN] Cannot auto-import GGUFs because runtime\ollama.exe is missing." -ForegroundColor Yellow
        return $addedTags
    }

    $installedNow = Get-InstalledModelTagsSet
    $startedProc = $null
    try {
        foreach ($gf in $ggufs) {
            $cleanName = ([System.IO.Path]::GetFileNameWithoutExtension($gf.Name).ToLower() -replace "[^a-z0-9_\-\.]", "-").Trim("-")
            if ([string]::IsNullOrWhiteSpace($cleanName)) { $cleanName = "imported" }
            $customTag = "custom-${cleanName}:latest"
            $shortTag = "custom-${cleanName}"
            if ($installedNow.Contains($customTag) -or $installedNow.Contains($shortTag)) {
                Write-Host "  [SKIP] '$shortTag' from $($gf.Name) already connected in models\ store." -ForegroundColor DarkGreen
                continue
            }

            Write-Host "`n[IMPORT] Detected drop-in model: models\imports\$($gf.Name)" -ForegroundColor Cyan
            if (-not $startedProc) {
                $startedProc = Start-TempDownloadOllamaServer -TargetPort $TargetPort
            }
            $env:OLLAMA_MODELS = $ModelsDir
            $env:OLLAMA_HOST = "127.0.0.1:$TargetPort"

            $mfPath = Join-Path $LogsDir ("Modelfile." + ($shortTag -replace "[:/\\]", "_") + ".tmp")
            $mfLines = [System.Collections.Generic.List[string]]::new()
            $mfLines.Add("FROM `"$($gf.FullName.Replace('\', '/'))`"")
            if ($gf.Name -match "qwen2\.5|qwen-2\.5") {
                $mfLines.Add((Get-Qwen25CoderTemplateBlock))
            }
            $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
            [System.IO.File]::WriteAllText($mfPath, ($mfLines -join "`n") + "`n", $utf8NoBom)

            try {
                & $RuntimeExe create $shortTag -f $mfPath
                if ($LASTEXITCODE -ne 0) {
                    Write-Host "  [WARN] Failed to register $($gf.Name) via ollama create ($LASTEXITCODE)." -ForegroundColor Yellow
                    continue
                }
            } finally {
                if (Test-Path $mfPath) { Remove-Item $mfPath -Force -ErrorAction SilentlyContinue }
            }

            $listOut = (& $RuntimeExe list 2>&1) -join "`n"
            if ($listOut -match [regex]::Escape($shortTag)) {
                Remove-Item -Path $gf.FullName -Force -ErrorAction SilentlyContinue
                [void]$installedNow.Add($customTag)
                [void]$addedTags.Add($customTag)
                Write-Host "  [NEW MODEL ADDED] Registered '$customTag' from $($gf.Name) and connected to Portable Kit!" -ForegroundColor Green
            }
        }
    } finally {
        if ($startedProc) {
            & $StopScript -Port $TargetPort -ProxyPort ($TargetPort + 1) -Quiet
        }
    }

    if ($addedTags.Count -gt 0) {
        Invoke-CoreRescanIfAvailable
        Write-Host "  [CONNECTED] Core & MCP index refreshed for newly added model(s)." -ForegroundColor Cyan
    }
    return $addedTags
}

function Invoke-SetupModelManager {
    param(
        [double]$TotalRamGB = 16.0,
        [double]$VramGB = 0.0,
        [int]$Port = 11435,
        [string[]]$JustImportedTags = @()
    )

    if ($JustImportedTags.Count -gt 0) {
        Write-Host "`n================================================================" -ForegroundColor Green
        Write-Host "  NEW MODEL ADDED: $($JustImportedTags -join ', ')" -ForegroundColor Green
        Write-Host "================================================================" -ForegroundColor Green
    }

    while ($true) {
        $installed = Get-InstalledModelTagsSet
        Write-Host "`nInstalled models in portable models\ store ($($installed.Count)):" -ForegroundColor White
        if ($installed.Count -eq 0) {
            Write-Host "  (none yet)" -ForegroundColor Yellow
            Write-Host "`nChoose how to set up models:" -ForegroundColor Cyan
            Write-Host "  [M] Choose & download a model from our curated Top-10 list / Custom URL" -ForegroundColor White
            Write-Host "  [L] Add later (drop any .gguf into models\imports\ and re-run SETUP.bat)" -ForegroundColor DarkYellow
            Write-Host "  [E] End setup without downloading models right now" -ForegroundColor DarkGray
            $ans = (Read-Host "Select [M/L/E, Default: M]").Trim()
            if ([string]::IsNullOrWhiteSpace($ans) -or $ans -match '^[Mm]$') {
                $added = Invoke-InteractiveModelCatalog -TotalRamGB $TotalRamGB -VramGB $VramGB -Port $Port
                if ($added) { Invoke-CoreRescanIfAvailable }
                continue
            } elseif ($ans -match '^[Ll]$') {
                Write-Host "  [TIP] Download any .gguf model later, drop it into:" -ForegroundColor Cyan
                Write-Host "        $ImportsDir" -ForegroundColor White
                Write-Host "        Then re-run SETUP.bat - dependencies will be skipped and the new model auto-connected!" -ForegroundColor Gray
                break
            } else {
                break
            }
        } else {
            foreach ($t in ($installed | Sort-Object)) {
                Write-Host "  - $t" -ForegroundColor Green
            }
            Write-Host ""
            $ans = (Read-Host "Add another model from our list, or end setup? [A = Add from list / L = Add later info / E = End setup (Default: E)]").Trim()
            if ($ans -match '^[Aa]$') {
                $added = Invoke-InteractiveModelCatalog -TotalRamGB $TotalRamGB -VramGB $VramGB -Port $Port
                if ($added) {
                    Write-Host "`n  [NEW MODEL ADDED] '$added' is now installed and connected!" -ForegroundColor Green
                    Invoke-CoreRescanIfAvailable
                }
                continue
            } elseif ($ans -match '^[Ll]$') {
                Write-Host "  [TIP] Drop any .gguf into $ImportsDir and re-run SETUP.bat anytime." -ForegroundColor Cyan
                break
            } else {
                break
            }
        }
    }
}

# Support direct CLI invocation when not dot-sourced
if ($MyInvocation.InvocationName -ne '.') {
    if ($NonInteractive -and $SelectIndexOrTag) {
        $cat = Get-CuratedModelCatalog
        $entry = $cat | Where-Object { "$($_.Index)" -eq $SelectIndexOrTag -or $_.Tag -eq $SelectIndexOrTag } | Select-Object -First 1
        if (-not $entry) { throw "Model catalog entry not found: $SelectIndexOrTag" }
        Install-ModelFromEntry -Entry $entry -TargetPort $Port
    } elseif (-not $NonInteractive) {
        Invoke-InteractiveModelCatalog -TotalRamGB $TotalRamGB -VramGB $VramGB -Port $Port
    }
}
