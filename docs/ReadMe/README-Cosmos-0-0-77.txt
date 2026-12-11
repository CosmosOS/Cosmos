Cosmos OS 0.0.77 — Repair ApplyManagedSmpGc76.ps1 PowerShell 5.1 parameter initialisation

The previous script used $PSScriptRoot in the param() default expression. In Windows PowerShell 5.1 this failed before the script body ran, producing Join-Path: Cannot bind argument to parameter Path because it is an empty string.

This script defers repository-root discovery until after parameter binding. It resolves the path from $MyInvocation.MyCommand.Path and supports explicit -Root C:\OSDev\Cosmos-Git.

Apply Cosmos-0-0-77.zip with UpdateAndRun.bat. From C:\OSDev\Cosmos-Git run:

    powershell -NoProfile -ExecutionPolicy Bypass -File tools\ApplyManagedSmpGc77.ps1

Then run UpdateAndRun.bat again to rebuild and test the changed scheduler/GC sources.

The integration script checks source anchors before modifying files and writes .before-smp-gc-77.bak backups.
If it reports an unexpected source anchor, stop: do not bypass its checks.

This update DOES NOT enable managed AP scheduling. Windows compilation and QEMU tests remain unverified in this environment.
