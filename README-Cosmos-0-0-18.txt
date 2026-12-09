Cosmos Gen3 Multi-Kernel 0.0.18 - Git commit staging fix
==========================================================

Fixes UpdateAndRun.bat commit failing with:
  The following paths are ignored by one of your .gitignore files:
  Logs
  artifacts

Root cause: `git add --all -- .` combined with explicit Git exclusion
pathspecs. Git rejects the ignored directories instead of silently skipping.

Changes:
  tools/CommitCosmos-GitHub.ps1
    - Uses `git add --all -- .`, respecting .gitignore automatically.
    - Preserves checks against staging Logs, artifacts, output* directories,
      .env*, credentials, disk images, NuGet packages and build logs.
    - Preserves origin/branch checks, non-force push and diff --check.
  tools/test_release_0_0_18.py
    - Reproduces the original error in an isolated temporary Git repository.
    - Confirms the corrected command safely stages new/deleted source files.

No kernel code changed. QEMU 4-vCPU configuration, separate debug logging,
compilation/error handling and other code from 0.0.17 remain unchanged.

Installation: put Cosmos-0-0-18.zip in Downloads; run UpdateAndRun.bat.
Then use UpdateAndRun.bat commit to commit/push normally.

Local Git regression and ZIP checksum checks passed. Windows PowerShell,
.NET compilation, QEMU and an actual GitHub push were NOT performed here.
