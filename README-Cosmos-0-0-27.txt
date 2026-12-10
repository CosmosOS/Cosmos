Cosmos OS 0.0.27 — Complete the NativeAOT IPv6 SocketAddress PAL seam
==========================================================================

Incremental source patch applied after 0.0.26 with UpdateAndRun.bat.
This release does not change the updater, QEMU, boot media, drive names,
partition table, user-volume disk image, boot-time accounting or git flow.

Changes
-------
1. Implement SystemNative_SetIPv6Address with the exact fixed native
   signature expected by the bundled dotnet/runtime P/Invoke declaration.
   The native export was missing before; IPv6 endpoint construction could
   fail with an unresolved SystemNative_SetIPv6Address symbol.
2. Validate sockaddr_in6 storage (>=28 bytes) and source IPv6 address
   length (>=16 bytes) before any pointer access; distinguish EINVAL from
   EFAULT, and do not return success when the input is invalid.
3. Populate Linux sockaddr_in6's family (offset 0), IPv6 address (offset
   8, 16 bytes), and scope ID (offset 24) without modifying the caller's
   port and flow-info fields. The existing GetIPv6Address uses matching
   offsets. No general native socket backend is claimed.
4. Add six source checks that compare NativeAOT socket address P/Invoke
   entry points against provided unmanaged exports, check the exact new
   signature and verify validation and layout.

Verification
------------
164 source release regression tests pass (up to 0.0.27).
10 runtime-audit tests pass; foundation source checks pass.
Package hash and ZIP integrity checks pass.
These are source-level checks only. Windows build and QEMU boot have NOT
been verified here (no dotnet/QEMU available). They are the next step.

Warning status
--------------
No diagnostics were disabled, no native signatures were removed or changed,
and no artificial use of unused parameters was introduced. This release
fixes one missing ABI export, not the NU5100/NU5128 task-packaging warnings,
the CA1819 CLI binding warning, or the remaining IDE0060 stubs.

Installation
------------
Put Cosmos-0-0-27.zip in Downloads and run UpdateAndRun.bat.
Run normal build and confirm the shell starts. A basic managed IPv6
IPEndPoint/SocketAddress serialization test can then exercise the export.
Do not delete or reformat the persistent disk image.
