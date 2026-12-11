Cosmos OS 0.0.72 - Fix GC rendezvous fixed-buffer CS0169 warning

Base: 0.0.71

The 0.0.71 build completed its DevKernel ISO and reported no errors, but
its strict diagnostics audit blocked QEMU on one warning:

  ManagedGcWorldStop.cs(27,33): CS0169 s_arrivals is never used

The field is the actual unmanaged storage for each managed CPU's GC-stop
acknowledgement epoch. It must not be removed. C# compiler usage analysis
does not count access exclusively via the fixed buffer member as an
explicit read of the containing field.

This delta makes that read explicit, preserving the storage and handshake.
No warning IDs are suppressed. No change is made to collector lock,
interrupt masking, mark/sweep, scheduler, or AP wakeup semantics.

Build and QEMU execution must be verified on the Windows host. The full
four-core managed scheduler and root capture are still not enabled.

Commit title:
Cosmos 0.0.72: Fix unused-field warning in SMP GC rendezvous storage
