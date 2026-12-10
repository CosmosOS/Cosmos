Cosmos Gen3 Multi-Kernel v6.6.0 - analyzer dependency repair

The Cosmos 6.5.0 updater successfully repaired missing x64 packages, built
both architectures, and verified five multi-architecture NuGet packages.
DevKernel restore then failed NU1603/NU1605 because the main analyzer package
requested 3.0.99, but its dependent CodeFixes package 3.0.99 was missing.
NuGet selected an older date-suffixed build (3.0.99.20261208) instead, and
that package required a different version of _Cosmos.Build.Analyzer.Patcher.

Fix: The build script now explicitly builds or repairs all three packages in
dependency order with the SAME version from global.json:
  _Cosmos.Build.Analyzer.Patcher.3.0.99.nupkg
  Cosmos.Build.Analyzer.Patcher.CodeFixes.3.0.99.nupkg
  Cosmos.Build.Analyzer.Patcher.3.0.99.nupkg
It also recomputes DevKernel's NuGet dependency graph.

HOW TO INSTALL (no manual extraction):
  1. Download Cosmos-6-6-0.zip into C:\Users\daves\Documents\Downloads.
  2. In Command Prompt, enter:
       cd /d C:\OSDev\Cosmos-Git
       "UpdateAndBuild (1).bat"
The updater will find the new ZIP, replace the build script, save a backup,
run automatic package repair, and continue the build. QEMU does NOT start.

This is an incremental updater ZIP, not the entire Cosmos source repository.
Cosmos-6-6-0 is the updater release; the internal NuGet SDK version remains
3.0.99 until global.json changes.

Testing: ZIP manifest, file integrity, relative paths and script modifications
have been checked. Actual compilation requires Windows/.NET toolchain and
has not been run in the packaging environment.
