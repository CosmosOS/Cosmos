#Requires -Version 5.1
<#
.SYNOPSIS
  Builds and packages Cosmos Gen3 locally, then publishes DevKernel ISO for x64.
.DESCRIPTION
  Non-destructive incremental Windows alternative to the upstream bootstrapper.
  Does not rewrite global.json, delete artifacts, or launch QEMU.
  v6.6: Restore the complete Roslyn analyzer package dependency chain at
  the same Cosmos SDK version. Retains v6.5 package repair, multiarch checks.
  Every referenced local package has a matching local feed version.
.PARAMETER UseExistingArchitectureBuilds
  Retained for compatibility, but ignored: referenced Cosmos projects write
  architecture-specific code to shared release/ output paths, so reusing
  existing binaries cannot safely distinguish x64 from ARM64.
.PARAMETER ResumeFromStaging
  Reuse existing base packages where possible. Automatically build/pack any
  missing base packages before staging x64 and ARM64, then continue.
.PARAMETER PackagesOnly
  Build local NuGet packages without compiling the DevKernel ISO.
#>
param(
    [switch]$UseExistingArchitectureBuilds,
    [switch]$PackagesOnly,
    [switch]$ResumeFromStaging
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

# Record the entire build's console transcript (including dotnet stdout and
# diagnostics) while still displaying progress in the terminal. This lives
# here rather than in a batch wrapper, so both UpdateAndBuild.bat and
# UpdateAndRun.bat produce the same log. Each build starts a fresh transcript.
$LogDir = Join-Path $RepoRoot 'Logs'
New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
$BuildOutputPath = Join-Path $LogDir 'BuildOutput.txt'
$NativeOutputPath = Join-Path $LogDir 'BuildNativeOutput.txt'
$MSBuildOutputPath = Join-Path $LogDir 'BuildMSBuildOutput.txt'
$DebugOutputPath = Join-Path $LogDir 'BuildDebugOutput.txt'
$PatcherDebugDir = Join-Path $LogDir 'PatcherDebug'
$env:COSMOS_PATCHER_DEBUG_DIR = $PatcherDebugDir
$script:NativeCommandFailed = $false
# PowerShell 5.1 Start-Transcript can omit redirected native stdout. Capture it separately.
Set-Content -LiteralPath $NativeOutputPath -Value '' -Encoding UTF8
Set-Content -LiteralPath $MSBuildOutputPath -Value '' -Encoding UTF8
Set-Content -LiteralPath $DebugOutputPath -Value '' -Encoding UTF8
New-Item -ItemType Directory -Path $PatcherDebugDir -Force | Out-Null
# Only remove old process fragments created by this build system; never touch
# any other logs or source files.
Get-ChildItem -LiteralPath $PatcherDebugDir -Filter 'Patcher-*.log' -File -ErrorAction SilentlyContinue |
    Remove-Item -Force
Start-Transcript -LiteralPath $BuildOutputPath -Force | Out-Null
Write-Host "Build output log: $BuildOutputPath" -ForegroundColor Cyan
$PackageFeed = Join-Path $RepoRoot 'artifacts\package\release'
$StageRoot = Join-Path $RepoRoot 'artifacts\multiarch'
$LimineRoot = Join-Path $RepoRoot 'artifacts\limine'
$MultiArchProjects = @(
    'Cosmos.Kernel.Core',
    'Cosmos.Kernel.HAL',
    'Cosmos.Kernel.System',
    'Cosmos.Kernel.Plugs',
    'Cosmos.Kernel'
)

function Invoke-Checked([string]$Executable, [string[]]$Arguments) {
    Write-Host ("`n> {0} {1}" -f $Executable, ($Arguments -join ' ')) -ForegroundColor Cyan
    # Capture native stdout+stderr without letting DEBUG spam the console.
    # Keep the real process exit code for correct build/QEMU gating.
    $priorErrorAction = $ErrorActionPreference
    # A native MSBuild file logger writes compiler diagnostics directly from
    # MSBuild events. This is independent of PowerShell transcript/tee capture.
    # Dotnet build/pack/publish all forward -flp to MSBuild.
    $runArguments = $Arguments
    if ($Executable -eq 'dotnet' -and $Arguments.Count -gt 0 -and
        $Arguments[0] -in @('build', 'pack', 'publish')) {
        $runArguments = @($Arguments) + @("-flp:LogFile=$MSBuildOutputPath;Append;Verbosity=minimal")
    }
    # Route DEBUG lines only to the debug writer. The native diagnostics
    # log and terminal retain errors, warnings, and ordinary build progress.
    # Buffered writers avoid reopening a file for each IL instruction.
    $encoding = [System.Text.UTF8Encoding]::new($false)
    $nativeWriter = [System.IO.StreamWriter]::new($NativeOutputPath, $true, $encoding)
    $debugWriter = [System.IO.StreamWriter]::new($DebugOutputPath, $true, $encoding)
    try {
        $ErrorActionPreference = 'Continue'
        & $Executable @runArguments 2>&1 | ForEach-Object {
            $line = [string]$_
            if ($line -match '^\s*\[DEBUG\]') {
                $debugWriter.WriteLine($line)
            } else {
                $nativeWriter.WriteLine($line)
                Write-Output $line
            }
        }
        $nativeExitCode = $LASTEXITCODE
    } finally {
        $nativeWriter.Dispose()
        $debugWriter.Dispose()
        $ErrorActionPreference = $priorErrorAction
    }
    if ($nativeExitCode -ne 0) {
        $script:NativeCommandFailed = $true
        throw "$Executable failed (exit code $nativeExitCode). Stopped before any further build steps."
    }
}

function Resolve-BasePackageId([string]$ProjectName) {
    # The analyzer implementation and its public distribution are distinct
    # packages. NuGet packages the ProjectReferences as dependencies, even
    # though the main distribution also embeds the analyzer assemblies.
    # The implementation has an intentionally underscored package ID.
    if ($ProjectName -eq 'Cosmos.Build.Analyzer.Patcher') {
        return '_Cosmos.Build.Analyzer.Patcher'
    }
    if ($ProjectName -eq 'Cosmos.Build.Analyzer.Patcher.Package') {
        return 'Cosmos.Build.Analyzer.Patcher'
    }
    return $ProjectName
}

function Test-Package([string]$Id, [string]$Version) {
    $Package = Join-Path $PackageFeed "$Id.$Version.nupkg"
    if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) { return $false }
    return ((Get-Item -LiteralPath $Package).Length -gt 0)
}

