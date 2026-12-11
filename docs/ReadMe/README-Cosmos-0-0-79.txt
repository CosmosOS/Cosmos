Cosmos OS 0.0.79 — repair whitespace before commit/push

Problem: UpdateAndRun.bat commit failed because git diff --cached --check
found trailing whitespace in tools/ApplyManagedSmpGc76.ps1 and
 tools/ApplyManagedSmpGc77.ps1.

Change: The UpdateAndRun controller now removes only trailing spaces and tabs
from those two files immediately before invoking the existing commit script.
It preserves their other contents, existing line endings, and UTF-8 BOM state.
Missing files are skipped. Non-UTF-8 input fails without rewriting the file.

The commit helper retains git diff --cached --check and all original repository,
branch, and no-force-push guards. Normal build and run modes are unchanged.

Installation: place Cosmos-0-0-79.zip in Downloads and run UpdateAndRun.bat.
After the update installs (and its normal build), use UpdateAndRun.bat commit.

Validation: package structure and Python-based source checks performed;
Windows PowerShell 5.1, build, QEMU, and remote commit NOT tested here.
