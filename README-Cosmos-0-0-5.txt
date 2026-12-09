Cosmos OS 0.0.5 — public API build fix and ZIP version-series migration
======================================================================
PREVIOUS RELEASE: Cosmos-6-7-4.zip (6.7.4)
NEXT RELEASE:     Cosmos-0-0-5.zip (0.0.5)
FUTURE RELEASES:  0.0.6, 0.0.7, ... (the final number increases only)

BUILD FAILURE FIX
The Windows build stopped with 6 Roslyn public-API errors (RS0016 and RS0017)
in Cosmos.Kernel.System. The 6 errors originate in three public signatures
whose nullability had changed in 6.7.3:
  - MaskedAddress.Equals(object? obj)
  - Address.operator ==(Address? a, Address? b)
  - Address.operator !=(Address? a, Address? b)
The PublicAPI.Unshipped.txt entries now match those actual signatures. The
implementations are unchanged; this does not disable or suppress analyzers.

ONE-TIME VERSION MIGRATION REQUIRED
The old UpdateAndBuild.bat compares version numbers with [version], so it would
wrongly treat 0.0.5 as older than 6.7.4. For this release only:
  1. Download BOTH Cosmos-0-0-5.zip and ActivateCosmos-0-0-5.bat.
  2. Put both files beside each other in your Downloads folder.
  3. Run ActivateCosmos-0-0-5.bat (double-click or from a terminal).
  4. It checks the ZIP, backs up and installs the new UpdateAndBuild.bat,
     then calls UpdateAndRun.bat for normal update/build/QEMU-on-success.
  5. Future 0.0.z updates use UpdateAndRun.bat normally, without activation.
The activation BAT defaults to C:\OSDev\Cosmos-Git. Pass the repo path as its
first argument if different.

The updated ZIP sorter prefers the newest 0.0.z release even when old
Cosmos-6-7-z.zip files are still in Downloads. It never downgrades from an
installed 0.0.z version to a legacy series. It preserves existing run and
commit commands unchanged.

WARNINGS AND VALIDATION
The failure log reports 12 warnings and 6 errors for the stopped System build.
The 12 include 8 CA1819, 2 RS0022, 1 IDE0060 and 1 NAOT0007. These warnings
are NOT fixed in this targeted release. In particular the architecture-layer
warning NAOT0007 needs a real design correction, not analyzer suppression.
A build that proceeds past these six API errors may expose other errors or
warnings that were not reached before. 0 warnings and 0 errors remain the goal.

Static source/API manifest, ZIP checksums, and update-version selection have
been checked here. A Windows dotnet build and QEMU boot have not been run.
