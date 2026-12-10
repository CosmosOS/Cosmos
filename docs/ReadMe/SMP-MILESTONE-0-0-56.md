# SMP milestone 0.0.56 — Hardware IPI delivery on existing xAPIC configuration

This milestone adds a **legacy xAPIC MMIO backend** to the existing experimental
x2APIC MSR IPI path. QEMU previously reported x2APIC *capability*, but the
bootstrap CPU ran with x2APIC *disabled*, making `smpipi` skip.

- The boot processor checks `IA32_APIC_BASE` and reuses the existing APIC mode.
- With xAPIC, the ICR high register selects a target APIC ID; the low register
  requests one fixed interrupt on vector `0xF1`.
- The AP-native assembly handler reads its local APIC ID, acknowledges EOI
  and returns with `iretq`.
- No unsolicited INIT/SIPI sequence, mode change or managed scheduler migration.
- The test IDT is intentionally limited; unexpected interrupts halt the AP.

**Important acceptance criterion:** Only actual QEMU output from `smpipi`
and `test smp-ipi` can establish successful physical IPI delivery. The
presence of compiled code does not establish delivery.

**Future milestone:** Dedicated robust AP exception/interrupt handling and
IPI-driven wake-up, then per-CPU managed runtime/TLS/GC coordination and
safe managed-thread scheduling across four CPUs.
