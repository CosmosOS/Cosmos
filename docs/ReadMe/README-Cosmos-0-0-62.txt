Cosmos 0.0.62 - Roslyn public API signature correction
====================================================

Fixes build regression from 0.0.61:
34 members of Cosmos.Kernel.System.Diagnostics.SmpHardwareDiagnostics
were registered in PublicAPI.Unshipped.txt without the required
'static ' prefix. Each produced an RS0016 error (actual public API
undeclared) and an RS0017 warning (nonexistent declaration).

Changed files:
  src/Cosmos.Kernel.System/SmpPublicAPI.Additions.txt
  tools/RegisterCosmosSmpPublicApi.ps1

The MSBuild target already installed in version 0.0.61 runs the
registration script before CoreCompile. This script now removes the exact
incorrect declarations and registers the correctly prefixed declarations.
It is idempotent, preserves unrelated API symbols and keeps a one-time
backup of the pre-normalization PublicAPI.Unshipped.txt.

No warnings or errors are suppressed. Native SMP and IPI code unchanged.
The Windows .NET build and QEMU test have not been run here.

Place Cosmos-0-0-62.zip in your configured Downloads folder, then launch
UpdateAndRun.bat. The updater should apply the delta and run a full build.
