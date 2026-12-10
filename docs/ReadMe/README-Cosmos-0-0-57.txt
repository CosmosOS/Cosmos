Cosmos Gen3 Multi-Kernel v0.0.57 — updater/diagnostics launcher repair

Root cause: v0.0.56's UpdateAndRun.bat was overwritten while its own CMD
interpreter was still executing it. CMD subsequently interpreted a fragment
of the updated batch and reported an unrecognized 'y' and missing label.

Fix:
- UpdateAndRun.bat is a one-line trampoline into a separate PowerShell file.
- The PowerShell controller invokes UpdateAndBuild.bat as a child, then ALWAYS
  invokes CheckCosmosDiagnostics.ps1 -RequireBothArchitectures.
- Child exit codes are captured and assessed without fragile cmd labels.
- QEMU starts only after both the build and audit finish successfully.
- `run` and `commit` bypass building and continue to work.

Your submitted 0.0.56 build created output-x64/DevKernel.iso. It also reported
NAOT0007 at examples/DevKernel/Commands/SmpCommands.cs:72. That is a real
Core-to-User layer dependency warning, NOT caused by the launcher. This
repair does NOT suppress that warning: the strict audit can still block QEMU
until the source-layer issue is corrected in a following version.

Installation: place Cosmos-0-0-57.zip in Downloads and launch the existing
UpdateAndRun.bat. On its FIRST invocation, the old self-overwriting launcher
may still fail after installing 0.0.57. Run UpdateAndRun.bat again to use
the new trampoline. Backups are retained by the existing updater.
