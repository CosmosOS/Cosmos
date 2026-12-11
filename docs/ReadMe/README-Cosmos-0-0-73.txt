Cosmos OS 0.0.73 - Fix GC arrival table initialization warning

Base: 0.0.72

The previous build completed and produced DevKernel ISO but the strict audit
correctly blocked execution due to one CS0649 warning:

  ManagedGcWorldStop.cs(27,33): field s_arrivals is never assigned.

CS0649 is distinct from the earlier CS0169 warning. The backing struct for the
64-entry fixed buffer is now explicitly initialized to its zero state in its
static field declaration. This preserves the fixed-buffer layout and the
per-CPU epoch handshake without introducing a collector-time reset or
suppressing the compiler diagnostic. The redundant standalone read added in
0.0.72 is removed.

No change to the GC rendezvous semantics, scheduler, or heap management.
NativeAOT compilation and QEMU execution are still to be verified on Windows.

Commit title:
Cosmos 0.0.73: Explicitly initialize SMP GC rendezvous arrival storage
