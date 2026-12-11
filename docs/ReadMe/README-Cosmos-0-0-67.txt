Cosmos OS 0.0.67 - Per-destination SMP interrupt telemetry and verification
=========================================================================

Purpose:
This release increases the observability of real xAPIC and x2APIC hardware
interrupt delivery and adds a bounded native SMP verification suite.

Changes:
- New native per-APIC-ID hardware interrupt counters for APIC IDs 0..255.
- Separate native counter for APIC spurious interrupts. Spurious interrupts
  still return via IRETQ without issuing an EOI.
- The IPI handler increments the matching target counter before acknowledging
  hardware delivery. Existing global count and last receiver remain available.
- New Core -> System bridge for IpiReceivedForApicId and
  IpiSpuriousReceivedCount. Core and System Roslyn API signatures registered.
- 'smpipistats' shows read-only per-CPU delivery and spurious counters.
- 'smpipi' verifies that the intended target counter incremented exactly once
  (for APIC IDs 0..255) in addition to global count and receiver ID.
- 'smpverify' runs topology, AP identity, interrupt prerequisites, targeted
  native mailbox jobs, deterministic digest validation and cross-CPU atomic
  increment verification. It does NOT enable hardware interrupts.

Safety:
- No AP-local managed runtime, scheduler or garbage-collector work.
- No automatic hardware IPI activation at startup.
- Hardware IPIs are still explicitly activated only via 'smpipi'.
- No change to persistent disk layout, storage contents or user data.
- For x2APIC IDs above 255, per-destination counters are explicitly reported
  unavailable; global count and last receiver continue to be verified.

Validation:
- Native Clang x86-64 -Wall -Wextra -Werror: passed.
- Native Clang object defines all new symbols: passed.
- ZIP archive + SHA256 verification: passed.
- Full managed NativeAOT Windows build and QEMU delivery: NOT run here.

Suggested in-guest verification:
  smpinfo
  smpirq
  smpverify
  smpipistats
  smpipi
  smpipistats
  test smp-ipi  (only if registered by the current guest)

Expected commit title:
  Cosmos 0.0.67: Add per-target IPI telemetry and native SMP verification
