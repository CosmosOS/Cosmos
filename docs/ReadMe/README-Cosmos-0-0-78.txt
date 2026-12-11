Cosmos OS 0.0.78 — consolidated SMP and multi-kernel architecture milestone

This package REPLACES the uninstalled 0.0.75 and 0.0.76 ZIPs.
Download only Cosmos-0-0-78.zip into your Downloads directory and run
UpdateAndRun.bat from the Cosmos repository root. Installation of 75/76
is NOT required. Existing installed 0.0.77 may be updated to 0.0.78.

Included changes:
- CPU-count-independent native smpverify topology validation (single-CPU
  is valid; AP-only workloads are explicitly NOT APPLICABLE when absent).
- KernelCapability flags and KernelArchitectureRequirements activation gates
  for Monolithic, Microkernel, Hybrid, and Custom architecture families.
- 13 standalone architecture-contract regression checks.
- Automatic, idempotent source correction during the DevKernel build;
  no separate command should be necessary.

Manifest product: Cosmos Gen3 Multi-Kernel
Manifest version: 0.0.78
Rebuild base packages: yes

To run architecture-contract tests separately:
  dotnet run --project tests/Cosmos.Kernel.Contracts.ArchitectureTests/Cosmos.Kernel.Contracts.ArchitectureTests.csproj -c Release

These are contracts and foundations, NOT proof of runtime microkernel,
hybrid, or managed multi-CPU scheduling. Windows compilation and QEMU boot
are not verified by this packaging operation.
