Cosmos Gen3 6.7.2 -- Shell page scrolling + persistent build log
==================================================================

Version: 6.7.2. Future packages increase the third component only.

What changed
------------
1. PgUp and PgDn in the DevKernel shell now page through actual scrollback.
   - Up to 512 off-screen rows remembered per console session.
   - Scrollback retains characters AND foreground/background colours.
   - Each key moves one page (screen height minus one row).
   - Paging does not edit the partially typed command.
   - Typing/editing or pressing Enter returns to the latest prompt.
   - Ctrl+? is not required: use PgUp and PgDn on the keyboard.
   - 'clear' (Console.Clear) clears the screen AND its scrollback.
   - Resizing or changing console font clears old scrollback, preventing
     mismatched row widths. Other console sessions have separate buffers.
   - Scrollback memory is bounded and preallocated; no allocation in the
     per-line scroll operation while the console spinlock is held.

2. Every Cosmos build using tools/BuildCosmos-Windows.ps1 records its output
   to <repo>\Logs\BuildOutput.txt while still displaying it on screen.
   This applies to BOTH UpdateAndBuild.bat and UpdateAndRun.bat (no argument).
   Each new build overwrites the previous log; failures are logged as well.
   UpdateAndRun.bat run skips compilation and leaves the build log intact.

Installation -- no manual extraction
-----------------------------------
1. Download Cosmos-6-7-2.zip to your usual Downloads folder.
2. From C:\OSDev\Cosmos-Git run UpdateAndBuild.bat.
   The existing updater installs this ZIP automatically, backs up replaced
   files, then builds. This release changes kernel sources, so it requires
   a FULL rebuild of base packages + the DevKernel ISO.
3. Launch QEMU using UpdateAndRun.bat run.
   Alternatively use UpdateAndRun.bat with no arguments for update/build/run.

QEMU smoke test
---------------
1. At the prompt, type help or run several commands until output goes beyond
   one screen. Press PgUp several times. Earlier lines should appear.
2. Press PgDn and verify the display moves toward the live prompt.
3. Type part of a command, press PgUp, then type another character. The
   full edited line should reappear at the live prompt, unchanged otherwise.
4. Check C:\OSDev\Cosmos-Git\Logs\BuildOutput.txt for build output.

Build / boot verification
-------------------------
The patch was statically checked and its ring-buffer paging algorithm was
exercised in offline model tests. This environment has no Windows dotnet SDK
or QEMU instance. The C# sources were NOT compiled here, and boot success
must be verified on the host PC. The pre-existing NativeAOT architecture
remains unchanged by this release.

Compatibility
-------------
- Keeps the Cosmos 6.7.z version convention.
- Leaves UpdateAndBuild.bat unchanged (the embedded updater will use the
  updated tools/BuildCosmos-Windows.ps1 after extracting this release).
- Includes unchanged 6.7.1 UpdateAndRun and QEMU runner for systems that
  skipped downloading 6.7.1.
