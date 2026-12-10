Cosmos 0.0.41 - Diagnostic audit reliability

Delta release following Cosmos 0.0.40.

Updates tools/CheckCosmosDiagnostics.ps1 to inspect all three build logs
and deduplicate repeated compiler warnings/errors. It verifies a completed
DevKernel ISO build and can require staging for both x64 and ARM64.

Run after UpdateAndRun.bat:
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\CheckCosmosDiagnostics.ps1 -RequireBothArchitectures

The checker does not suppress warnings, modify Cosmos source, or launch QEMU.
This update alone does not establish that your local build is clean.
