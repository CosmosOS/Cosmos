Cosmos 0.0.71 -- Wire hardware CPU identity and stop-the-world coordination into the existing scheduler and GC

Base release: 0.0.70. Delta source release.

IMPLEMENTED
- Freestanding native x86-64 bridge identifies the current physical APIC ID
  and maps it to a logical scheduler CPU ID (BSP -> 0). Unknown IDs fail closed.
- New internal Core bridge SmpRuntimeCpu, using NativeAOT LibraryImport.
- ManagedGcWorldStop: collector-ownership serialization and bounded rendezvous;
  participating AP timer handlers publish interrupt-saved context before ACK.
- New PS5.1-safe source integration tool patches the existing SchedulerManager,
  GarbageCollector.Collect and GarbageCollector.Mark files. No GC replacement.
- GC retains its existing shared heap, mark/sweep and root-scanning logic.
- No runtime activation of secondary managed CPUs in this release.

IMPORTANT: because the three large existing files are not contained in this
incremental delta, run the integration tool once AFTER the updater has applied
this ZIP. The first updater build will not incorporate the integration edits.
Then run UpdateAndRun.bat again to rebuild the integrated source.

  powershell -NoProfile -ExecutionPolicy Bypass -File tools\ApplyManagedSmpGc71.ps1
  UpdateAndRun.bat

Run smpinfo / smppark / smpverify on the verified boot and confirm the BSP's
managed scheduler count remains one. Do NOT report managed SMP as complete.

PRECONDITIONS NOT YET IMPLEMENTED
- Real managed AP startup and per-CPU managed runtime/TLS initialization.
- Production-grade hardware wakeup for GC safepoints, and verified IRQ frames
  from each architecture.
- Concurrent allocation on multiple CPUs; complete root capture and locks.
- ARM64 hardware CPU identity mapping (native bridge is x64-only at present).

Compilers/auditors must not suppress warnings to pass. If integration patcher
fails its exact-source checks, do not force-edit or disable the audit.
