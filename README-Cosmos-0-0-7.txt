Cosmos 0.0.7 — quiet DEBUG console and comprehensive debug logging

New behaviour
-------------
- The Patcher's [DEBUG] messages (including long IL instruction dumps) no longer
  print on the build console, even when the Patcher is run independently.
- Each Patcher process writes its detailed trace to a private log file in
  Logs\PatcherDebug; when UpdateAndRun.bat builds Cosmos, the fragments are
  consolidated into Logs\BuildDebugOutput.txt and then removed.
- The Windows build wrapper also redirects unexpected [DEBUG] lines from native
  tools into Logs\BuildDebugOutput.txt, without displaying them.
- Normal build progress and all warnings/errors are still displayed.
- Logs\BuildOutput.txt, Logs\BuildNativeOutput.txt, and
  Logs\BuildMSBuildOutput.txt retain their existing diagnostic roles.
- All three UpdateAndRun.bat behaviours (default update/build/run, run, commit)
  remain unchanged; only the zip patcher and build log plumbing change.

Previous build
--------------
The uploaded 0.0.6 build completed both architectures and produced the x64 ISO,
but it still contained 297 distinct warning diagnostic lines (not 0).
Those warning findings remain open in this update. This version does not
suppress warnings or modify runtime behaviour in the guest OS.

Install
-------
Place Cosmos-0-0-7.zip in your Downloads folder and use UpdateAndRun.bat.
RebuildBasePackages=true ensures the Patcher package is rebuilt with the new
logger rather than reusing the already-built 0.0.6 binary.

Validation
----------
The update archive and static build/script contracts can be tested offline.
Actual Windows/.NET 10 and QEMU results must be verified on your machine.
