# SMP milestone 0.0.50: per-CPU native dispatch

## Implemented
- One atomic mailbox per application processor.
- Submission rejects busy destinations and does not silently overwrite jobs.
- All-or-none broadcast checks mailbox availability before dispatch.
- CPU identity read from the executing CPU (x2APIC CPUID leaf 0x1F/0xB, or legacy fallback).
- In-kernel `smpmailbox` and `test smp-mailbox` check independent AP progress, identity and digests.

## Not yet implemented
- Managed threads scheduled on secondary CPUs.
- AP-local interrupt descriptor tables, timer interrupts, managed TLS/runtime initialization.
- SMP-safe garbage collection, thread migration, preemption and lock validation.
- Interrupt-driven AP idle (native workers still use PAUSE).

## Acceptance criteria before managed SMP can be claimed
1. All four CPUs enter the native AP code and pass per-core mailbox tests.
2. AP-local interrupts/timer and context switching are operational.
3. NativeAOT per-CPU thread context and GC stop-the-world rendezvous are safe.
4. `test smp-execute` observes real managed CPU time on CPUs 0, 1, 2 and 3.
5. Repeated stress and full kernel tests succeed without data loss or hangs.
