Cosmos OS 0.0.51 - Native SMP shared-memory synchronization milestone

Changes:
* Secondary processors now execute a synchronized shared-memory atomic workload.
* Each active AP independently contributes exactly 4,096 atomic increments to one shared 64-bit counter.
* New commands: smpatomic and test smp-atomic. Both report to screen and serial debug.
* Existing mailboxes, arithmetic probes and per-CPU execution remain available.
* SMP shared-memory jobs are rejected while another job is in progress.

Status: Native synchronization milestone only. The managed scheduler and GC still run on BSP only.
Verification: GCC strict C syntax and host-side concurrency simulation; Windows/QEMU execution pending.
