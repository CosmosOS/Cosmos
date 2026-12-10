Cosmos OS 0.0.24 — NativeAOT Boxing.cs compile repair
======================================================

Requires the installed 0.0.23 update. Place Cosmos-0-0-24.zip in Downloads,
then run your unchanged UpdateAndRun.bat. No changes to the updater, QEMU
four-vCPU configuration, persistent disk image, boot time, or shell commands.

Cause: C# compiler error CS0104 in Core/Runtime/Boxing.cs line 120.
The unqualified name ExceptionIDs resolves both to
System.Runtime.ExceptionIDs and to
Cosmos.Kernel.Core.Runtime.ExceptionHandling.ExceptionIDs.

Fix: Fully qualify the original Cosmos runtime ExceptionIDs reference:

  global::Cosmos.Kernel.Core.Runtime.ExceptionHandling.ExceptionIDs.NullReference

This retains the required NullReference exception and the RhUnbox2 NativeAOT
entry-point signature. Only one source expression has changed. No warnings
are suppressed, no params removed, and no runtime contract replaced.

The 0.0.23 Windows build was stopped by this error before completing all
projects; its warning count is therefore not a full warning inventory.
Additional warning categories observed in the logs: NU5100 and NU5128
in Cosmos.Build.Ilc's NuGet package, plus CA1819 in Cosmos.Tools.
These require separate review against their full project sources.

Checks: source-level tests, exact source diff, and ZIP SHA-256 manifest
verification. Windows compiler and QEMU execution could not be run here.
