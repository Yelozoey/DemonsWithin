[CmdletBinding()]
param(
    [string[]] $AssetsDirectory = @(),
    [string] $UnityEditor,
    [string] $OllamaPath,
    [switch] $SkipUnity,
    [switch] $SkipOllama,
    [switch] $OpenUnity
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$model = 'qwen2.5:1.5b'
$ollamaUrl = 'http://127.0.0.1:11434'

function Invoke-Checked {
    param([string] $Program, [string[]] $Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Program exited with code $LASTEXITCODE."
    }
}

function Get-FirstExecutable {
    param([string[]] $Candidates)
    foreach ($candidate in $Candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return $candidate
        }
    }
}

function Install-WingetPackage {
    param([string] $Id)
    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if (!$winget) {
        throw "Install Windows App Installer (winget) or install $Id manually, then run setup again."
    }
    Invoke-Checked $winget.Source @('install', '--id', $Id, '--exact', '--source', 'winget',
        '--accept-package-agreements', '--accept-source-agreements', '--disable-interactivity')
}

function Find-Python {
    $launcher = Get-Command py.exe -ErrorAction SilentlyContinue
    if ($launcher) {
        $path = & $launcher.Source -3 -c 'import sys; print(sys.executable) if sys.version_info >= (3, 11) else sys.exit(1)' 2>$null
        if ($LASTEXITCODE -eq 0 -and $path) {
            return $path
        }
    }
    $installed = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Programs\Python') -Directory -ErrorAction SilentlyContinue
    $candidates = @((Get-Command python.exe -All -ErrorAction SilentlyContinue).Source)
    foreach ($directory in $installed) {
        $candidates += Join-Path $directory.FullName 'python.exe'
        $candidates += Join-Path $directory.FullName 'tools\python.exe'
    }
    foreach ($candidate in $candidates) {
        if ($candidate -and $candidate -notlike '*\WindowsApps\python.exe' -and (Test-Path -LiteralPath $candidate)) {
            & $candidate -c 'import sys; sys.exit(sys.version_info < (3, 11))' 2>$null
            if ($LASTEXITCODE -eq 0) {
                return $candidate
            }
        }
    }
}

function Get-OllamaTags {
    try {
        return Invoke-RestMethod -Uri "$ollamaUrl/api/tags" -TimeoutSec 2
    }
    catch {
        return $null
    }
}

if ($OpenUnity -and $SkipUnity) {
    throw '-OpenUnity cannot be combined with -SkipUnity.'
}

$python = Find-Python
if (!$python) {
    Install-WingetPackage 'Python.Python.3.13'
    $python = Find-Python
    if (!$python) {
        throw 'Python 3.11+ is required. Open a fresh PowerShell session and run setup again.'
    }
}

$restoreArgs = @((Join-Path $PSScriptRoot 'restore_development_assets.py'))
foreach ($directory in ($AssetsDirectory + @($env:DEMONS_ASSET_PACKAGES))) {
    if ($directory) {
        $restoreArgs += @('--assets-directory', $directory)
    }
}
Write-Host 'Restoring locally licensed Unity assets and importer settings...'
Invoke-Checked $python $restoreArgs

if (!$SkipUnity) {
    $projectVersion = Get-Content (Join-Path $project 'ProjectSettings\ProjectVersion.txt')
    $version = [regex]::Match(($projectVersion -join "`n"), '(?m)^m_EditorVersion: (\S+)').Groups[1].Value
    $revision = [regex]::Match(($projectVersion -join "`n"), '\(([0-9a-f]+)\)').Groups[1].Value
    $defaultEditor = Join-Path $env:ProgramFiles "Unity\Hub\Editor\$version\Editor\Unity.exe"
    $editor = Get-FirstExecutable @($UnityEditor, $env:DEMONS_UNITY_EDITOR, $defaultEditor)
    if (!$editor) {
        $hubCandidates = @(
            (Join-Path $env:ProgramFiles 'Unity Hub\Unity Hub.exe'),
            (Join-Path $env:LOCALAPPDATA 'Programs\Unity Hub\Unity Hub.exe')
        )
        $hub = Get-FirstExecutable $hubCandidates
        if (!$hub) {
            Install-WingetPackage 'Unity.UnityHub'
            $hub = Get-FirstExecutable $hubCandidates
        }
        if (!$hub) {
            throw 'Unity Hub was not found. Install Hub or pass the project editor with -UnityEditor.'
        }
        $install = Start-Process -FilePath $hub -ArgumentList @('--', '--headless', 'install',
            '--version', $version, '--changeset', $revision) -WindowStyle Hidden -Wait -PassThru
        $editor = Get-FirstExecutable @($defaultEditor)
        if ($install.ExitCode -ne 0 -or !$editor) {
            throw "Install Unity $version in Unity Hub and rerun with -UnityEditor if the install path is custom."
        }
    }
    $editorVersion = (Get-Item -LiteralPath $editor).VersionInfo.ProductVersion
    if ($editorVersion -and $editorVersion -notlike "$version*") {
        throw "$editor reports $editorVersion. This project requires Unity $version."
    }
    Write-Host "Unity editor: $editor"
}

if (!$SkipOllama) {
    $tags = Get-OllamaTags
    if (!$tags -or $model -notin $tags.models.name) {
        $ollamaCandidates = @(
            $OllamaPath,
            $env:DEMONS_OLLAMA_EXE,
            (Get-Command ollama.exe -ErrorAction SilentlyContinue).Source,
            (Join-Path $env:LOCALAPPDATA 'Programs\Ollama\ollama.exe'),
            (Join-Path $env:ProgramFiles 'Ollama\ollama.exe')
        )
        $ollama = Get-FirstExecutable $ollamaCandidates
        if (!$ollama) {
            Install-WingetPackage 'Ollama.Ollama'
            $ollama = Get-FirstExecutable $ollamaCandidates
        }
        if (!$ollama) {
            throw 'Ollama was not found. Open a new PowerShell session or pass its path with -OllamaPath.'
        }

        $previousHost = $env:OLLAMA_HOST
        $env:OLLAMA_HOST = '127.0.0.1:11434'
        try {
            if (!$tags) {
                Start-Process -FilePath $ollama -ArgumentList 'serve' -WindowStyle Hidden | Out-Null
                for ($attempt = 0; !$tags -and $attempt -lt 20; $attempt++) {
                    Start-Sleep -Milliseconds 750
                    $tags = Get-OllamaTags
                }
                if (!$tags) {
                    throw "Ollama did not respond at $ollamaUrl."
                }
            }
            if ($model -notin $tags.models.name) {
                Invoke-Checked $ollama @('pull', $model)
            }
        }
        finally {
            $env:OLLAMA_HOST = $previousHost
        }
    }
    if ($model -notin (Get-OllamaTags).models.name) {
        throw "Ollama did not report $model at $ollamaUrl."
    }
    Write-Host "Ollama model available: $model ($ollamaUrl)"
}

if ($OpenUnity) {
    Start-Process -FilePath $editor -ArgumentList @('-projectPath', ('"{0}"' -f $project))
}
Write-Host 'Development setup complete.'