function Assert-Package([string]$Id, [string]$Version) {
    $Package = Join-Path $PackageFeed "$Id.$Version.nupkg"
    if (-not (Test-Package $Id $Version)) {
        $Alternates = @(Get-ChildItem -LiteralPath $PackageFeed -Filter "$Id.*.nupkg" -File -ErrorAction SilentlyContinue |
            ForEach-Object { $_.Name })
        $OtherText = if ($Alternates.Count -gt 0) { $Alternates -join ', ' } else { '(none)' }
        throw "Package missing after pack: $Package`nOther versions in feed: $OtherText`nThe pack command may have succeeded without producing this package; check the project PackageId, IsPackable and VersionPrefix."
    }
}

function Pack-Project([string]$Name) {
    $ProjectFile = "src/$Name/$Name.csproj"
    if (-not (Test-Path $ProjectFile -PathType Leaf)) {
        throw "Missing project: $ProjectFile"
    }
    $PackageId = Resolve-BasePackageId $Name
    # Keep the build's package identity in sync with the version requested by
    # the Cosmos.Sdk resolver in global.json, regardless of ambient overrides.
    $VersionArgument = "-p:VersionPrefix=$PackageVersion"
    Invoke-Checked 'dotnet' @('build', $ProjectFile, '-c', 'Release',
        '-p:GeneratePackageOnBuild=false', $VersionArgument)
    # Some Cosmos packages (e.g. Cosmos.Build.Patcher) invoke Build/ResolveReferences
    # while packing to gather referenced task assemblies. --no-build makes MSBuild
    # reject those targets with NETSDK1085 even after a successful build.
    # Let pack invoke the required targets; do not use --no-build here.
    Invoke-Checked 'dotnet' @('pack', $ProjectFile, '-c', 'Release', '-o', $PackageFeed,
        '-p:GeneratePackageOnBuild=false', '-p:IsPackable=true', $VersionArgument)
    Assert-Package $PackageId $PackageVersion
    Write-Host "Verified local package: $PackageId.$PackageVersion.nupkg" -ForegroundColor DarkGreen
}

