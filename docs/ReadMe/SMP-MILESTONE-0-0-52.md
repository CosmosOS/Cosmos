# Cosmos SMP milestone 0.0.52: interrupt discovery

## Complete in this delta

- Native x86-64 AP-local snapshot on every started CPU, including BSP.
- CPUID local APIC and x2APIC support flags.
- Processor-local IDTR base and limit sampled via `sidt`.
- Processor-local RFLAGS.IF sampled via `pushfq`.
- Release/acquire publication so BSP does not read incomplete snapshots.
- `smpirq` command and `test smp-irq-discovery` check on screen and serial.
- Public API inventory and XML documentation for the new diagnostics.

## Not yet implemented

- AP-local GDT/TSS and dedicated kernel-owned IDT/interrupt stacks.
- Local APIC initialization, IPI vector registration and EOI handling.
- An interrupt-driven AP work queue (the current AP mailbox loops use PAUSE).
- Per-CPU managed runtime TLS, GC cooperation and scheduler context switching.

**A successful capability snapshot is not successful IPI delivery.**

## Test gate

The in-kernel test fails if an advertised processor did not report its
capabilities, lacks a local APIC, or reports an unexpected hardware APIC ID.
This is a prerequisite test, not the final SMP acceptance test.

## Next milestone

Set up a kernel-owned IDT on every AP, configure and validate an IPI
vector, and switch AP idle from PAUSE polling to interrupt-driven waiting
under appropriate wakeup and race-handling protocols. Managed AP execution
remains gated on GC/runtime/scheduler hardening.
