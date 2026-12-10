Cosmos OS v0.0.56 — Native xAPIC hardware IPI delivery and automatic build audit
=============================================================================
Base version: 0.0.55; release type: delta

WHAT CHANGED
1. UpdateAndRun.bat now invokes tools\CheckCosmosDiagnostics.ps1 with
   -RequireBothArchitectures unconditionally after every build attempt,
   even if the build failed. Both failure paths block QEMU launch.
   Run/commit arguments deliberately do not build, so they do not issue a
   fresh build audit. Logs\BuildDiagnosticsAudit.txt is overwritten by the
   audit after the attempted build.
2. Native x86-64 SMP IPI now supports both already-active x2APIC and the
   legacy xAPIC MMIO mode observed in QEMU. No APIC mode transition occurs.
   In legacy xAPIC mode, the bootstrap validates a PRESENT higher-half
   mapping of the hardware APIC register page and skips if not available.
3. Secondary processors install their experimental native IPI test IDT,
   enable AP-local interrupts for the explicitly requested test, and
   acknowledge the fixed test interrupt via the matching APIC backend.
4. BSP sends individually targeted IPIs; the receiving AP publishes its
   hardware ID and increments the delivery counter. Existing commands
   check the received count and expected APIC ID.
5. Existing software interrupt, work mailbox and SMP atomic tests are kept.

TEST IN QEMU ONLY
Place Cosmos-0-0-56.zip in Downloads and use UpdateAndRun.bat.
After a clean build, Cosmos starts automatically. In its shell run:
  smpinfo
  smpirq
  smpsoftirq
  smpipi
  test smp-ipi

If the APIC register page is not mapped, the IPI test reports SKIP instead
of touching an unsafe address or switching processor APIC modes.
This is an experimental native CPU interrupt test. It does NOT implement
managed SMP scheduling, interrupt-driven native idle or per-CPU timers.
The AP experimental interrupt table halts the AP for unexpected vectors.

VERIFICATION
- Native C compiled with clang -Wall -Wextra -Werror.
- Assembly symbols checked with nm.
- No Windows build, boot test or hardware interrupt delivery was executed
  within the authoring environment: results must be checked on QEMU.
