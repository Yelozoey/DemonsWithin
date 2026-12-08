param(
    [Parameter(Mandatory)][string]$BuildRoot,
    [Parameter(Mandatory)][string]$ListenAddress,
    [Parameter(Mandatory)][string]$Subnet,
    [Parameter(Mandatory)][string]$OllamaExecutable,
    [Parameter(Mandatory)][string]$ModelsDirectory,
    [Parameter(Mandatory)][string]$PythonExecutable,
    [string]$LogDirectory = (Join-Path $env:LOCALAPPDATA 'DemonsWithin/Web/logs'),
    [string]$ContentRoot,
    [string]$ContentKey,
    [string]$TelemetryDatabase,
    [int]$Port = 8770,
    [int]$OllamaPort = 11701
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $BuildRoot).Path
$ollama = (Resolve-Path -LiteralPath $OllamaExecutable).Path
$models = (Resolve-Path -LiteralPath $ModelsDirectory).Path
$python = (Resolve-Path -LiteralPath $PythonExecutable).Path
if (!(Test-Path -LiteralPath (Join-Path $root 'index.html') -PathType Leaf)) {
    throw 'The build folder must contain index.html.'
}
if ($Port -eq $OllamaPort -or (Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
        Where-Object LocalPort -in @($Port, $OllamaPort))) {
    throw 'One of the Web service ports is already in use.'
}
& $python (Join-Path $PSScriptRoot 'prepare_page.py') $root
if ($LASTEXITCODE -ne 0) { throw 'Could not prepare the Unity Web page.' }
New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null
$worker = Start-Process -FilePath $ollama -ArgumentList 'serve' -WorkingDirectory (Split-Path $ollama) `
    -Environment @{
        OLLAMA_HOST = "127.0.0.1:$OllamaPort"
        OLLAMA_MODELS = $models
        OLLAMA_NO_CLOUD = '1'
        OLLAMA_NUM_PARALLEL = '1'
        OLLAMA_CONTEXT_LENGTH = '2048'
        OLLAMA_MAX_LOADED_MODELS = '1'
        OLLAMA_KEEP_ALIVE = '-1'
        OLLAMA_NOPRUNE = '1'
    } -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $LogDirectory 'ollama.log') `
    -RedirectStandardError (Join-Path $LogDirectory 'ollama-errors.log')
$serverArgs = @('"{0}"' -f (Join-Path $PSScriptRoot 'serve.py')) + @(
    '--root', ('"{0}"' -f $root), '--host', $ListenAddress, '--subnet', $Subnet,
    '--port', $Port, '--ollama-port', $OllamaPort
)
foreach ($option in @(
    @{ Name = '--content-root'; Path = $ContentRoot },
    @{ Name = '--content-key'; Path = $ContentKey },
    @{ Name = '--telemetry-db'; Path = $TelemetryDatabase }
)) {
    if ($option.Path) { $serverArgs += @($option.Name, ('"{0}"' -f (Resolve-Path -LiteralPath $option.Path).Path)) }
}
try {
    $server = Start-Process -FilePath $python -ArgumentList $serverArgs -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $LogDirectory 'web.log') `
        -RedirectStandardError (Join-Path $LogDirectory 'web-errors.log')
    [pscustomobject]@{ Url = "http://${ListenAddress}:$Port/"; WebPid = $server.Id; OllamaPid = $worker.Id }
} catch {
    if (!$worker.HasExited) { Stop-Process -Id $worker.Id }
    throw
}
