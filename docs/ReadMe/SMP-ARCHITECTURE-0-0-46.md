# Cosmos SMP implementation status — 0.0.46

## Distinct execution states

1. QEMU vCPU enumeration is **not** proof of work on an AP.
2. The Limine x86-64 SMP response identifies APs and exposes a separate
   entry point and boot stack for each processor.
3. Native AP startup is implemented: APs enter a C dispatcher, publish an
   atomic online flag, compute an independent finite workload and publish a
   result with release semantics.
4. **Managed SMP is not yet implemented.** Its single-CPU scheduler and
   runtime cannot safely run CoreLib on APs at present.

## Memory ordering

The bootstrap CPU publishes CPU metadata and `extra_argument` before the
release store to `goto_address`. APs publish a digest before the release
store to `finished_epoch`. Readers use acquire loads. No GC object access
or managed call is permitted on APs in this release.

## In-guest acceptance

`test smp-native` must confirm four native online CPUs and a fresh work
epoch completed by every secondary CPU. `test smp-topology` and
`test smp-execute` remain intentionally distinct; they cannot pass just
because native AP workers execute.

## Remaining production SMP requirements

- Replace hardcoded `SchedulerManager.GetCurrentCpuId() => 0` with safe
  physical-CPU-to-dense-CPU mapping.
- Initialise per-CPU IDT/interrupt stack, APIC timers, IPIs and idle tasks.
- Use AP-local managed thread context, TLS and allocation contexts.
- Coordinate garbage collection and stack scanning across all CPUs.
- Make scheduler operations and locks safe for concurrent per-CPU execution.
- Replace native PAUSE polling with interrupt-driven low-power AP idle.
- Test four-way managed execution, memory, scheduling and failure recovery.

Native stage startup and host simulation do not establish full SMP.
