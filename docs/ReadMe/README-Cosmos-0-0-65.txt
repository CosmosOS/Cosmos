Cosmos OS 0.0.65 - Correctly scope expected build-tool warnings
Base: 0.0.64

The 0.0.64 ISO built successfully, but diagnostics correctly blocked QEMU
because six warning locations remained (CA1819 x1, NU5100 x5).

1. Cosmos.Build.Ilc is an MSBuild TASK package. Its DLL and private dependencies
   must remain under tasks/netstandard2.0 and are not ordinary references.
   The NU5100 check incorrectly assumes they should be in lib/.
   This release explicitly excludes NU5100 for THIS project only, as in the
   Microsoft MSBuild custom-task packaging guide. Package layout unchanged.
2. Cosmos.Tools RunSettings declares repeatable Spectre.Console.Cli options
   as arrays. CA1819 conflicts with those required public option types.
   This release explicitly excludes CA1819 for THIS project only.

These are documented, project-scoped diagnostic exclusions, NOT source fixes.
All other warning codes and all errors remain active. The diagnostic audit
still refuses QEMU if any other warnings/errors are emitted. No kernel native
code or SMP logic was modified.

Recommended validation: UpdateAndRun.bat; verify Logs/BuildDiagnosticsAudit.txt
reports zero warnings/errors, then in QEMU run smpirq, smpsoftirq, smpipi,
and test smp-ipi. Hardware delivery has not been validated by this package.
