VERSION 6.4.0

Cosmos Gen3 Multi-Kernel — Automatic update archive

DO NOT EXTRACT THIS ZIP MANUALLY.

FIRST-TIME SETUP (only once):
  1. Save UpdateAndBuild.bat in C:\OSDev\Cosmos-Git\UpdateAndBuild.bat
  2. Download the desired Cosmos-x-y-z.zip to either:
     C:\Users\daves\Documents\Downloads
     or C:\Users\daves\Downloads
  3. In CMD run:
       cd /d C:\OSDev\Cosmos-Git
       UpdateAndBuild.bat

EVERY LATER UPDATE:
  Download the new Cosmos-x-y-z.zip to Downloads and run UpdateAndBuild.bat.

The BAT searches both Downloads directories, chooses the numerically highest
Cosmos-x-y-z.zip, validates its layout, copies updated files into the
repository root, preserves backups of overwritten files, then executes
BuildCosmos-Windows.ps1. The download archive itself remains in Downloads.
Previously applied versions are not reapplied. QEMU is NEVER launched.

NOTE: This update assumes the existing Cosmos Gen3 Git checkout and previous
multi-kernel changes through v6.2. It does not overwrite your Git history.

The Windows build has not been run in this packaging environment.
