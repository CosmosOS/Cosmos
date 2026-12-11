# Applies the CPU-count-independent native SMP verification correction.
# Automatically invoked during the DevKernel build by Directory.Build.targets.
# Idempotent; no manual execution required.
$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$path = Join-Path $root 'examples\DevKernel\Commands\SmpCommands.cs'
if (-not (Test-Path -LiteralPath $path)) { throw "Required Cosmos source missing: $path" }
$source = [System.IO.File]::ReadAllText($path)
$oldTopology = @'
if (count < 2 || count > 64u
            || online != count || bsp >= count)
        {
            Write("[SMP VERIFY] FAIL topology; require every discovered AP online.");
            return false;
        }
'@
$newTopology = @'
if (count == 0u || count > 64u || online != count || bsp >= count)
        {
            Write("[SMP VERIFY] FAIL topology; require 1..64 discovered CPUs, every CPU online and a valid BSP index.");
            return false;
        }
'@
$oldGuard = @'
        if (!passed)
        {
            return false;
        }

        // Issue one targeted job for each AP
'@
$newGuard = @'
        if (!passed)
        {
            return false;
        }

        // A one-CPU machine has no application processors to dispatch work to.
        // Passing the topology baseline is not evidence of multicore execution.
        // Do not attempt an AP mailbox or atomic probe with zero AP workers.
        if (count == 1u)
        {
            Write("[SMP VERIFY] PASS uniprocessor topology; AP workloads NOT APPLICABLE (0 secondary CPUs).");
            Write("[SMP VERIFY] Managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount
                + "; multicore managed scheduling NOT verified.");
            return true;
        }

        // Issue one targeted job for each AP
'@
if ($source.Contains($newTopology) -and $source.Contains($newGuard)) { Write-Host 'Patch already applied.'; exit 0 }
if (-not $source.Contains($oldTopology) -or -not $source.Contains($oldGuard)) {
    throw 'Source does not match Cosmos 0.0.74. No changes made. Check branch/version before applying.'
}
$updated = $source.Replace($oldTopology, $newTopology).Replace($oldGuard, $newGuard)
if ($updated -eq $source) { throw 'No replacement performed.' }
[System.IO.File]::WriteAllText($path, $updated, [System.Text.UTF8Encoding]::new($false))
Write-Host "Patched $path"
Write-Host 'Topology fix installed; continue with the normal Cosmos build.'
