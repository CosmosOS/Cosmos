Cosmos OS 0.0.61 - catch-up and strict-audit controller repair
===========================================================
Base: Cosmos 0.0.60 (also recovers missed 0.0.58 SMP source changes).

The build in the user's 2026-12-10 22:26 audit produced DevKernel.iso with
zero build errors but one real diagnostic:
  examples/DevKernel/Commands/SmpCommands.cs(72,49): NAOT0007

Cause: 0.0.60 was manually extracted while update chain 0.0.58 was skipped.
Version 0.0.60 contained launcher-only files and not the Core/User layer fix.

Changes:
- Re-include the actual 0.0.58 System-layer SMP facade and revised commands.
- Register the new facade's PublicAPI declarations when building System.
- Fix PowerShell controller Invoke-Child: native command stdout no longer
  pollutes its integer exit-code return value. Exit code 1 now displays as 1.
- Keep the strict zero-warning/zero-error diagnostics gate; no suppression.
- No changes to SMP native interrupt logic.

Put Cosmos-0-0-61.zip in C:\Users\daves\Documents\Downloads and run
UpdateAndRun.bat from C:\OSDev\Cosmos-Git. The latest ZIP is installed by
UpdateAndBuild.bat; base packages will be rebuilt for the facade.

Evidence: archive SHA256 validated; source boundary verified statically.
Not verified: full Windows .NET NativeAOT build; QEMU execution.
