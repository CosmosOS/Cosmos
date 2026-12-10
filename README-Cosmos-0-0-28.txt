Cosmos OS 0.0.28 — NativeAOT PAL export completion and MSBuild task package metadata
=======================================================================================

This incremental patch follows 0.0.27; apply with existing UpdateAndRun.bat.
It does NOT change that updater, disk image, boot partition, filesystem,
QEMU CPUs, shell, boot-time instrumentation, Git workflow or native ABIs.

Changes
-------
* Add six exports imported by the bundled .NET NativeAOT runtime:
  - SystemNative_SetIPv6MulticastOption
  - SystemNative_GetRawSockOpt
  - SystemNative_SetRawSockOpt
  - SystemNative_GetAtOutOfBandMark
  - SystemNative_FcntlGetFD
  - SystemNative_GetDefaultSearchOrderPseudoHandle
* Preserve exact argument types and entry point names from the bundled
  dotnet/runtime Interop declarations.
* Validate IPv6 multicast operation values and null pointers. Native BSD
  socket operations remain unavailable, and return a failure rather than
  falsely claiming success.
* Validate raw socket-option input/output lengths and null pointers,
  clearing output lengths on failing get requests.
* Initialise the out-of-band-mark output to 0 when it is valid, returning
  EBADF because the native socket backend is still unavailable.
* Return the documented unsupported results for FcntlGetFD and dynamic
  library default search handle, rather than leaving unresolved symbols.
* Correct Cosmos.Build.Ilc task-package semantics: set
  SuppressDependenciesWhenPacking=true. This is NOT NoWarn: dependencies
  needed at task runtime are already copied into tasks/netstandard2.0 by
  CopyProjectReferencesToPackage and CopyLocalLockFileAssemblies. It avoids
  advertising bogus compile dependencies in a build-task-only package,
  and is expected to resolve NU5128. Actual warning status awaits a
  Windows `dotnet pack` run.

Warnings and limitations
------------------------
* No compiler warnings were suppressed in the changed source/projects.
* NU5100 is still expected because NuGet checks task DLLs outside lib/;
  moving them into lib would incorrectly expose build tasks to projects.
* CA1819 remains for the Spectre.Console.Cli repeatable --hostfwd array.
  Array binding is intentional. We have not broken option parsing just
  to eliminate a diagnostic.
* IDE0060 for native stubs remains and needs functionality, not fake reads.
* Missing native BSD socket support, shared-memory mappings and dynamic
  shared-library loading are not implemented by this patch.

Verification
------------
174 source release regression checks pass (including 10 added in 0.0.28).
10 runtime-audit checks pass; foundation source checks pass.
ZIP entries and SHA-256 manifest are checked during package creation.
No Windows dotnet compiler or QEMU is present in this environment.
The patch has NOT been binary compiled or boot tested here.

Installation
------------
Put Cosmos-0-0-28.zip in Downloads; run UpdateAndRun.bat.
Build failure should still prevent QEMU launch automatically.
Keep your existing persistent virtual disk image; no disk migration needed.
