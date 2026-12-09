Cosmos Gen3 Multi-Kernel - update 6.7.0
========================================

This update continues the architecture verification stage.
It does NOT replace a working compiler, relabel the Linux NativeAOT target,
claim user-space microkernel functionality, or launch QEMU.

What's new:
  - Standalone source + linked ELF audit: AuditCosmosRuntime.bat
  - Audits PT_INTERP, DT_NEEDED, unresolved strong ELF symbols and CPU arch.
  - Flags possible syscall/SVC instruction bytes for manual review.
  - Source-backed report and 10 Python standard-library tests.

HOW TO INSTALL (same as 6.6):
  1. Save Cosmos-6-7-0.zip into your normal Downloads folder.
  2. Run UpdateAndBuild.bat from C:\OSDev\Cosmos-Git.
  3. After a successful build, run AuditCosmosRuntime.bat from that folder.
  4. Inspect artifacts\architecture-audit\latest.md.

The architecture audit requires Python 3.8+; the existing build does NOT.
If the DevKernel ELF is absent, source-only inspection is reported explicitly.
A passing ELF structural check is NOT proof of syscall freedom or boot success.

Tests: python -m unittest discover -s tools -p test_audit_cosmos_runtime.py -v
