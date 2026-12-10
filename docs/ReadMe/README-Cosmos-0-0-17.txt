Cosmos OS 0.0.17 - File PAL build repair
=======================================

Incremental install: apply 0.0.17 after 0.0.16 (which follows 0.0.15).
Place Cosmos-0-0-17.zip in Downloads and run UpdateAndRun.bat.

The 0.0.16 build reached the Cosmos.Kernel.Plugs project before stopping
with 19 errors (18 IDE0011 and one CS0161). At that point, the build had
already reported 124 distinct warnings; the full warning count is UNKNOWN.

Fixes:
- FileDescriptorTable.CopyDescriptor now returns PalError.SUCCESS after an
  exact-length copy consumes all requested bytes (CS0161).
- Added braces around all 18 if-statements identified as IDE0011 errors
  in FileDescriptorTable and InteropSysFilePlug.
- No changes to existing PAL method signatures, kernel layer references,
  CLI/Windows update commands, or compiled ABI.
- No analyzer/IDE/compiler warnings disabled or suppressed.
- Added regression checks for copy contract and brace style.

QEMU: retains the four-CPU default introduced in 0.0.15.
Debug logging: remains in Logs\BuildDebugOutput.txt.
Safety: failed builds still prevent QEMU launching.

The warning noted in PersistedFilesPlug.cs is not changed by this patch.
Many remaining IDE0060 warnings occur in fixed NativeAOT/plug signatures.
A full Windows compile (x64 and ARM64) is needed to establish both build
correctness and the true post-release warning count.
