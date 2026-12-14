# Optional offline fallback for a disposable, freshly cloned project.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceProject)

$ErrorActionPreference = 'Stop'
$target = Split-Path -Parent $PSScriptRoot
if (Test-Path -LiteralPath (Join-Path $target Library)) {
    throw 'Use only in a new clone before the first Unity import.'
}
$expected = Get-Content (Join-Path $target Packages/packages-lock.json) -Raw | ConvertFrom-Json
$source = Get-Content (Join-Path $SourceProject Packages/packages-lock.json) -Raw | ConvertFrom-Json
$cache = Join-Path $SourceProject Library/PackageCache
$jobs = foreach ($name in 'com.vrmc.gltf','com.vrmc.vrm','com.tuyoogame.yooasset') {
    $pin = $expected.dependencies.$name
    $other = $source.dependencies.$name
    if (!$pin.hash -or $pin.hash -ne $other.hash -or $pin.version -ne $other.version -or $pin.source -ne 'git') {
        throw "Git dependency mismatch for $name."
    }
    $version = ($pin.version -split '#')[-1].TrimStart('v')
    $choices = @(Get-ChildItem -LiteralPath $cache -Directory -Filter "$name@*" | Where-Object {
        $meta = Get-Content (Join-Path $_.FullName package.json) -Raw | ConvertFrom-Json
        $meta.name -eq $name -and $meta.version -eq $version
    })
    $destination = Join-Path $target "Packages/$name"
    if ($choices.Count -ne 1 -or (Test-Path -LiteralPath $destination)) {
        throw "Missing or ambiguous source, or destination already exists for $name."
    }
    [pscustomobject]@{ Source = $choices[0].FullName; Destination = $destination; Pin = $pin.hash }
}
foreach ($job in $jobs) {
    Copy-Item -LiteralPath $job.Source -Destination $job.Destination -Recurse
    $job
}
