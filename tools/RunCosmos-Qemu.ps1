#Requires -Version 5.1
<#
.SYNOPSIS
  Boots the most recently written Cosmos ISO in QEMU, without updating/building.
.DESCRIPTION
  Called by UpdateAndRun.bat run, or after a successful UpdateAndRun.bat build.
  Finds ISO files underneath the Cosmos checkout (skipping external sources and
  updater backups); picks newest LastWriteTimeUtc, not alphabetical filename.
  x64 boots from a persistent FAT32 fixed disk using Limine BIOS -> ELF kernel;
  ARM64 continues using the existing EDK2 + virtio-SCSI ISO path.
  x64 updates only boot files; it never recreates an existing Users partition.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Find-NewestCosmosIso([string]$Root) {
    $skip = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in @('.git', '.vs', '.idea', 'dotnet', 'node_modules', 'obj', 'packages', 'backups')) {
        [void]$skip.Add($name)
    }

    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Root)
    $latest = $null
    while ($pending.Count -gt 0) {
        $dir = $pending.Pop()
        foreach ($iso in (Get-ChildItem -LiteralPath $dir -Filter '*.iso' -File -ErrorAction Stop)) {
            if ($iso.Length -le 0) { continue }
            if ($null -eq $latest -or $iso.LastWriteTimeUtc -gt $latest.LastWriteTimeUtc -or
                ($iso.LastWriteTimeUtc -eq $latest.LastWriteTimeUtc -and
                 [string]::Compare($iso.FullName, $latest.FullName, [StringComparison]::OrdinalIgnoreCase) -lt 0)) {
                $latest = $iso
            }
        }
        foreach ($child in (Get-ChildItem -LiteralPath $dir -Directory -ErrorAction Stop)) {
            if ($skip.Contains($child.Name)) { continue }
            # Never scan symlinked trees outside the checkout.
            if (($child.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { continue }
            if ($child.FullName -match '[\\/]artifacts[\\/]cosmos-updater([\\/]|$)') { continue }
            $pending.Push($child.FullName)
        }
    }
    return $latest
}

function Find-QemuExecutable([string]$Architecture) {
    $exeName = if ($Architecture -eq 'arm64') { 'qemu-system-aarch64.exe' } else { 'qemu-system-x86_64.exe' }
    $override = if ($Architecture -eq 'arm64') { $env:COSMOS_QEMU_ARM64 } else { $env:COSMOS_QEMU_X64 }

    if (-not [string]::IsNullOrWhiteSpace($override)) {
        if (-not (Test-Path -LiteralPath $override -PathType Leaf)) {
            throw "QEMU override does not exist: $override"
        }
        return [IO.Path]::GetFullPath($override)
    }

    $command = Get-Command -Name $exeName -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -ne $command) { return $command.Source }

    $candidates = [Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        foreach ($relative in @(
            "Cosmos\Tools\qemu\$exeName",
            "Cosmos\Tools\qemu\bin\$exeName",
            "Programs\QEMU\$exeName")) {
            $candidates.Add((Join-Path $env:LOCALAPPDATA $relative))
        }
    }
    foreach ($prefix in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ([string]::IsNullOrWhiteSpace($prefix)) { continue }
        $candidates.Add((Join-Path $prefix "qemu\$exeName"))
        $candidates.Add((Join-Path $prefix "QEMU\$exeName"))
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return [IO.Path]::GetFullPath($candidate)
        }
    }
    throw "Could not find $exeName. Install QEMU (or 'cosmos install') or add it to PATH. You can also set COSMOS_QEMU_X64 / COSMOS_QEMU_ARM64 to its full path."
}

function Find-QemuDataDirectory([string]$Executable) {
    $exeDir = Split-Path -Path $Executable -Parent
    $candidates = @(
        (Join-Path $exeDir 'share\qemu'),
        (Join-Path $exeDir '..\share\qemu'),
        (Join-Path $exeDir '..\qemu\share\qemu')
    )
    foreach ($candidate in $candidates) {
        if (-not (Test-Path -LiteralPath $candidate -PathType Container)) { continue }
        if ((Test-Path -LiteralPath (Join-Path $candidate 'bios.bin') -PathType Leaf) -or
            (Test-Path -LiteralPath (Join-Path $candidate 'edk2-aarch64-code.fd') -PathType Leaf)) {
            return [IO.Path]::GetFullPath($candidate)
        }
    }
    return $null
}


