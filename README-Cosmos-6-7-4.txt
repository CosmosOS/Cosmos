Cosmos OS 6.7.4 - Build blocker hotfix
====================================
This is a changed-files patch to apply on top of Cosmos 6.7.3.

FIXED:
 - Fix Roslyn PublicAPI.Unshipped.txt entry for
   IScheduler.OnTick(PerCpuState cpuState, SchedulerThread? current, ulong elapsedNs).
   The 6.7.3 code changed this parameter to nullable but omitted the matching
   public API declaration, causing RS0016 + RS0017 and stopping compilation.
 - Avoid printing a false '0 warnings' total if native diagnostic capture
   contains no warning lines after a failed dotnet command. In that case the
   script now explicitly marks the native warning count as UNVERIFIED.

NO UNRELATED CHANGES:
 - No scheduler semantics changed from 6.7.3.
 - No warnings suppressed, analyzers disabled, or compiler settings weakened.
 - UpdateAndRun.bat run / commit behaviours retained unchanged.

IMPORTANT:
 - This patch fixes the two known build-blocking API errors, not all warnings.
 - The failed build printed 191 warnings for Cosmos.Kernel.Core. More warnings
   may follow when subsequent build stages resume.
 - Windows dotnet build and QEMU have not been run in this environment.

INSTALL:
  1. Place Cosmos-6-7-4.zip in Documents\Downloads (or usual Downloads).
  2. Run UpdateAndRun.bat (update -> build -> run only on success).
  3. Or UpdateAndBuild.bat for update and build only.
