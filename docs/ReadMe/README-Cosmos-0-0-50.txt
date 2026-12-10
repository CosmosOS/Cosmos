Cosmos OS 0.0.50 — SMP milestone: AP-local native work queues and CPU identification

Adds a separate atomic one-slot work mailbox to each online application processor.
A pending request cannot be overwritten; a busy mailbox makes submission return
zero instead of silently dropping work. Broadcast dispatch is all-or-none.

Captures the real local APIC ID from each executing processor using CPUID, and
compares it against Limine's recorded LAPIC ID.

New in-guest commands/tests:
  smpinfo
  smpmailbox
  smpprobe
  test smp-mailbox
  test smp-native
  smpstress

Console and serial logging remain in place. The native workers are intentionally
not managed scheduler targets. Managed SMP requires per-CPU context/timers,
interrupt routing, GC safepoint coordination, and NativeAOT runtime thread
state support. QEMU -smp 4 alone does not establish managed SMP.

This is an incremental delta on 0.0.49. Rebuild the base packages.
This release has been checked with GCC C syntax and a host test, but has NOT
been built on Windows or booted in QEMU.