function Find-BootImageStage([string]$Root) {
    # The Cosmos ISO target leaves exactly these staged files behind. Use
    # those original byte-for-byte payloads rather than extracting an ISO.
    $locations = @(
        (Join-Path $Root 'artifacts\obj'),
        (Join-Path $Root 'examples\DevKernel\obj')
    )
    $candidates = [Collections.Generic.List[object]]::new()
    foreach ($location in $locations) {
        if (-not (Test-Path -LiteralPath $location -PathType Container)) { continue }
        foreach ($dir in @(Get-ChildItem -LiteralPath $location -Directory -Filter 'iso_root' -Recurse -ErrorAction SilentlyContinue)) {
            $kernel = Join-Path $dir.FullName 'boot\DevKernel.elf'
            $loader = Join-Path $dir.FullName 'EFI\BOOT\BOOTX64.EFI'
            $biosSys = Join-Path $dir.FullName 'boot\limine\limine-bios.sys'
            $config = Join-Path $dir.FullName 'boot\limine\limine.conf'
            if ((Test-Path -LiteralPath $kernel -PathType Leaf) -and
                (Test-Path -LiteralPath $loader -PathType Leaf) -and
                (Test-Path -LiteralPath $biosSys -PathType Leaf) -and
                (Test-Path -LiteralPath $config -PathType Leaf)) {
                $candidates.Add([pscustomobject]@{ Path=$dir.FullName; Modified=(Get-Item -LiteralPath $kernel).LastWriteTimeUtc })
            }
        }
    }
    $latest = $candidates | Sort-Object -Property Modified -Descending | Select-Object -First 1
    if ($null -eq $latest) {
        throw 'No staged Limine boot files and DevKernel.elf found. Rebuild DevKernel before starting the fixed-disk profile.'
    }
    return $latest.Path
}

function Prepare-PersistentBootDisk([string]$Root, [string]$Stage) {
    if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        throw 'LOCALAPPDATA is required for the persistent disk location.'
    }
    $dataDir = Join-Path $env:LOCALAPPDATA 'Cosmos\Disks'
    New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
    $disk = Join-Path $dataDir 'DevKernel-x64.img'
    $builder = Join-Path $Root 'tools\Cosmos.BootDiskBuilder\Cosmos.BootDiskBuilder.csproj'
    if (-not (Test-Path -LiteralPath $builder -PathType Leaf)) {
        throw 'Cosmos boot disk builder project is missing.'
    }

    if (Test-Path -LiteralPath $disk -PathType Leaf) {
        # Existing images are NEVER re-partitioned, re-sized or re-created.
        # The builder verifies boot geometry and writes only FAT boot files.
        & dotnet run --project $builder -c Release --no-launch-profile -- refresh $disk $Stage | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Failed to update the boot partition. The persistent data partition was preserved.' }
    } else {
        # Create off to the side. Do not publish the disk unless the BIOS
        # installer succeeds, so a half-created disk cannot become permanent.
        $candidate = Join-Path $dataDir 'DevKernel-x64.img.creating'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            throw "Incomplete previous disk creation found: $candidate. Inspect it before deleting manually."
        }
        $limineExe = Join-Path (Split-Path -Parent $Stage) 'limine\limine.exe'
        if (-not (Test-Path -LiteralPath $limineExe -PathType Leaf)) {
            throw "Limine BIOS installer is missing: $limineExe. Rebuild the kernel to restage it."
        }
        & dotnet run --project $builder -c Release --no-launch-profile -- create $candidate $Stage | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Could not create the fixed disk; no old disk was overwritten.' }
        & $limineExe bios-install $candidate | Out-Host
        if ($LASTEXITCODE -ne 0) {
            throw "Limine BIOS installation failed. Incomplete image retained for diagnosis: $candidate"
        }
        Move-Item -LiteralPath $candidate -Destination $disk -ErrorAction Stop
        Write-Host 'Created bootable FAT32 disk with protected boot partition and blank Users partition.' -ForegroundColor Green
    }
    return $disk
}

