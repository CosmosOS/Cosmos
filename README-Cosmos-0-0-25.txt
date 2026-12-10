Cosmos OS 0.0.25 — Native PAL argument and output validation
==============================================================

Applies after Cosmos 0.0.24. This is an incremental update intended for
UpdateAndRun.bat. The updater and persistent QEMU disk image are unchanged.

Core work:
- NativeAOT socket PAL entry points now check buffer lengths and null
  pointers, return EINVAL/EFAULT for malformed inputs, and clear output
  fields on failures rather than exposing stale caller data.
- getpeername/getsockname/get socket type and socket option getters now
  validate pointers and clear output lengths or result fields on failure.
- Native socket send/receive and message operations validate caller input
  and clear transferred-byte counts before returning bad descriptor.
- Socket-event registration and network-change APIs check invalid input,
  while remaining explicit about the absent native event backend.
- CPU utilisation sampling safely handles null state and a non-monotonic
  counter snapshot without unsigned arithmetic underflow.
- NativeAOT entry point names and parameter signatures are unchanged.

Important limitations:
Native BSD socket services, native memory-mapped files and dynamic libraries
are not implemented here. These changes do not claim they work. Some fixed
ABI parameters are still legitimately unused because no backend exists.
Do not remove their parameters to silence IDE0060. The unrelated NU5100,
NU5128, CA1819 and CA2201 warnings are not suppressed or fixed by this update.

Verification on the source reconstruction:
17 carried-forward release suites: 152 checks passed.
Runtime audit: 10 tests passed.
Foundation static checks passed.
No dotnet SDK or Windows/QEMU available in this environment. This package
has NOT been binary-compiled or boot-tested. The next Windows build log is
required to establish actual warnings/errors after 0.0.24 and 0.0.25.

Install:
1. Put Cosmos-0-0-25.zip in Downloads.
2. Run UpdateAndRun.bat.
3. If build fails, provide the new compiler and debug logs.
