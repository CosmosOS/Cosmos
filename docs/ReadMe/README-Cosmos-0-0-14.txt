Cosmos OS 0.0.14 - incremental development release
===================================================

Validated input: Cosmos 0.0.13 Windows build (9 December 2026)
- Successful x64 and ARM64 kernel builds; x64 DevKernel.iso generated.
- 192 distinct warning locations: IDE0060=184, CA2201=7, NAOT0007=1.
- Zero compiler errors in the four provided log files.

Changes
-------
1. AudioPlayer: move the remaining Core scheduler sleep decision behind the
   same internal HAL worker bridge introduced in 0.0.13. The scheduler-owned
   worker sleeps, and the boot/idle thread still waits via TimerManager.
   Other System->Core references may still produce NAOT0007; don't assume
   this makes the entire architecture compliant.
2. SocketPlug: reject nonzero SocketFlags on four byte[] send/receive methods
   instead of silently ignoring semantic requests such as Peek or DontRoute.
   Span overloads delegate to these validated entry points. Listen rejects a
   negative backlog, rather than ignoring this invalid input. The existing
   TCP listener still has its current limited pending-connection capacity.
3. BuildCosmos-Windows.ps1: route explicitly tagged [DEBUG] messages only to
   BuildDebugOutput.txt, not BuildNativeOutput.txt; filter duplicate DEBUG
   lines from the independent MSBuild file log before it is appended to
   BuildOutput.txt. Warnings, errors and regular progress remain visible and
   auditable. The dedicated debug file keeps all patcher traces.
4. Add focused static regression tests for the boundary, flags, and logs.

Warnings
--------
No warning diagnostics have been disabled, suppressed or downgraded.
The 0.0.13 baseline has 192 distinct warnings; this release targets five
IDE0060 sites in SocketPlug and the audio assembly dependency, but the
reduction is NOT verified. Remaining IDE0060 on required NativeAOT/plug
signatures must not be resolved by deleting ABI parameters. CA2201 may cover
specific required runtime exception types and also needs careful analysis.

Deployment
----------
Place Cosmos-0-0-14.zip in Downloads and invoke UpdateAndRun.bat normally.
The existing run/commit commands are unchanged.

Verification
------------
Source regression and audit checks and ZIP hashes validated offline. The
Windows/.NET build and QEMU are not available in this environment; a fresh
Windows build determines compiler warning totals and runtime behaviour.
Target remains zero warnings and zero errors without hiding diagnostics.
