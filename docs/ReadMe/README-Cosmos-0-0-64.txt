Cosmos 0.0.64 -- Descriptive Git commits and safer xAPIC IPI timeout
==================================================================
Base version: 0.0.63; release type: delta

CHANGES
1. tools/CommitCosmos-GitHub.ps1 now creates meaningful Git commit subjects.
   It prefers the newest staged Cosmos release note's title and version.
   For ordinary changes without release notes, it builds a description
   from the staged source areas. The commit body lists all staged paths.
   No fixed 'Cosmos source update <timestamp>' subjects.
2. The commit workflow retains strict repository/branch checks, generated
   file restrictions, diff --check, normal push and conflict-safe rebase.
3. src/Cosmos.Kernel/Bootstrap/smp.c: avoid unsigned retry-counter underflow
   while waiting for the xAPIC interrupt-command-register delivery-busy bit.
   Inspect the ICR busy bit after the bounded wait. If still busy, do NOT
   issue a new hardware IPI; refuse safely without changing APIC mode.

VALIDATION
- Native smp.c compiled for x86_64 with Clang -Wall -Wextra -Werror.
- Link-visible native interrupt symbols confirmed with nm.
- Full Windows PowerShell git workflow and QEMU IPI reception not run here.
- This update has no managed SMP scheduling, AP timers or idle HLT logic.

INSTALL
Put Cosmos-0-0-64.zip in C:\Users\daves\Documents\Downloads and
run UpdateAndRun.bat from C:\OSDev\Cosmos-Git.
After a successful build, test in QEMU with smpinfo, smpirq,
smpsoftirq, smpipi and test smp-ipi. Commit afterward with:
  UpdateAndRun.bat commit
The new commit subject should describe this 0.0.64 release.
