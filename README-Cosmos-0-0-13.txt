Cosmos OS 0.0.13 - incremental development release
==================================================

Validated input: Cosmos 0.0.12 Windows build (9 December 2026)
- Successful x64 and ARM64 builds; DevKernel ISO generated.
- 196 distinct warning sites: IDE0060=188, CA2201=7, NAOT0007=1.
- No compiler errors in provided build logs.

Changes
-------
1. Audio playback: starts the Core scheduler worker through an internal HAL
   bridge. The scheduler retains its existing bounded startup handshake.
   Audio errors also flow through System.Diagnostics.Log, not Core.IO.Serial.
   This removes direct Core calls from AudioPlayback, but the layer analyser
   reports at most one violation per referenced assembly; other System->Core
   references remain and NAOT0007 is NOT guaranteed to disappear.
2. Interop.Sys errno: implements thread-local SetErrNo/GetErrNo, rather than
   throwing away the value. The runtime Unix Marshal APIs call these plugs.
3. Name resolution: respects justAddresses for the optional returned host
   name while preserving the actual lookup name for cache and DNS requests.
   Null reverse-lookup addresses now fail argument validation.
4. Environment plug: validates null/empty variable names before returning
   the currently unsupported/unset result.
5. Adds source-level regression tests.

Remaining work
--------------
The runtime's CA2201 exceptions often implement required CLR exception
semantics (NullReferenceException, IndexOutOfRangeException,
OutOfMemoryException); do not replace them with different exception classes
just to silence CA2201. Many IDE0060 parameters are fixed ABI/plug slots and
also cannot be removed. Every warning remains enabled.

Deployment
----------
Place Cosmos-0-0-13.zip in Downloads and invoke UpdateAndRun.bat normally.
The existing run/commit commands and separate DEBUG log are unchanged.

Verification: source tests and ZIP hash validation only; no Windows/.NET
compiler or QEMU is available here. A fresh Windows build determines the
actual post-release warning count. The target remains 0 errors/0 warnings.
