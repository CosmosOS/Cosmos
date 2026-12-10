Cosmos OS 0.0.60 - UpdateAndRun launcher path repair
======================================================

The 0.0.59 launcher still failed before building with:
  [IO.Path]::GetFullPath($RepositoryRoot): Illegal characters in path.

Root cause: the launcher depends on a repository-path string passed through
cmd.exe into PowerShell. Quoting and path normalization at that boundary are
fragile, and the earlier trailing-dot workaround did not solve this on the
user's Windows installation.

Corrections:
- UpdateAndRun.bat no longer passes -RepositoryRoot at all.
- tools/InvokeCosmosUpdateAndRun.ps1 derives the repository root directly
  from its own PSScriptRoot, using the parent folder of tools.
- No kernel/SMP source was modified; no diagnostics are disabled.
- run, commit, and normal update/build modes remain supported.

MANUAL INSTALLATION REQUIRED (because the broken launcher cannot install):
  Expand-Archive -LiteralPath "$env:USERPROFILE\Downloads\Cosmos-0-0-60.zip" -DestinationPath "C:\OSDev\Cosmos-Git" -Force

Then:
  Set-Location 'C:\OSDev\Cosmos-Git'
  .\UpdateAndRun.bat

Alternatively, check the launcher without rebuilding using:
  .\UpdateAndRun.bat run

Note: because manual extraction bypasses the updater's installed-version
tracker, the next UpdateAndRun invocation may reapply this same 0.0.60 package
before building. This is harmless. No claim is made about actual Windows or
QEMU execution here; testing requires the user's Windows installation.
