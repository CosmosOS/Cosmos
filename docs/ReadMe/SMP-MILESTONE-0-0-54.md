# SMP milestone 0.0.54: linker repair

The 0.0.53 IPI experiment is blocked by unresolved native symbols in the
assembly handler. `s_ipi_received` and `s_ipi_last_apic_id` now have
linker-visible names, retaining their original storage and atomic accesses.

This is a **build fix**, not evidence of successful IPI delivery.
The IPI test is experimental and opt-in in QEMU. Managed SMP remains pending.
