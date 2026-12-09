@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem One-time migration: switch Cosmos from 6.7.z to 0.0.z releases.
rem Keep this BAT next to Cosmos-0-0-5.zip in Downloads.
set "COSMOS_ACTIVATOR_SELF=%~f0"
set "COSMOS_ACTIVATOR_SOURCE_DIR=%~dp0"
set "COSMOS_ACTIVATOR_TARGET=C:\OSDev\Cosmos-Git"
if not "%~1"=="" set "COSMOS_ACTIVATOR_TARGET=%~1"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "$f=[IO.File]::ReadAllText($env:COSMOS_ACTIVATOR_SELF);$m=[regex]::Match($f,'(?m)^### COSMOS_ACTIVATOR_SCRIPT ###\r?\n');if(-not $m.Success){throw 'Activator script marker missing.'};& ([scriptblock]::Create($f.Substring($m.Index+$m.Length)))"
if errorlevel 1 (
  echo ERROR: Cosmos version-series activation failed. No build was started.
  exit /b 1
)
call "%COSMOS_ACTIVATOR_TARGET%\UpdateAndRun.bat"
exit /b %ERRORLEVEL%

### COSMOS_ACTIVATOR_SCRIPT ###
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath($env:COSMOS_ACTIVATOR_TARGET)
$zipPath = Join-Path $env:COSMOS_ACTIVATOR_SOURCE_DIR 'Cosmos-0-0-5.zip'
$target = Join-Path $root 'UpdateAndBuild.bat'
$expectedSha256 = '91a382f6ac29995523a67a50d285a96d62aa103222ca70af396773568ca93540'
try {
    if (-not (Test-Path -LiteralPath (Join-Path $root 'cosmos.slnx') -PathType Leaf)) {
        throw "Cosmos repo root not found: $root"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $root 'UpdateAndRun.bat') -PathType Leaf)) {
        throw "Existing UpdateAndRun.bat not found: $root"
    }
    if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
        throw "Put Cosmos-0-0-5.zip beside this activator: $zipPath"
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $manifestEntry = $zip.GetEntry('cosmos-update.json')
        $updaterEntry = $zip.GetEntry('UpdateAndBuild.bat')
        if ($null -eq $manifestEntry -or $null -eq $updaterEntry) {
            throw 'Incomplete Cosmos 0.0.5 update ZIP.'
        }
        $reader = [IO.StreamReader]::new($manifestEntry.Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json }
        finally { $reader.Dispose() }
        if ([string]$manifest.product -ne 'Cosmos Gen3 Multi-Kernel' -or [string]$manifest.version -ne '0.0.5') {
            throw 'Update manifest version/product does not match expected 0.0.5.'
        }
        $manifestHash = @($manifest.files | Where-Object { $_.path -eq 'UpdateAndBuild.bat' } | Select-Object -First 1)
        if ($manifestHash.Count -ne 1 -or $manifestHash[0].sha256 -ne $expectedSha256) {
            throw 'Updater manifest SHA-256 is not the expected value.'
        }
        $sha = [Security.Cryptography.SHA256]::Create()
        $entryStream = $updaterEntry.Open()
        try { $actual = [BitConverter]::ToString($sha.ComputeHash($entryStream)).Replace('-', '').ToLowerInvariant() }
        finally { $entryStream.Dispose(); $sha.Dispose() }
        if ($actual -ne $expectedSha256) {
            throw 'Updater content SHA-256 does not match the expected value.'
        }
        $backupDir = Join-Path $root 'artifacts\cosmos-updater\migration-backups'
        New-Item -Path $backupDir -ItemType Directory -Force | Out-Null
        $backup = Join-Path $backupDir ('UpdateAndBuild-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.bat')
        Copy-Item -LiteralPath $target -Destination $backup -Force
        $temp = Join-Path $root 'UpdateAndBuild.cosmos-0-0-5.tmp'
        try {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($updaterEntry, $temp, $true)
            Copy-Item -LiteralPath $temp -Destination $target -Force
        } catch {
            Copy-Item -LiteralPath $backup -Destination $target -Force
            throw
        } finally {
            if (Test-Path -LiteralPath $temp -PathType Leaf) {
                Remove-Item -LiteralPath $temp -Force
            }
        }
        Write-Host "Activated Cosmos 0.0.z update line; previous updater backed up at $backup" -ForegroundColor Green
        Write-Host 'Starting UpdateAndRun.bat to install 0.0.5 and build...' -ForegroundColor Cyan
    } finally { $zip.Dispose() }
} catch {
    Write-Host ('Activation failed: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
