#Requires -Version 5.1
<#
.SYNOPSIS
  Builds and packages Cosmos Gen3 locally, then publishes DevKernel ISO for x64.
.DESCRIPTION
  Non-destructive incremental Windows alternative to the upstream bootstrapper.
  Does not rewrite global.json, delete artifacts, or launch QEMU.
.PARAMETER UseExistingArchitectureBuilds
  Retained for compatibility, but ignored: referenced Cosmos projects write
  architecture-specific code to shared release/ output paths, so reusing
  existing binaries cannot safely distinguish x64 from ARM64.
.PARAMETER ResumeFromStaging
  Skip building and packing base projects if every required package already
  exists in the local feed. Rebuild and stage x64 and ARM64, then continue.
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
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Executable failed (exit code $LASTEXITCODE). Stopped before any further build steps."
    }
}

function Pack-Project([string]$Name) {
    $ProjectFile = "src/$Name/$Name.csproj"
    if (-not (Test-Path $ProjectFile -PathType Leaf)) {
        throw "Missing project: $ProjectFile"
    }
    Invoke-Checked 'dotnet' @('build', $ProjectFile, '-c', 'Release', '-p:GeneratePackageOnBuild=false')
    # Some Cosmos packages (e.g. Cosmos.Build.Patcher) invoke Build/ResolveReferences
    # while packing to gather referenced task assemblies. --no-build makes MSBuild
    # reject those targets with NETSDK1085 even after a successful build.
    # Let pack invoke the required targets; avoid recursively packaging dependencies.
    Invoke-Checked 'dotnet' @('pack', $ProjectFile, '-c', 'Release', '-o', $PackageFeed,
        '-p:GeneratePackageOnBuild=false')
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

function Assert-Package([string]$Id, [string]$Version) {
    $Package = Join-Path $PackageFeed "$Id.$Version.nupkg"
    if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) {
        throw "Expected package missing: $Package"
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
        foreach ($Name in $BaseProjects) {
            $Id = if ($Name -eq 'Cosmos.Build.Analyzer.Patcher.Package') {
                'Cosmos.Build.Analyzer.Patcher'
            } else {
                $Name
            }
            Assert-Package $Id $PackageVersion
        }
    } else {
        foreach ($Name in $BaseProjects) {
            Pack-Project $Name
        }
    }

    # Rebuild BOTH architectures every run. The dependent projects share
    # release/ output paths even when the root has an RID-specific output path.
    # A previously existing release/ DLL can therefore belong to the other CPU.
    if ($UseExistingArchitectureBuilds) {
        Write-Warning '-UseExistingArchitectureBuilds is deprecated and ignored to prevent packaging mixed architectures.'
    }
    Invoke-Checked 'dotnet' @('build', 'src/Cosmos.Kernel/Cosmos.Kernel.csproj',
        '-c', 'Release', '-r', 'linux-x64', '-p:CosmosArch=x64', '--no-incremental')
    Stage-Architecture 'x64' 'linux-x64'

    Invoke-Checked 'dotnet' @('build', 'src/Cosmos.Kernel/Cosmos.Kernel.csproj',
        '-c', 'Release', '-r', 'linux-arm64', '-p:CosmosArch=arm64', '--no-incremental')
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
            '-o', $PackageFeed, '-p:NoBuild=true')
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
        'Cosmos.Kernel.SourceGenerators', 'Cosmos.Build.Analyzer.Patcher'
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
    Invoke-Checked 'dotnet' @('restore', 'examples/DevKernel/DevKernel.csproj',
        '-r', 'linux-x64', '-p:CosmosArch=x64')
    Invoke-Checked 'dotnet' @('publish', 'examples/DevKernel/DevKernel.csproj',
        '-c', 'Debug', '-r', 'linux-x64', '-p:CosmosArch=x64', '-o', 'output-x64')

    $IsoPath = Join-Path $RepoRoot 'output-x64/DevKernel.iso'
    if (-not (Test-Path $IsoPath -PathType Leaf)) {
        throw "dotnet publish completed but ISO is missing: $IsoPath"
    }
    Write-Host "`nDevKernel ISO created: $IsoPath" -ForegroundColor Green
    Write-Host 'QEMU was not launched. Run it manually when ready.' -ForegroundColor Green
}
finally {
    Pop-Location
}
