Cosmos OS incremental source update 0.0.36
==========================================
Base update: Cosmos-0-0-35.zip
Branch: Multi-Kernel-Development

This is a changed-files ZIP for UpdateAndRun.bat.

1. NativeTcpSocketBackend.cs
   Initialize out parameters to zero on invalid/closed socket reads.
   A descriptor which is closed or has no connected peer no longer returns
   stale local/remote address data or buffered-byte counts alongside an error.
   Successful descriptors retain their prior behaviour.

2. tools/CheckCosmosDiagnostics.ps1
   A read-only audit of compiler diagnostics in Logs/BuildMSBuildOutput.txt
   (with fallbacks) that lists distinct warnings/errors and exits nonzero
   when diagnostics are present. Its output is saved to
   Logs/BuildDiagnosticsAudit.txt.

   Run after UpdateAndRun.bat builds:
     powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\CheckCosmosDiagnostics.ps1

These are incremental source and diagnostic improvements, not verification
that the earlier IDE0060, CA2201 or NAOT0007 exceptions eliminate all warnings.
No Windows NativeAOT build or QEMU test has been run in this environment.
