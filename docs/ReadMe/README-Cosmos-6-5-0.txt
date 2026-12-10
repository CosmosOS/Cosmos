Cosmos Gen3 Multi-Kernel v6.5.0 — recover missing NuGet packages

1. Download Cosmos-6-5-0.zip to either:
   C:\Users\daves\Documents\Downloads
   C:\Users\daves\Downloads
2. Do NOT extract the ZIP.
3. In CMD:
     cd /d C:\OSDev\Cosmos-Git
     "UpdateAndBuild (1).bat"
   Or run UpdateAndBuild.bat if that is the file you named previously.

The existing updater automatically selects v6.5.0, installs the corrected
PowerShell build script in tools/, and runs the build. No Git patch, manual
extraction or updater replacement is needed.

Fixes:
* In resume mode, checks all required 3.0.99 NuGet base packages and
  creates missing ones automatically in dependency order.
* In full mode, verifies that each dotnet pack actually produced its expected
  .nupkg, failing immediately with a useful error if it did not.
* Keeps the package version aligned to global.json.
* Confirms each multi-arch NuGet file contains x64 and ARM64 DLLs.
* Retains v6.3 ARM64 PlatformTarget fix, v6.2 staging fix, v6.1 pack fix.
* Does not launch QEMU.

Package version Cosmos-6-5-0 (updater revision) is separate from NuGet version
Cosmos.Sdk 3.0.99 from global.json. This is intentional.

Caution: Current host uses the old embedded updater; this ZIP updates the
build script rather than replacing a running batch file.
