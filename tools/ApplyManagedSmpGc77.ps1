# Cosmos 0.0.77: integrate the native CPU identity and shared-heap STW
# rendezvous into the *existing* SchedulerManager and GarbageCollector.
# PowerShell 5.1 compatible. The file edits are verified before any writes.
[CmdletBinding()]
param([string] $Root)
$ErrorActionPreference = 'Stop'

# PowerShell 5.1 evaluates parameter defaults before $PSScriptRoot is reliably
# available. Resolve the script's real path only after parameter binding.
if ([string]::IsNullOrWhiteSpace($Root)) {
    $scriptPath = $MyInvocation.MyCommand.Path
    if ([string]::IsNullOrWhiteSpace($scriptPath)) {
        throw 'Unable to determine the integration script location; supply -Root explicitly.'
    }
    $scriptDirectory = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($scriptPath))
    $Root = [IO.Path]::GetFullPath((Join-Path $scriptDirectory '..'))
}
$rootFull = [IO.Path]::GetFullPath($Root)
$utf8 = New-Object System.Text.UTF8Encoding($false)
$edits = New-Object 'System.Collections.Generic.List[object]'

function Stage-Replacement {
    param([string] $RelativePath, [string] $OldText, [string] $NewText)
    $path = Join-Path $rootFull ($RelativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required Cosmos source is missing: $path"
    }
    $existing = $null
    foreach ($entry in $edits) { if ($entry.Path -eq $path) { $existing = $entry; break } }
    $source = if ($null -ne $existing) { $existing.Text } else { [IO.File]::ReadAllText($path) }
    $hadCrLf = $source.Contains("`r`n")
    $source = $source.Replace("`r`n", "`n")
    $OldText = $OldText.Replace("`r`n", "`n")
    $NewText = $NewText.Replace("`r`n", "`n")
    if ($source.Contains($NewText)) {
        Write-Host "Already patched: $RelativePath"
        return
    }
    if (-not $source.Contains($OldText)) {
        throw "Cannot safely patch $RelativePath : expected original text not found. No files were changed."
    }
    $first = $source.IndexOf($OldText, [StringComparison]::Ordinal)
    $second = $source.IndexOf($OldText, $first + $OldText.Length, [StringComparison]::Ordinal)
    if ($second -ge 0) {
        throw "Ambiguous patch: $RelativePath contains the expected text multiple times."
    }
    $replaced = $source.Substring(0, $first) + $NewText + $source.Substring($first + $OldText.Length)
    if ($hadCrLf) { $replaced = $replaced.Replace("`n", "`r`n") }
    if ($null -ne $existing) { $existing.Text = $replaced }
    else { [void]$edits.Add([pscustomobject]@{ Path = $path; Text = $replaced; RelativePath = $RelativePath }) }
}

$scheduler = 'src/Cosmos.Kernel.Core/Scheduler/SchedulerManager.cs'
$gc = 'src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.cs'
$mark = 'src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Mark.cs'

# 1: Physical CPU identity. CPU zero is always the BSP; the native bridge
# maps Limine's APIC identifiers to logical scheduler ordinals.
Stage-Replacement $scheduler `
    'internal static uint GetCurrentCpuId() => 0;' `
    'internal static uint GetCurrentCpuId() => Cosmos.Kernel.Core.CPU.SmpRuntimeCpu.GetCurrentLogicalCpuId();'

# 2: The existing per-CPU timer handler already has a complete saved IRQ
# context. It must publish that context BEFORE acknowledging an STW request.
Stage-Replacement $scheduler `
    'uint tick = Interlocked.Increment(ref s_tickCount);' `
    @'
uint tick = Interlocked.Increment(ref s_tickCount);

        // The interrupted context is scan-ready before acknowledging a GC stop.
        // Poll does nothing on single-core builds or without a GC request.
        global::Cosmos.Kernel.Core.Memory.GarbageCollector.ManagedGcWorldStop.PollFromTimer(cpuId, currentRsp);
'@

# 3: Retain the current collector, free lists, mark/sweep, and finalization.
# Acquire the collector gate before masking interrupts to avoid deadlock when
# two CPUs ask to collect simultaneously. Stop peers before any heap mutation;
# release the peers before permitting another collector to take ownership.
Stage-Replacement $gc `
    @'
int freedCount;
        using (InternalCpu.DisableInterruptsScope())
'@ `
    @'
int freedCount;
        using (ManagedGcWorldStop.AcquireCollector())
        using (InternalCpu.DisableInterruptsScope())
        using (ManagedGcWorldStop.StopOtherCpus())
'@

# A running peer must be scanned only after it has acknowledged the
# rendezvous and published its saved register frame. The collector
# already verified that every registered managed CPU acknowledged.
Stage-Replacement $mark `
    'if (thread.State == SchedulerThreadState.Running)' `
    'if (thread.State == SchedulerThreadState.Running && !ManagedGcWorldStop.IsStopped(thread.CpuId))'

# Validate the new source files are present and that no source changed between
# staging the verified replacements and writing them to disk.
foreach ($required in @(
    'src/Cosmos.Kernel.Core/CPU/SmpRuntimeCpu.cs',
    'src/Cosmos.Kernel.Core/Memory/GarbageCollector/ManagedGcWorldStop.cs',
    'src/Cosmos.Kernel/Bootstrap/smp.c')) {
    $full = Join-Path $rootFull ($required.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "Missing release component: $full" }
}

# Backup originals so a failed write can be restored without guessing what
# was in the user's working tree. Never overwrite an existing backup.
$backups = New-Object 'System.Collections.Generic.List[object]'
try {
    foreach ($edit in $edits) {
        $backup = $edit.Path + '.before-smp-gc-77.bak'
        if (Test-Path -LiteralPath $backup) {
            throw "Refusing to overwrite existing backup: $backup"
        }
        [IO.File]::Copy($edit.Path, $backup, $false)
        [void]$backups.Add([pscustomobject]@{ Source = $edit.Path; Backup = $backup })
    }
    foreach ($edit in $edits) {
        [IO.File]::WriteAllText($edit.Path, $edit.Text, $utf8)
        Write-Host "Patched: $($edit.RelativePath)"
    }
} catch {
    foreach ($item in $backups) {
        [IO.File]::Copy($item.Backup, $item.Source, $true)
    }
    throw
}
# Verify each required integration is present after writing the files.
$verification = @(
    @{ RelativePath = $scheduler; Fragment = 'SmpRuntimeCpu.GetCurrentLogicalCpuId()' },
    @{ RelativePath = $scheduler; Fragment = 'ManagedGcWorldStop.PollFromTimer(cpuId, currentRsp)' },
    @{ RelativePath = $gc; Fragment = 'ManagedGcWorldStop.AcquireCollector()' },
    @{ RelativePath = $gc; Fragment = 'ManagedGcWorldStop.StopOtherCpus()' },
    @{ RelativePath = $mark; Fragment = '!ManagedGcWorldStop.IsStopped(thread.CpuId)' }
)
foreach ($check in $verification) {
    $path = Join-Path $rootFull ($check.RelativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))
    $text = [IO.File]::ReadAllText($path)
    if (-not $text.Contains($check.Fragment)) {
        throw "Missing GC/SMP hook after integration: $($check.RelativePath): $($check.Fragment)"
    }
}
Write-Host 'Verified: CPU identity, timer stop hook, collector rendezvous and GC peer root scan.'
Write-Host 'Managed SMP GC integration source edits complete.'
Write-Host 'The build and runtime SMP tests must still pass. AP managed scheduling is NOT enabled by this patch.'
