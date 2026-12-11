Cosmos OS 0.0.66 - AP-local spurious vector and interrupt arming order

- Install the AP-local test IDT before enabling the local APIC or IF.
- Assign a dedicated IRETQ-only spurious vector handler (no EOI).
- Preserve an existing valid APIC spurious vector, otherwise use 0xFF.
- Preserve the current APIC mode (xAPIC or x2APIC) and do not change BSP configuration.
- Clear AP-local task priority on explicit diagnostic arming.
- Continue using polled AP native-worker mailboxes. This is NOT interrupt-driven
  scheduler wakeup or proof of hardware IPI delivery.

Testing: native C syntax/warnings and assembly symbol checks on Linux.
Windows NativeAOT and QEMU tests have NOT been run on this system.

After a zero-warning build in QEMU:
  smpinfo
  smpirq
  smpsoftirq
  smpipi
  test smp-ipi

Commit: Cosmos 0.0.66: Install AP spurious-vector handler before IPI activation
