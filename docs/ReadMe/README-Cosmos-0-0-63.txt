Cosmos 0.0.63 -- DevKernel SMP diagnostics namespace correction
===============================================================
Base release: 0.0.62

Problem identified in the user's 2026-12-10 build:
- Both native/core architecture builds and the PublicAPI analyzer complete.
- DevKernel compilation fails with 35 CS0104 errors in TestCommands.cs.
- Two classes are imported with the same short name:
    Cosmos.Kernel.Core.CPU.SmpHardwareDiagnostics
    Cosmos.Kernel.System.Diagnostics.SmpHardwareDiagnostics

Fix:
- Add a C# using-alias so all existing SmpHardwareDiagnostics references
  in TestCommands.cs resolve to Cosmos.Kernel.System.Diagnostics.
- Retain the entire previous test suite, including SMP software interrupt
  and IPI test cases. Do not weaken analyzer settings or suppress warnings.
- Do not alter native xAPIC/x2APIC or SMP delivery code.

Verify on Windows:
1. Put Cosmos-0-0-63.zip into C:\Users\daves\Documents\Downloads.
2. Run C:\OSDev\Cosmos-Git\UpdateAndRun.bat.
3. The build audit must show zero errors AND zero warnings before QEMU starts.
4. In QEMU use: smpinfo; smpirq; smpsoftirq; smpipi; test smp-ipi.

Validation carried out locally: source matches the previously released
0.0.55 TestCommands.cs whose line numbers match the current build log;
only the alias/comment was added. ZIP integrity and checksums verified.
Windows compilation and QEMU execution are NOT available in this environment.
