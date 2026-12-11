Cosmos OS 0.0.69 — Native AP rendezvous foundation for managed SMP

This release introduces a native secondary-CPU park/resume protocol, a bounded smppark test, and public diagnostics through Kernel.System. It does NOT enable managed scheduling on APs or a shared multiprocessor GC. The current managed scheduler must still treat its CPU count as one.

Safety properties:
- Refuses a stop request while native mailboxes have outstanding work.
- Serializes stop requests and holds the work-submission gate until release.
- Each AP acknowledges only at the boundary between finite native tasks.
- Releases APs in a finally clause when the in-guest test completes.
- Does not modify BSP interrupts, GC globals, AP stacks or persistent disks.

Next required stages before enabling managed AP execution:
1. Identify and refactor runtime scheduler implementation for per-CPU run queues and preemption.
2. Allocate AP-local managed execution contexts, TLS, GC thread state and dedicated stacks.
3. Integrate a GC stop-the-world handshake for ALL running managed threads (including the BSP), enumerate each thread's stack roots, and enforce memory barriers.
4. Verify object allocation, GC relocation, and thread migration under sustained 4-CPU stress.

Run smppark after boot, then smpverify and smpipi. Do not mistake a PASS for managed GC readiness.
Commit title: Cosmos 0.0.69: Add native AP quiescence rendezvous for SMP runtime integration
