COSMOS OS 0.0.16 - HAL AUDIO BUILD FIX
=====================================

Install after Cosmos 0.0.15 by placing Cosmos-0-0-16.zip in Downloads
and running UpdateAndRun.bat in C:\OSDev\Cosmos-Git.

FIXED BUILD FAILURE
- CS0103 in Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs
  line 16: KernelFeatures belongs to the System layer, not HAL.
- Removed the incorrectly located HAL AudioEnabled accessor and its
  now-unneeded Core using statement.
- Cosmos.Kernel.System/Audio/AudioManager.cs now reads
  KernelFeatures.Audio directly in its own assembly, preserving the
  expected feature switch semantics and avoiding a HAL -> System dependency.
- Corrected the stale 0.0.15 regression test assertions, and added
  explicit 0.0.16 tests to protect this architectural boundary.
- HAL scheduler start and idle-safe sleep behaviour are unchanged.

UNCHANGED
- QEMU's four-vCPU defaults (both launchers) from 0.0.15.
- The update/run/commit commands; native package version 3.0.99.
- Debug traces remain in Logs\BuildDebugOutput.txt rather than console.
- No compiler warning or analyzer rule is suppressed.

VERIFY ON WINDOWS
1. Run UpdateAndRun.bat with the ZIP in Downloads.
2. Confirm HAL compiles and the complete x64/ARM64 source builds.
3. Check warning totals from all four build logs after completion.
4. Check QEMU launches with 4 CPUs and inspect how many are online.

The supplied 0.0.15 log ended early, so its 0 Warning(s) result is
NOT evidence that all 187 previous warning locations disappeared.
No Windows build or QEMU boot was performed when preparing this ZIP.
