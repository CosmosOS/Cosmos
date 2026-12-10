Cosmos Gen3 0.0.53 — Experimental native x2APIC IPI delivery

Changes:
- Per-AP, statically allocated native IDTs (256 entries each).
- Dedicated x2APIC test vector 0xF1 with assembly handler.
- The handler records its actual hardware APIC ID and acknowledges EOI.
- Native C API and AOT-safe C# diagnostics bindings.
- New opt-in `smpipi` kernel command and extended `test smp-ipi`.
- Only active when x2APIC mode was already enabled; no mode transition.
- Default boot and `testall` do not arm AP-local interrupts.

Test after updating and booting:
  smpirq
  smpipi
  test smp-ipi
  test smp-native

CAUTION: `smpipi` is an experimental native interrupt test. It enables
interrupts on APs with a test-only IDT; unexpected non-test vectors halt
that AP. Run under QEMU, with serial logging retained. This is not a
production-ready AP interrupt controller and not managed SMP.

Limitations:
- Unsupported x2APIC modes report SKIP and are not modified.
- APs still use PAUSE for idle; HLT wakeups and AP-local timers are future work.
- Managed scheduling, per-CPU runtime state and GC rendezvous remain pending.
- No local full Windows Cosmos build or QEMU run was performed.
