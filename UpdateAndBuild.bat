@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Cosmos Gen3 one-command updater and builder. 0.0.z update series.
rem Keep this BAT in the repository root. Download updates, then run this BAT.
cd /d "%~dp0" || exit /b 1
set "COSMOS_UPDATER_SELF=%~f0"
set "COSMOS_REPO_ROOT=%CD%"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "$f=[IO.File]::ReadAllText($env:COSMOS_UPDATER_SELF);$m=[regex]::Match($f,'(?m)^### COSMOS_UPDATER_SCRIPT ###\r?\n');if(-not $m.Success){throw 'Updater script marker missing.'};& ([scriptblock]::Create($f.Substring($m.Index+$m.Length)))"
exit /b %ERRORLEVEL%

### COSMOS_UPDATER_SCRIPT ###
# This section is PowerShell embedded in the .bat file above.
# No separate helper script is required, even on the first run.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath($env:COSMOS_REPO_ROOT)
$stateDir = Join-Path $root 'artifacts\cosmos-updater'
$installedPath = Join-Path $stateDir 'last-extracted-version.txt'
$modePath = Join-Path $stateDir 'build-mode.txt'

try {
    if (-not (Test-Path -LiteralPath (Join-Path $root 'cosmos.slnx') -PathType Leaf)) {
        throw "This BAT must be placed in the Cosmos repository root, next to cosmos.slnx: $root"
    }

    $downloadDirs = @(
        (Join-Path $env:USERPROFILE 'Documents\Downloads'),
        (Join-Path $env:USERPROFILE 'Downloads')
    ) | Select-Object -Unique

    $updates = @(
        foreach ($folder in $downloadDirs) {
            if (-not (Test-Path -LiteralPath $folder -PathType Container)) { continue }
            foreach ($file in (Get-ChildItem -LiteralPath $folder -Filter 'Cosmos-*-*-*.zip' -File)) {
                if ($file.Name -match '^Cosmos-(\d+)-(\d+)-(\d+)\.zip$') {
                    [pscustomobject]@{
                        File = $file
                        Version = [version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
                    }
                }
            }
        }
    )
    # Version series migration: 6.7.z -> 0.0.z.
    # Treat 0.0.z releases as the newer lineage even though [version] compares
    # their numeric major/minor values below 6.7.z.
    $newSeries = @($updates | Where-Object {
        $_.Version.Major -eq 0 -and $_.Version.Minor -eq 0
    })
    if ($newSeries.Count -gt 0) {
        $latest = $newSeries | Sort-Object Version -Descending | Select-Object -First 1
    } else {
        $latest = $updates | Sort-Object Version -Descending | Select-Object -First 1
    }

    $installed = $null
    if (Test-Path -LiteralPath $installedPath -PathType Leaf) {
        $installed = [version]((Get-Content -LiteralPath $installedPath -Raw).Trim())
    }

    # A migrated installation must never be downgraded by an old 6.7.z ZIP
    # left in Downloads. Within the 0.0.z line, only advance the patch number.
    $needsUpdate = $false
    if ($null -ne $latest) {
        $latestIsNew = $latest.Version.Major -eq 0 -and $latest.Version.Minor -eq 0
        $installedIsNew = $null -ne $installed -and $installed.Major -eq 0 -and $installed.Minor -eq 0
        if ($null -eq $installed) {
            $needsUpdate = $true
        } elseif ($latestIsNew -and -not $installedIsNew) {
            $needsUpdate = $true
        } elseif ($latestIsNew -and $installedIsNew) {
            $needsUpdate = $latest.Version -gt $installed
        } elseif (-not $latestIsNew -and -not $installedIsNew) {
            $needsUpdate = $latest.Version -gt $installed
        }
    }

    if ($null -ne $latest) {
        Write-Host "Latest downloaded Cosmos package: $($latest.File.Name)" -ForegroundColor Cyan
        Write-Host "From: $($latest.File.DirectoryName)"
    } else {
        Write-Host 'No Cosmos-x-y-z.zip found in either Downloads folder. Building existing source.' -ForegroundColor Yellow
    }

    if ($needsUpdate) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($latest.File.FullName)
        try {
            $metadata = $zip.GetEntry('cosmos-update.json')
            if ($null -eq $metadata) {
                throw 'Update ZIP is missing cosmos-update.json (refusing an unknown ZIP layout).'
            }
            $reader = [IO.StreamReader]::new($metadata.Open())
            try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json }
            finally { $reader.Dispose() }
            if ([string]$manifest.version -ne $latest.Version.ToString(3)) {
                throw "ZIP name version $($latest.Version.ToString(3)) differs from manifest version $($manifest.version)."
            }
            if ([string]$manifest.product -ne 'Cosmos Gen3 Multi-Kernel') {
                throw 'Unrecognised Cosmos update product.'
            }

            $entries = @($zip.Entries | Where-Object { -not $_.FullName.EndsWith('/') -and $_.FullName -ne 'cosmos-update.json' })
            if ($entries.Count -eq 0) { throw 'Update ZIP contains no files.' }
            $rootPrefix = $root.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
            $targets = @()
            $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach ($entry in $entries) {
                $relative = $entry.FullName.Replace('\', '/')
                if ($relative.StartsWith('/') -or $relative.Contains(':') -or
                    $relative -match '(^|/)\.{1,2}(/|$)' -or
                    $relative -match '(^|/)\.git(/|$)' -or
                    $relative -match '[*?<>|]' -or
                    $relative.EndsWith('/') -or
                    $relative -match '(^|/)cosmos-update\.json$') {
                    throw "Unsafe ZIP member: $relative"
                }
                $target = [IO.Path]::GetFullPath((Join-Path $root ($relative.Replace('/', '\'))))
                if (-not $target.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
                    throw "ZIP member would escape the Cosmos directory: $relative"
                }
                if (-not $seen.Add($target)) {
                    throw "Duplicate ZIP destination: $relative"
                }
                if ($relative -ieq 'UpdateAndBuild.bat') {
                    Write-Host 'Keeping the currently running UpdateAndBuild.bat unchanged.'
                    continue
                }
                $targets += [pscustomobject]@{ Entry = $entry; Target = $target; Relative = $relative }
            }
            if ($targets.Count -eq 0) { throw 'Update ZIP has no installable files.' }

            New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
            $backupDir = Join-Path $stateDir ('backups\' + $latest.Version.ToString(3) + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
            $backups = @()
            $created = @()
            $rebuildBase = [bool]$manifest.rebuildBasePackages
            foreach ($target in $targets) {
                if ($target.Relative -match '^(src|examples|dotnet)/' -or
                    $target.Relative -match '^(global\.json|Directory\.Build\.(props|targets)|Directory\.Packages\.props)$') {
                    $rebuildBase = $true
                }
            }
            Write-Host "Applying Cosmos $($latest.Version.ToString(3)) to $root" -ForegroundColor Green
            try {
                foreach ($item in $targets) {
                    $parent = Split-Path -Parent $item.Target
                    New-Item -ItemType Directory -Path $parent -Force | Out-Null
                    if (Test-Path -LiteralPath $item.Target -PathType Leaf) {
                        $backup = Join-Path $backupDir ($item.Relative.Replace('/', '\'))
                        New-Item -ItemType Directory -Path (Split-Path -Parent $backup) -Force | Out-Null
                        Copy-Item -LiteralPath $item.Target -Destination $backup -Force
                        $backups += [pscustomobject]@{ Original = $item.Target; Backup = $backup }
                    } else {
                        $created += $item.Target
                    }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($item.Entry, $item.Target, $true)
                    Write-Host "Updated: $($item.Relative)"
                }
            } catch {
                Write-Host 'File extraction failed. Restoring previous files...' -ForegroundColor Red
                foreach ($path in $created) {
                    if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
                }
                foreach ($item in $backups) {
                    Copy-Item -LiteralPath $item.Backup -Destination $item.Original -Force
                }
                throw
            }
            Set-Content -LiteralPath $installedPath -Value $latest.Version.ToString(3) -Encoding ASCII
            Set-Content -LiteralPath $modePath -Value $(if ($rebuildBase) { 'Full' } else { 'Resume' }) -Encoding ASCII
            Write-Host 'Update installed. Backups (where needed) kept under artifacts\cosmos-updater\backups.' -ForegroundColor Green
        } finally {
            $zip.Dispose()
        }
    } elseif ($null -ne $latest) {
        if ($null -ne $installed -and $installed.Major -eq 0 -and $installed.Minor -eq 0 -and
            ($latest.Version.Major -ne 0 -or $latest.Version.Minor -ne 0)) {
            Write-Host "Ignoring legacy release $($latest.Version): installed 0.0.z series ($installed) takes priority." -ForegroundColor DarkGreen
        } else {
            Write-Host "No extraction needed: version $installed is already installed or newer." -ForegroundColor DarkGreen
        }
    }

    $buildScript = Join-Path $root 'tools\BuildCosmos-Windows.ps1'
    if (-not (Test-Path -LiteralPath $buildScript -PathType Leaf)) {
        throw "Build script missing: $buildScript"
    }
    $mode = if (Test-Path -LiteralPath $modePath -PathType Leaf) { (Get-Content -LiteralPath $modePath -Raw).Trim() } else { 'Full' }
    if ($mode -eq 'Resume') {
        Write-Host 'Building from existing local base packages (-ResumeFromStaging)...' -ForegroundColor Cyan
        & $buildScript -ResumeFromStaging
    } else {
        Write-Host 'Building all Cosmos packages and both architectures...' -ForegroundColor Cyan
        & $buildScript
    }
    if (-not $?) { throw 'Cosmos build failed.' }
    if ($mode -eq 'Full') {
        # After a completed full build, later repeat builds may reuse base packages.
        Set-Content -LiteralPath $modePath -Value 'Resume' -Encoding ASCII
    }
    Write-Host 'Update and build completed. QEMU was NOT launched.' -ForegroundColor Green
    exit 0
} catch {
    Write-Host ('Update/build failed: ' + $_.Exception.Message) -ForegroundColor Red
    Write-Host 'Existing source and saved backups are preserved. No QEMU launch.' -ForegroundColor Yellow
    exit 1
}
