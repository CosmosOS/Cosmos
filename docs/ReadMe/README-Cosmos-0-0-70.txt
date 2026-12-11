Cosmos OS 0.0.70 — Native per-core heap ownership/collection proof

Adds a bounded, non-moving, AP-owned native heap arena to each Limine CPU record.
Each application processor performs its own fixed-slot allocate/root/collect/
release lifecycle. The smpheap command checks three local collection phases,
root preservation, counters and final zero live objects independently per AP.

SAFETY / NON-GOALS:
- These are native-only arenas, NOT the NativeAOT managed GC heap.
- Native-only work remains confined to AP stacks; no managed code runs on APs.
- Managed GC remains globally shared and BSP-only. No managed thread migration.
- No cross-CPU pointers, heap compaction, finalizers, ref barriers or managed GC roots.
- Do not change SchedulerDiagnostics.CpuCount based on smpheap PASS.
- This release proves the first per-core ownership principle, NOT full managed SMP.

Commands: smpinfo, smppark, smpheap, smpverify, smpipi.

Next requirement: NativeAOT managed collector must be split into separately
owned segments and safe cross-domain reference tracking, then scheduler must
support each AP's managed TLS/GC safe points/stack scans before AP scheduling.

Commit: Cosmos 0.0.70: Add native per-core heap allocation and collection validation