try {
    $root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    if (-not (Test-Path -LiteralPath (Join-Path $root 'cosmos.slnx') -PathType Leaf)) {
        throw "This launcher must be in the Cosmos repository's tools folder: $root"
    }

    $iso = Find-NewestCosmosIso $root
    if ($null -eq $iso) {
        throw "No nonempty .iso found under $root. Build Cosmos first with UpdateAndBuild.bat."
    }

    # Use the ISO output directory / filename to distinguish generated x64
    # and ARM64 ISOs. No architecture marker = x64 (the existing DevKernel build).
    $arch = 'x64'
    if ($iso.FullName -match '(?i)(^|[\\/_.-])(arm64|aarch64)([\\/_.-]|$)') {
        $arch = 'arm64'
    }
    if (-not [string]::IsNullOrWhiteSpace($env:COSMOS_QEMU_ARCH)) {
        $requestedArch = $env:COSMOS_QEMU_ARCH.ToLowerInvariant()
        if ($requestedArch -notin @('x64', 'arm64')) {
            throw 'COSMOS_QEMU_ARCH must be x64 or arm64.'
        }
        $arch = $requestedArch
    }

    $qemu = Find-QemuExecutable $arch
    $dataDir = Find-QemuDataDirectory $qemu

    $logDir = Join-Path $root 'artifacts\qemu'
    New-Item -ItemType Directory -Path $logDir -Force | Out-Null
    $serialLog = Join-Path $logDir 'last-serial.log'
    # Do not let an older serial log be mistaken for the output of this run.
    if (Test-Path -LiteralPath $serialLog -PathType Leaf) {
        Remove-Item -LiteralPath $serialLog -Force
    }

    if ($iso.FullName.Contains('"')) { throw 'ISO paths containing double quotes are unsupported by QEMU.' }
    $driveIso = $iso.FullName.Replace(',', ',,')
    $fixedDisk = $null
    if ($arch -eq 'x64') {
        $stage = Find-BootImageStage $root
        $fixedDisk = Prepare-PersistentBootDisk $root $stage
    }
    $argsList = [Collections.Generic.List[string]]::new()
    if ($null -ne $dataDir) {
        $argsList.Add('-L')
        $argsList.Add($dataDir)
    }
    if ($arch -eq 'x64') {
        if ($fixedDisk.Contains('"')) { throw 'Disk paths containing double quotes are unsupported by QEMU.' }
        $driveDisk = $fixedDisk.Replace(',', ',,')
        foreach ($arg in @('-M', 'q35', '-cpu', 'max', '-smp', '4', '-m', '512M',
            '-device', 'ich9-ahci,id=cosmosahci',
            '-drive', "file=$driveDisk,if=none,id=cosmosdisk,format=raw",
            '-device', 'ide-hd,drive=cosmosdisk,bus=cosmosahci.0,bootindex=0',
            # Windows host: DirectSound playback through Intel HDA in QEMU.
            '-audiodev', 'dsound,id=cosmosaudio',
            '-device', 'intel-hda',
            '-device', 'hda-duplex,audiodev=cosmosaudio',
            '-boot', 'c', '-no-reboot', '-vga', 'std')) {
            $argsList.Add($arg)
        }
    } else {
        $firmware = 'edk2-aarch64-code.fd'
        if ($null -ne $dataDir) {
            $candidate = Join-Path $dataDir $firmware
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $firmware = $candidate }
        }
        foreach ($arg in @('-M', 'virt,highmem=off', '-cpu', 'cortex-a72', '-smp', '4', '-m', '512M',
            '-bios', $firmware, '-device', 'virtio-scsi-pci,id=scsi0',
            '-drive', "file=$driveIso,if=none,id=cosmoscd,format=raw,readonly=on,media=cdrom",
            '-device', 'scsi-cd,drive=cosmoscd,bus=scsi0.0,bootindex=0',
            '-boot', 'd', '-no-reboot', '-device', 'ramfb')) {
            $argsList.Add($arg)
        }
    }
    $argsList.Add('-serial')
    $argsList.Add("file:$serialLog")

    if ($arch -eq 'x64') {
        Write-Host 'Booting from persistent QEMU hard disk (Limine BIOS -> ELF kernel):' -ForegroundColor Cyan
        Write-Host "  $fixedDisk"
        Write-Host 'The 512-MiB FAT32 boot partition may be refreshed; the Users data partition is never recreated.'
    } else {
        Write-Host "Running newest Cosmos ISO (ARM64): $($iso.FullName)" -ForegroundColor Cyan
    }
    Write-Host "QEMU: $qemu ($arch; 4 virtual CPUs)"
    if ($arch -eq 'x64') {
        Write-Host 'QEMU audio: Intel HDA controller + duplex codec; Windows DirectSound playback.' -ForegroundColor Cyan
    }
    Write-Host "Serial output: $serialLog"
    Write-Host 'No Cosmos source update, kernel compilation or ISO generation is performed by this launcher.' -ForegroundColor DarkGreen
    $qemuArguments = $argsList.ToArray()
    & $qemu @qemuArguments
    if ($LASTEXITCODE -ne 0) {
        throw "QEMU exited with code $LASTEXITCODE. See any diagnostics above."
    }
    exit 0
} catch {
    Write-Host ("Cosmos QEMU launch failed: " + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
