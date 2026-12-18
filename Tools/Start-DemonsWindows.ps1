[CmdletBinding()]
param([string]$OllamaPath, [string]$GamePath = (Join-Path $PSScriptRoot 'DemonsWithin.exe'), [switch]$ServiceOnly)
$ErrorActionPreference = 'Stop'
$base = 'http://127.0.0.1:11434'
$model = 'qwen2.5:1.5b'
function Get-DemonsWindowsModels {
    try { return Invoke-RestMethod -Uri "$base/api/tags" -TimeoutSec 2 }
    catch { return $null }
}
$tags = Get-DemonsWindowsModels
if (!$tags) {
    $paths = @($OllamaPath, $env:DEMONS_OLLAMA_EXE, (Get-Command ollama.exe -ErrorAction SilentlyContinue).Source,
        "$env:LOCALAPPDATA/Programs/Ollama/ollama.exe", "$env:ProgramFiles/Ollama/ollama.exe",
        "$env:LOCALAPPDATA/DemonsWithin/Builds/BloodMoonPauseOffline/Ollama/ollama.exe")
    $app = $paths | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if (!$app) { throw 'Ollama missing. Run Tools/Setup-Development.ps1 or supply -OllamaPath.' }
    $previous = $env:OLLAMA_HOST
    try {
        $env:OLLAMA_HOST = '127.0.0.1:11434'
        Start-Process -FilePath $app -ArgumentList 'serve' -WindowStyle Hidden | Out-Null
    } finally { $env:OLLAMA_HOST = $previous }
    for ($i=0; !$tags -and $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 500
        $tags = Get-DemonsWindowsModels
    }
}
if (!$tags) { throw 'Ollama is unavailable on loopback port 11434.' }
if ($model -notin $tags.models.name) { throw "Ollama is missing $model. Use the development setup script." }
$body = @{model=$model;stream=$false;keep_alive='15m';prompt='Reply with one word: ready';options=@{num_predict=6;temperature=0}} | ConvertTo-Json
$answer = Invoke-RestMethod -Uri "$base/api/generate" -Method Post -ContentType 'application/json' -Body $body -TimeoutSec 90
if (!$answer.done -or !$answer.response) { throw 'Ollama did not return text.' }
Write-Host "$model on 11434 responded: $($answer.response)"
if (!$ServiceOnly) {
    if (!(Test-Path -LiteralPath $GamePath -PathType Leaf)) { throw 'Supply the Windows build using -GamePath.' }
    $oldPort = $env:DEMONS_BUNDLED_OLLAMA_PORT
    try {
        $env:DEMONS_BUNDLED_OLLAMA_PORT = '11434'
        Start-Process -FilePath $GamePath -WorkingDirectory (Split-Path -Parent (Resolve-Path -LiteralPath $GamePath).Path)
    } finally { $env:DEMONS_BUNDLED_OLLAMA_PORT = $oldPort }
}
