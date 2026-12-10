Cosmos OS 0.0.48 — Native SMP targeting and integrity checks

Changes:
- Native dispatcher supports a unique workload targeted at an individual application processor (AP).
- AP target masks are published before epochs using atomic release/acquire ordering.
- Per-processor completed-job counters distinguish new work from stale results.
- A deterministic independent reference calculation verifies each AP's arithmetic result.
- smpprobe verifies results instead of only looking at completion epochs.
- smpstress runs four affinity/integrity rounds against each available AP.
- test smp-affinity provides an extended in-kernel PASS/FAIL test on screen and serial.
- test smp-native now verifies correct digests, not simply progress.

STATUS: This is native SMP, not managed multithreaded SMP. Managed scheduler and GC are still single-CPU.
WARNING: Native APs still PAUSE-poll when idle; low-power event-driven AP wakeup is future work.
VERIFICATION: strict GCC native syntax test; no Windows build/QEMU execution in this environment.
