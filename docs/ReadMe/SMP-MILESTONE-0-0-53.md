# SMP milestone 0.0.53: opt-in native interprocessor interrupts

## Interrupt delivery path

The BSP enables the IPI test only on explicit `smpipi` or
`test smp-ipi` invocation. The request is ignored unless the current
APIC mode is already enabled x2APIC. Each AP sets up its own persistent
256-vector test IDT, with vector 0xF1 as the delivery interrupt. An
assembly handler reads the **receiver's** APIC ID from x2APIC MSR
0x802, publishes the ID and atomic delivery count, writes EOI to MSR
0x80B and returns via IRETQ. The BSP targets one APIC ID at a time
through x2APIC ICR MSR 0x830. The kernel test compares the receiver
APIC ID with the intended target and checks exactly one acknowledgement.

Only the APs have their test-only IDT installed. Any unexpected vector
reaching that IDT halts that AP, rather than pretending it was handled.
The feature is experimental and opt-in. It does not reconfigure APIC
modes, enable a managed scheduler on APs or claim AP timer readiness.

## Runtime acceptance checks

- `smpirq`: per-CPU APIC, IDTR and IF snapshot (read only).
- `smpipi`: opt-in delivery of targeted test IPIs, one by one.
- `test smp-ipi`: test-case wrapper (extended suite).
- `test smp-execute`: remains the separate managed SMP acceptance test.

## Pending

AP local timer, HLT-based idle/wake, full exception/interrupt dispatch,
CPU-local managed runtime, GC safe-points and scheduler execution.

## Verification

GCC and Clang -Wall -Wextra -Werror passed for freestanding native
source. Kernel-model GCC object assembly inspected. Whole Cosmos build
and QEMU runtime operation are not verified in this environment.
