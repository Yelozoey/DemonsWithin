# Installs only an existing, locally built worker into this project's Unity cache.
# Selection stays off on first use. Existing selections are preserved on upgrades.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string] $Worker,
    [Parameter(Mandatory=$true)][string] $Bundle
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$source = (Resolve-Path -LiteralPath $Worker).ProviderPath
$base = (Resolve-Path -LiteralPath $Bundle).ProviderPath
$blob = '183715c435899236895da3869489cc30ac241476b4971a20285b1a462818a5b4'
$abi = '8831BE8F308BFDD5971A56412814A7EEBCE2DFC4D504B7944E1A676799313C3E'
if ((Split-Path -Leaf $source) -ne 'DuelInference.exe' -or
    !(Test-Path -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt'))) {
    throw 'Use the normal DuelInference.exe from this project, never the training-only capture executable.'
}
if ((Get-FileHash -LiteralPath (Join-Path $base 'lib/ollama/libllama.dll')).Hash -ne $abi -or
    (Get-FileHash -LiteralPath (Join-Path $base "models/blobs/sha256-$blob")).Hash -ne $blob) {
    throw 'Wrong model or llama.cpp ABI'
}
$cache = Join-Path $project 'Library/DuelInference'
$settings = Join-Path $project 'UserSettings/DuelInference.json'
$target = Join-Path $cache 'DuelInference.exe'
$hash = (Get-FileHash -LiteralPath $source).Hash
$cfg = [ordered]@{bundle=$base; workerSha256=$hash; choice=''; adapterSha256=''}
if (Test-Path -LiteralPath $settings) {
    $old = Get-Content -Raw -LiteralPath $settings -Encoding UTF8 | ConvertFrom-Json
    $cfg.choice = [string]$old.choice
    $cfg.adapterSha256 = [string]$old.adapterSha256
}
[void][IO.Directory]::CreateDirectory($cache)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $settings))
if (!(Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $target).Hash -ne $hash) {
    Copy-Item -LiteralPath $source -Destination $target -Force
}
if ((Get-FileHash -LiteralPath $target).Hash -ne $hash) { throw 'Worker copy failed' }
[IO.File]::WriteAllText($settings, ($cfg | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
Write-Output "Unity editor only: $target $hash"
