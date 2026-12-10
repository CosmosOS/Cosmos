# SMP milestone 0.0.51 — shared-memory correctness

After 0.0.50's independent AP work mailboxes, the next requirement is synchronization under genuine parallel access to the same data. This update adds a second native job type that simultaneously increments one 64-bit counter from all APs using `__atomic_fetch_add`. Each AP also records its own contribution. The BSP checks the globally expected total, every AP's completion and CPU identity.

## Inside Cosmos

- `smpatomic`: all online APs perform a finite atomic workload, print per-CPU results and a PASS/FAIL summary.
- `test smp-atomic`: same runtime check through the Tests registry, output on screen and serial.
- `testall`: includes `smp-atomic` as a default kernel test.

The test requires secondary processors to be online. Busy mailboxes cause a clear failure instead of overwriting unfinished work. No file or disk writes are made.

## Remaining work

AP-local IDT and timers, interrupt/IPI dispatch, per-core managed thread/runtime state, GC rendezvous/stop-the-world coordination, and SMP-safe scheduler locking must be implemented and verified before any managed execution is enabled on APs.
