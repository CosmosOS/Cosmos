Cosmos OS 0.0.46 — FIRST-STAGE NATIVE SMP BRING-UP
===================================================

This release goes beyond the previous SMP test: Limine's x86-64 SMP
protocol starts secondary processors executing independent, freestanding
C code. Each AP has its own Limine stack, startup record, APIC ID, online
flag and independently computed work result. The boot CPU can dispatch a
work epoch to the APs, and DevKernel can verify the work from inside Cosmos.

Commands:
  smpinfo           Limine CPU inventory and native AP startup.
  smpprobe          Dispatch independent native arithmetic to APs.
  help tests        Full kernel test listing.
  test smp-native   Verify the new native AP work epoch.
  test smp-topology Require >=4 online MANAGED scheduler CPUs.
  test smp-execute  Verify managed CPU time on four distinct CPUs.

IMPORTANT: NOT YET FULL MANAGED SMP
-----------------------------------
APs execute ONLY the native SMP worker function. The existing managed
scheduler still initializes for ONE CPU, and GetCurrentCpuId() currently
returns 0. This release does not pretend otherwise. Running managed code
on APs before per-CPU runtime thread state, interrupt/TLS setup and GC
rendezvous are safe could corrupt memory.

The native AP worker waits using x86 PAUSE, which still consumes CPU time
in QEMU. This is a proof-of-execution foundation, NOT an efficient SMP
idle scheduler. 'Native online' does not mean 'managed scheduler online'.

This patch changes boot libraries, native bootstrap and Core; a full
rebuild of local NuGet packages is required (rebuildBasePackages=true).
ARM64 retains its existing boot path; native AP launch is x86-64 only.

Verification done: strict GCC C syntax; host pthread simulation with four
virtual workers online and three APs completing native work; ZIP CRC and
SHA256. Not done: .NET/NativeAOT build, boot under QEMU, or actual hardware
SMP validation. Those require your next Windows build and in-kernel tests.

Next: AP-local IDs/TLS/IDTs/timers; AP scheduler loops and wakeup IPIs;
per-CPU managed allocation contexts; stop-the-world GC coordination;
per-core queue scheduling and migration; low-power interrupt-driven idle.
