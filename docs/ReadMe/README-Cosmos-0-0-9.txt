Cosmos OS 0.0.9 -- scheduler wake fix and warning cleanup
===========================================================

Place Cosmos-0-0-9.zip in the normal Downloads folder, then run
UpdateAndRun.bat (update -> build -> QEMU after successful build).
The existing 'run' and 'commit' parameters remain intact.

Source corrections:
- Timer IRQ now checks expired sleeping threads even when the CPU has no
  current thread; the scheduler uses its existing IRQ-exit reschedule request.
- Removed the unused private GC pinned-allocation flag argument. The allocation
  routing and later finalizer/flag logic remain in place.
- ARM64 fatal exception logging includes the received interrupt identifier.
- Font.Data now exposes ReadOnlySpan<byte> rather than a mutable array property;
  Canvas's glyph renderer reads the span with no copying or allocation.
- SyntheticAccess.Data now exposes a writable Span<byte>, matching its existing
  writable Window property. The span aliases the same test-provided bytes.
- PublicAPI.Unshipped.txt was updated for both property type changes to avoid
  RS0016/RS0017 mismatches.

API compatibility: the Data property type changes are intentional, and callers
expecting a byte[] must adapt to the new Span/ReadOnlySpan contracts. External
source targeting those properties may need a corresponding edit. No other
public API contracts were deliberately changed.

No warnings have been hidden or suppressed. This release addresses 5 warning
locations from the 0.0.8 build, but the real warning count must be checked
using the Windows .NET 10 compiler. Source-only tests do not verify booting.

Verification on the producing machine:
    python tools/test_release_0_0_9.py
    python tools/verify_foundations.py
    python tools/test_audit_cosmos_runtime.py

Logs remain under Logs\BuildOutput.txt, Logs\BuildMSBuildOutput.txt,
Logs\BuildNativeOutput.txt, and Logs\BuildDebugOutput.txt.
