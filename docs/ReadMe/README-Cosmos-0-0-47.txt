Cosmos OS 0.0.47 - SMP compiler/analyzer correction
Base version: 0.0.46

Fixes a build-blocking error in Cosmos.Kernel.Core introduced by 0.0.46.
- Added documentation for HasStarted, ProcessorId, and ApicId (CS1591).
- Declared the new public SMP diagnostics API in PublicAPI.Unshipped.txt (RS0016).
- Preserves native AP bring-up and SMP command implementation from 0.0.46.

The generated interop warnings in LibraryImports.g.cs are consequences of
RS0016, not reasons to edit generated files. No analyzer suppressions added.

NOTE: This patch is checked for packaging and source consistency only. Full
Windows dotnet/NativeAOT build and QEMU boot remain to be verified. The existing
SMP stage runs native workers on APs, not managed scheduler threads.