function Stage-Architecture([string]$Arch, [string]$Rid) {
    foreach ($ProjectName in $MultiArchProjects) {
        # Cosmos.Kernel (the top-level project) uses release_<RID>.
        # Its ProjectReference dependencies inherit CosmosArch but place their
        # outputs under the shared release/ directory, without an RID suffix.
        # Stage each architecture IMMEDIATELY after its fresh build, before
        # building the other architecture overwrites those shared outputs.
        if ($ProjectName -eq 'Cosmos.Kernel') {
            $OutputFolder = "release_$Rid"
        } else {
            $OutputFolder = 'release'
        }
        $Source = Join-Path $RepoRoot "artifacts/bin/$ProjectName/$OutputFolder/$ProjectName.dll"
        if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) {
            throw "Missing $ProjectName ($Arch) build output: $Source"
        }
        $Destination = Join-Path $StageRoot "$ProjectName/$Arch"
        New-Item -ItemType Directory -Force -Path $Destination | Out-Null
        Copy-Item -LiteralPath $Source -Destination (Join-Path $Destination "$ProjectName.dll") -Force
        Write-Host "Staged $ProjectName ($Arch) from $OutputFolder" -ForegroundColor DarkGreen
    }
}


Push-Location $RepoRoot
try {
    if (-not (Get-Command 'dotnet' -ErrorAction SilentlyContinue)) {
        throw 'The dotnet SDK is not on PATH.'
    }
    if (-not (Get-Command 'git' -ErrorAction SilentlyContinue)) {
        throw 'Git is not on PATH.'
    }
    if (-not (Test-Path 'cosmos.slnx') -or -not (Test-Path 'global.json')) {
        throw "Not at the Cosmos Gen3 repository root: $RepoRoot"
    }

    $GlobalJson = Get-Content -Raw 'global.json' | ConvertFrom-Json
    $PackageVersion = [string]$GlobalJson.'msbuild-sdks'.'Cosmos.Sdk'
    if ([string]::IsNullOrWhiteSpace($PackageVersion)) {
        throw 'global.json does not declare msbuild-sdks.Cosmos.Sdk.'
    }
    Write-Host "Cosmos package version: $PackageVersion" -ForegroundColor Green

    # Fix invalid LIB search paths only in this PowerShell process. The C#
    # compiler otherwise emits CS1668 once for each project that reads LIB.
    # Paths that do not exist cannot be used by the linker either. Leave the
    # user's persistent Windows environment settings untouched.
    if (-not [string]::IsNullOrWhiteSpace($env:LIB)) {
        $ExistingPaths = @()
        foreach ($RawPath in ($env:LIB -split ';')) {
            $ExpandedPath = [Environment]::ExpandEnvironmentVariables($RawPath.Trim())
            if ([string]::IsNullOrWhiteSpace($ExpandedPath)) { continue }
            if (Test-Path $ExpandedPath -PathType Container) {
                $ExistingPaths += $ExpandedPath
            } else {
                Write-Host "Ignoring obsolete LIB path for this build: $ExpandedPath" -ForegroundColor Yellow
            }
        }
        $env:LIB = $ExistingPaths -join ';'
    }

    # The code and native packages depend on these specific Git submodule checkouts.
    $RuntimeFile = 'dotnet/runtime/src/coreclr/tools/Common/Internal/Runtime/MetadataBlob.cs'
    $AcpiFile = 'src/Cosmos.Kernel.Native.MultiArch/ACPI/uacpi/LICENSE'
    if (-not (Test-Path $RuntimeFile -PathType Leaf) -or -not (Test-Path $AcpiFile -PathType Leaf)) {
        throw 'A required Git submodule is missing. Run: git submodule update --init --recursive'
    }
    New-Item -ItemType Directory -Force -Path $PackageFeed, $StageRoot | Out-Null

    # Cosmos.Build.Common must package Limine binaries, not just managed tasks.
    # Download only when the expected binary files are absent; do not wipe old artifacts.
    if (-not (Test-Path (Join-Path $LimineRoot 'limine-bios.sys') -PathType Leaf)) {
        if (Test-Path $LimineRoot) {
            throw "Limine directory exists but limine-bios.sys is missing: $LimineRoot. Repair that checkout manually."
        }
        Write-Host 'Fetching the pinned Limine binary distribution...' -ForegroundColor Cyan
        Invoke-Checked 'git' @('clone', '--depth=1', '--branch=v10.x-binary',
            'https://github.com/Limine-Bootloader/Limine.git', $LimineRoot)
    }

    # Build/pack architecture-independent tools and runtime support first.
    $BaseProjects = @(
        'Cosmos.Build.API',
        'Cosmos.Build.Common',
        'Cosmos.Build.Asm',
        'Cosmos.Build.CC',
        'Cosmos.Build.Ilc',
        'Cosmos.Patcher',
        'Cosmos.Build.Patcher',
        # All three analyzer packages must exist with VersionPrefix from
        # global.json. The dated CodeFixes package previously caused NU1603
        # and NU1605 because the exact 3.0.99 dependency was not packed.
        # Dependency order: analyzer implementation -> CodeFixes -> bundle.
        'Cosmos.Build.Analyzer.Patcher',
        'Cosmos.Build.Analyzer.Patcher.CodeFixes',
        'Cosmos.Build.Analyzer.Patcher.Package',
        'Cosmos.Tools',
        'Cosmos.Kernel.Native.X64',
        'Cosmos.Kernel.Native.ARM64',
        'Cosmos.Kernel.Native.MultiArch',
        'Cosmos.Kernel.Debug',
        'Cosmos.Kernel.Boot.Limine',
        'Cosmos.Kernel.SourceGenerators',
        'Cosmos.BCL',
        'Cosmos.Kernel.Contracts',
        'Cosmos.Kernel.Core.X64',
        'Cosmos.Kernel.Core.ARM64',
        'Cosmos.Kernel.HAL.X64',
        'Cosmos.Kernel.HAL.ARM64',
        'Cosmos.Kernel.Drivers'
    )
    if ($ResumeFromStaging) {
        Write-Host 'Resuming from multi-arch staging; checking existing base packages...' -ForegroundColor Cyan
        $MissingBase = @(
            foreach ($Name in $BaseProjects) {
                $Id = Resolve-BasePackageId $Name
                if (-not (Test-Package $Id $PackageVersion)) { $Name }
            }
        )
        if ($MissingBase.Count -eq 0) {
            Write-Host 'All base packages present; no base rebuild necessary.' -ForegroundColor DarkGreen
        } else {
            Write-Host ("Base feed incomplete; automatically creating {0} missing packages:" -f $MissingBase.Count) -ForegroundColor Yellow
            foreach ($Name in $MissingBase) { Write-Host "  $Name" -ForegroundColor Yellow }
            # Keep the original dependency order: missing packages are built only
            # after their prerequisites have been checked or restored.
            foreach ($Name in $BaseProjects) {
                $Id = Resolve-BasePackageId $Name
                if (-not (Test-Package $Id $PackageVersion)) {
                    Write-Host "Repairing missing package $Id..." -ForegroundColor Cyan
                    Pack-Project $Name
                }
            }
        }
    } else {
        foreach ($Name in $BaseProjects) {
            Pack-Project $Name
        }
    }
    foreach ($Name in $BaseProjects) {
        Assert-Package (Resolve-BasePackageId $Name) $PackageVersion
    }

    # MSBuild Platform/PlatformTarget can be inherited from Visual Studio's
    # developer prompt (often x64). That is distinct from the CosmosArch
    # source-selection property and from the explicit Linux target RID.
    # Force platform-neutral managed assemblies for both cross-RID builds.
    # Otherwise linux-arm64 + inherited PlatformTarget=x64 fails NETSDK1032.
    Write-Host 'Using MSBuild Platform=AnyCPU; target architecture comes from RuntimeIdentifier and CosmosArch.' -ForegroundColor Cyan

    # Rebuild BOTH architectures every run. The dependent projects share
    # release/ output paths even when the root has an RID-specific output path.
    # A previously existing release/ DLL can therefore belong to the other CPU.
    if ($UseExistingArchitectureBuilds) {
        Write-Warning '-UseExistingArchitectureBuilds is deprecated and ignored to prevent packaging mixed architectures.'
    }
    Invoke-Checked 'dotnet' @('build', 'src/Cosmos.Kernel/Cosmos.Kernel.csproj',
        '-c', 'Release', '-r', 'linux-x64', '-p:CosmosArch=x64',
        '-p:Platform=AnyCPU', '-p:PlatformTarget=AnyCPU', '--no-incremental')
    Stage-Architecture 'x64' 'linux-x64'

    Invoke-Checked 'dotnet' @('build', 'src/Cosmos.Kernel/Cosmos.Kernel.csproj',
        '-c', 'Release', '-r', 'linux-arm64', '-p:CosmosArch=arm64',
        '-p:Platform=AnyCPU', '-p:PlatformTarget=AnyCPU', '--no-incremental')
    Stage-Architecture 'arm64' 'linux-arm64'

    # GenerateMultiArchProps runs after each library build. Package both
    # architectures together using Cosmos's native multi-arch pack targets.
    foreach ($Name in $MultiArchProjects) {
        $PropsFile = Join-Path $StageRoot "$Name/build/$Name.props"
        if (-not (Test-Path $PropsFile -PathType Leaf)) {
            throw "Missing generated multi-arch props: $PropsFile"
        }
        $ProjectFile = "src/$Name/$Name.csproj"
        Invoke-Checked 'dotnet' @('pack', $ProjectFile, '-c', 'Release',
            '-o', $PackageFeed, '-p:NoBuild=true',
            '-p:Platform=AnyCPU', '-p:PlatformTarget=AnyCPU',
            "-p:VersionPrefix=$PackageVersion")
        Assert-Package $Name $PackageVersion
        # An empty/mis-staged multi-arch package is worse than a failed build.
        # Confirm both architectures' DLLs are actually inside the .nupkg.
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $Nupkg = Join-Path $PackageFeed "$Name.$PackageVersion.nupkg"
        $Archive = [IO.Compression.ZipFile]::OpenRead($Nupkg)
        try {
            foreach ($Rid in @('linux-x64', 'linux-arm64')) {
                $Member = "runtimes/$Rid/lib/net10.0/$Name.dll"
                if ($null -eq $Archive.GetEntry($Member)) {
                    throw "Incomplete multi-arch package: $Nupkg is missing $Member"
                }
            }
        } finally {
            $Archive.Dispose()
        }
        Write-Host "Verified both architectures in $Name.$PackageVersion.nupkg" -ForegroundColor DarkGreen
    }

    Pack-Project 'Cosmos.Sdk'
    Pack-Project 'Cosmos.Build.Templates'

    # Fail clearly if a package expected by DevKernel wasn't produced.
    $ExpectedIds = @(
        'Cosmos.Sdk', 'Cosmos.Kernel', 'Cosmos.Kernel.System',
        'Cosmos.Kernel.Core', 'Cosmos.Kernel.HAL', 'Cosmos.Kernel.Plugs',
        'Cosmos.Kernel.Core.X64', 'Cosmos.Kernel.HAL.X64',
        'Cosmos.Kernel.Native.X64', 'Cosmos.Kernel.Native.MultiArch',
        'Cosmos.Kernel.Drivers', 'Cosmos.BCL', 'Cosmos.Kernel.Contracts',
        'Cosmos.Build.Common', 'Cosmos.Build.Ilc', 'Cosmos.Build.Asm',
        'Cosmos.Build.Patcher', 'Cosmos.Build.CC',
        'Cosmos.Kernel.SourceGenerators', 'Cosmos.Build.Analyzer.Patcher',
        'Cosmos.Build.Analyzer.Patcher.CodeFixes', '_Cosmos.Build.Analyzer.Patcher'
    )
    foreach ($Id in $ExpectedIds) {
        Assert-Package $Id $PackageVersion
    }
    Write-Host "`nAll required local NuGet packages found in $PackageFeed" -ForegroundColor Green

    if ($PackagesOnly) {
        Write-Host 'PackagesOnly: DevKernel ISO build skipped.' -ForegroundColor Green
        return
    }

    # Remove only this project's *version* of Cosmos packages from the global
    # NuGet cache, so the newly packed local versions are actually consumed.
    # Other versions (including those used by the user's other Cosmos tree)
    # are left alone.
    $NuGetCache = Join-Path $env:USERPROFILE '.nuget/packages'
    if (Test-Path $NuGetCache -PathType Container) {
        Get-ChildItem -Path $NuGetCache -Directory |
            Where-Object { $_.Name -like 'cosmos.*' -or $_.Name -like '_cosmos.*' } |
            ForEach-Object {
                $CachedVersion = Join-Path $_.FullName $PackageVersion
                if (Test-Path $CachedVersion) {
                    Remove-Item -LiteralPath $CachedVersion -Recurse -Force
                }
            }
    }

    # NuGet.Config in examples/DevKernel maps Cosmos.* to this local feed.
    # Recompute the graph rather than trusting restore assets cached from an
    # earlier run that selected 3.0.99.20261208 because 3.0.99 was absent.
    Invoke-Checked 'dotnet' @('restore', 'examples/DevKernel/DevKernel.csproj',
        '--force-evaluate', '-r', 'linux-x64', '-p:CosmosArch=x64',
        '-p:Platform=AnyCPU', '-p:PlatformTarget=AnyCPU')
    Invoke-Checked 'dotnet' @('publish', 'examples/DevKernel/DevKernel.csproj',
        '-c', 'Debug', '-r', 'linux-x64', '-p:CosmosArch=x64',
        '-p:Platform=AnyCPU', '-p:PlatformTarget=AnyCPU', '-o', 'output-x64')

    $IsoPath = Join-Path $RepoRoot 'output-x64/DevKernel.iso'
    if (-not (Test-Path $IsoPath -PathType Leaf)) {
        throw "dotnet publish completed but ISO is missing: $IsoPath"
    }
    Write-Host "`nDevKernel ISO created: $IsoPath" -ForegroundColor Green
    Write-Host 'QEMU was not launched. Run it manually when ready.' -ForegroundColor Green
}
finally {
    Pop-Location
    Stop-Transcript | Out-Null
    # Consolidate the patcher traces generated by parallel patcher processes.
    # These are intentionally NOT echoed to the console or appended to the
    # ordinary build log. Keep the source fragments if consolidation fails.
    $debugMerged = $false
    $debugEncoding = [System.Text.UTF8Encoding]::new($false)
    $debugAggregate = [System.IO.StreamWriter]::new($DebugOutputPath, $true, $debugEncoding)
    try {
        $debugFiles = @(Get-ChildItem -LiteralPath $PatcherDebugDir -Filter 'Patcher-*.log' -File -ErrorAction SilentlyContinue | Sort-Object Name)
        foreach ($debugFile in $debugFiles) {
            $debugAggregate.WriteLine("==== Patcher debug process: $($debugFile.Name) ====")
            $reader = [System.IO.StreamReader]::new($debugFile.FullName)
            try {
                while (($line = $reader.ReadLine()) -ne $null) {
                    $debugAggregate.WriteLine($line)
                }
            } finally {
                $reader.Dispose()
            }
        }
        $debugMerged = $true
    } finally {
        $debugAggregate.Dispose()
    }
    if ($debugMerged) {
        Get-ChildItem -LiteralPath $PatcherDebugDir -Filter 'Patcher-*.log' -File -ErrorAction SilentlyContinue |
            Remove-Item -Force
    }
    # The independent MSBuild file logger records patcher messages as build
    # events. Remove only explicitly tagged DEBUG lines from that diagnostic
    # copy; they are already kept in the dedicated patcher/DEBUG capture.
    # Stream to a replacement file so very large builds stay memory-bounded.
    if (Test-Path -LiteralPath $MSBuildOutputPath -PathType Leaf) {
        $filteredPath = "$MSBuildOutputPath.filtered"
        $reader = [System.IO.StreamReader]::new($MSBuildOutputPath)
        $writer = [System.IO.StreamWriter]::new($filteredPath, $false, [System.Text.UTF8Encoding]::new($false))
        try {
            while (($line = $reader.ReadLine()) -ne $null) {
                if ($line -notmatch '^\s*\[DEBUG\]') {
                    $writer.WriteLine($line)
                }
            }
        } finally {
            $reader.Dispose()
            $writer.Dispose()
        }
        Move-Item -LiteralPath $filteredPath -Destination $MSBuildOutputPath -Force
    }
    Add-Content -LiteralPath $BuildOutputPath -Value "DEBUG output is stored separately at: $DebugOutputPath" -Encoding UTF8
    # Append all non-debug native output after closing the transcript.
    # There may be some duplicate lines; native compiler diagnostics are
    # preserved so every warning/error can be audited after the build.
    Add-Content -LiteralPath $BuildOutputPath -Value "`r`n==== Complete native dotnet/git output (stdout and stderr) ====" -Encoding UTF8
    Get-Content -LiteralPath $NativeOutputPath | Add-Content -LiteralPath $BuildOutputPath -Encoding UTF8
    # Append the independent MSBuild log and report diagnostic lines from its
    # events, not from an unreliable PowerShell native-stream counter.
    Add-Content -LiteralPath $BuildOutputPath -Value "`r`n==== MSBuild compiler event log (independent file logger) ====" -Encoding UTF8
    if (Test-Path -LiteralPath $MSBuildOutputPath -PathType Leaf) {
        Get-Content -LiteralPath $MSBuildOutputPath | Add-Content -LiteralPath $BuildOutputPath -Encoding UTF8
    }
    $WarningPattern = ':\s*warning\s+[A-Z]+[0-9]+:'
    $MSBuildWarnings = @(Select-String -LiteralPath $MSBuildOutputPath -Pattern $WarningPattern -CaseSensitive:$false)
    $NativeWarnings = @(Select-String -LiteralPath $NativeOutputPath -Pattern $WarningPattern -CaseSensitive:$false)
    # Both capture paths can repeat the same event. This is a diagnostic
    # LOCATION count, not an emitted-warning total across both architectures.
    $AllWarnings = @($MSBuildWarnings | ForEach-Object { $_.Line.Trim() }) +
                   @($NativeWarnings | ForEach-Object { $_.Line.Trim() })
    $UniqueWarnings = @($AllWarnings | Sort-Object -Unique)
    $DistinctWarningCount = $UniqueWarnings.Count
    $BuildSummaryLines = @(Select-String -LiteralPath $BuildOutputPath -Pattern '^\s*[1-9][0-9]* Warning\(s\)' -CaseSensitive:$false)
    if ($DistinctWarningCount -gt 0) {
        $CountLine = "Build warnings captured: $DistinctWarningCount distinct diagnostic lines (across logs; repeated architecture builds may differ)."
        $CountColor = 'Yellow'
    } elseif ($BuildSummaryLines.Count -gt 0 -or $script:NativeCommandFailed) {
        $CountLine = 'Build warning count UNVERIFIED: warning summaries or a failed command were found, but no detailed diagnostics were captured.'
        $CountColor = 'Yellow'
    } else {
        $CountLine = 'Build warnings captured: 0. Check the individual MSBuild project summaries to confirm a complete clean build.'
        $CountColor = 'Green'
    }
    Add-Content -LiteralPath $BuildOutputPath -Value $CountLine -Encoding UTF8
    Write-Host $CountLine -ForegroundColor $CountColor
}
