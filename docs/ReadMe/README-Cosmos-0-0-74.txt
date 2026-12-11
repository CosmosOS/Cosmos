Cosmos OS 0.0.74 — repair CS0414 in managed GC rendezvous

Change: Replace the fixed-buffer-backed static arrival table (whose indirect pointer reads and writes confuse Roslyn field usage analysis) with a statically initialized, fixed-size 64-element long[]; use Volatile.Read/Write directly on individual elements. Preserve epoch comparisons, timeouts, parking and fail-closed behaviour. No warning suppressions.

Allocation note: long[] is allocated once on type initialization; individual GC rendezvous operations do not allocate the array. Initialize this coordinator before enabling managed AP execution.

Windows build and QEMU are untested here. Apply as a delta atop 0.0.73 using UpdateAndRun.bat, then check that audit reports zero warnings/errors.
