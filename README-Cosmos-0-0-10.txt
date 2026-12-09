Cosmos OS 0.0.10 - nullable writer and analyser correctness update
================================================================

Incremental update for the existing Cosmos 0.0.z line.

Changes
-------
* Corrected nullable Object.Equals overrides in the vendored .NET NativeFormat
  writer. Failed casts are now typed as nullable, matching the actual code.
* Corrected nullable representations of optional tuple members, dictionary
  lookups and sparse vertex-tree elements (including null/empty leaf nodes).
  Existing writer behavior and binary format are unchanged.
* Fixed three nullable argument warnings in the Roslyn code-fix provider by
  checking explicitly for null before project-path/name use.
* Audio playback now checks scheduler capability/state via the System-layer
  KernelFeatures and SchedulerDiagnostics facades rather than the Core-layer
  feature switch (addresses NAOT0007's flagged dependency).
* Added 0.0.10 source-contract regression checks.

Warning evaluation baseline (user's 0.0.9 logs)
------------------------------------------------
BuildOutput.txt: overall status / sequence and final ISO.
BuildMSBuildOutput.txt: C# compiler and analyser diagnostics.
BuildNativeOutput.txt: native compiler and linker output.
BuildDebugOutput.txt: patcher/IL traces; normal console debug filtering unchanged.
The four logs share output: the same warning is counted once per file/line/code.
0.0.9: 255 distinct warning locations, 0 reported errors, x64 ISO produced.

This update targets the NativeFormatWriter nullable diagnostics, the code-fix
provider's three CS8604 warnings, and the one audio NAOT0007 diagnostic.
Do not infer a measured post-update warning count until 0.0.10 is built on
Windows for both x64 and ARM64. No compiler warnings are suppressed.

Install
-------
1. Place Cosmos-0-0-10.zip in your normal Downloads directory.
2. From the Cosmos repository run UpdateAndRun.bat.
3. It updates files, builds and launches QEMU only after a successful build.
4. UpdateAndRun.bat run and UpdateAndRun.bat commit remain unchanged.

Verify offline source contracts from the repository root:
    python tools/test_release_0_0_10.py

The package contains changed source files only; it does not include a tested ISO.
