# Builds the isolated Windows x64 Qwen worker without modifying the Unity project.
# Headers from https://github.com/ggml-org/llama.cpp/tree/6c01da627
# Supply the source checkout root or a flat directory of these seven headers.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Includes,
    [Parameter(Mandatory=$true)][string]$Destination,
    [switch]$CaptureFeatures,
    [string]$VisualStudio = '',
    [string]$WindowsSdk = "${env:ProgramFiles(x86)}\Windows Kits\10"
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Includes = (Resolve-Path -LiteralPath $Includes).ProviderPath
$headerDirs = @($Includes, "$Includes\include", "$Includes\ggml\include")
# These headers define structures passed by value to libllama.dll. Check the
# signatures even if a developer has another SDK in an inherited INCLUDE path.
$checksums = @{
    'llama.h' = 'F07FFBABD3FBE9EF21D97B4D4CE8328D9C2A123CCBF5266F04A3146D70CE4F91'
    'ggml.h' = '590E00A522B8791235353A8C7388D67FF2FE929554F1834C58528B82AFD67392'
    'ggml-alloc.h' = 'D114067F9099C4A0E2BBC0625C676D4894D9CF0EA27168EE072C7DE0E71BB51D'
    'ggml-backend.h' = '34464DA4B46314C710CD634626578C6F2A6811431D41EDDAF5E8AA77082FEA2A'
    'ggml-cpu.h' = '316279E004CDEB8E6EF78599ACB602BF79A8ABDF897FED9FD1914808C1518C6E'
    'ggml-opt.h' = '3586DE1BC8A934B5C72339E2B6937B0641E8F149B512231E666F67DE0736EEA2'
    'gguf.h' = 'E56714AAB702E5CE62EE587A409643C08F7E93E8FBB77F48EF7CC85075F96FA4'
}
$sha = [Security.Cryptography.SHA256]::Create()
try {
    foreach ($header in $checksums.Keys) {
        $found = $false
        foreach ($folder in $headerDirs) {
            $path = Join-Path $folder $header
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { continue }
            $found = $true
            $source = [IO.File]::ReadAllText($path).Replace([string][char]13, '')
            $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($source))).Replace('-', '')
            if ($digest -ne $checksums[$header]) { throw "Wrong ABI header: $path. Use llama.cpp 6c01da627." }
        }
        if (!$found) { throw "Missing header: $header" }
    }
} finally { $sha.Dispose() }
if (!$VisualStudio) {
    $locator = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (!(Test-Path -LiteralPath $locator)) { throw 'Provide -VisualStudio with a VS 2022 installation.' }
    $VisualStudio = & $locator -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
$toolset = Get-ChildItem -LiteralPath "$VisualStudio\VC\Tools\MSVC" -Directory |
    Where-Object { Test-Path -LiteralPath "$($_.FullName)\bin\Hostx64\x64\cl.exe" } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$kit = Get-ChildItem -LiteralPath "$WindowsSdk\Include" -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and
        (Test-Path -LiteralPath "$WindowsSdk\Lib\$($_.Name)\um\x64\kernel32.lib") -and
        (Test-Path -LiteralPath "$($_.FullName)\ucrt\stdio.h") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$toolset -or !$kit) { throw 'MSVC x64 and the Windows SDK are required.' }
$msvc = $toolset.FullName
$kits = "$WindowsSdk\Lib\$($kit.Name)"
$dirs = $headerDirs + @("$msvc\include", "$($kit.FullName)\ucrt", "$($kit.FullName)\shared", "$($kit.FullName)\um")
$flags = @($dirs | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { "/I$_" })
$target = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)).FullName
$obj = Join-Path $target ('DuelInference-' + [guid]::NewGuid().ToString('N') + '.obj')
$exe = Join-Path $target 'DuelInference.exe'
if ($CaptureFeatures) {
    $flags += '/DDUEL_CAPTURE_FEATURES'
    $exe = Join-Path $target 'DuelFeatureCapture.exe'
}
try {
    & "$msvc\bin\Hostx64\x64\cl.exe" /nologo /std:c++17 /O2 /EHsc /utf-8 /MT /W3 /D_WIN32_WINNT=0x0A00 @flags "/Fo$obj" "/Fe$exe" "$PSScriptRoot\DuelInference.cpp" /link /Brepro "/LIBPATH:$msvc\lib\x64" "/LIBPATH:$kits\ucrt\x64" "/LIBPATH:$kits\um\x64"
    if ($LASTEXITCODE -ne 0) { throw 'Worker compilation failed' }
    Get-FileHash -LiteralPath $exe -Algorithm SHA256
} finally {
    if (Test-Path -LiteralPath $obj -PathType Leaf) { Remove-Item -LiteralPath $obj }
}
