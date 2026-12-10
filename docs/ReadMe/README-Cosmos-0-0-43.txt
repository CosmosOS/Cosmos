Cosmos OS version 0.0.43 - In-kernel regression testing expansion
=================================================================

This incremental update replaces the version 0.0.42 TestCommands.cs with a
larger in-guest test framework. No host-side test script is the test executor.
Tests execute in the running DevKernel and report to both the active terminal
and the serial debug port using Cosmos.Kernel.System.Diagnostics.Log.

WHAT CHANGED
------------
- Expanded from 8 to 50 named, actual kernel-executed checks in six groups.
- Added PASS, FAIL and SKIP outcomes with diagnostic text and run summaries.
- Added grouped execution, a last-run summary, and opt-in extended tests.
- Added a guard to reject concurrent test suite runs from multiple consoles.
- Never overwrite an existing test file on Users. The file round-trip check
  creates a reserved filename only if absent and attempts cleanup afterwards.
- No formatting, repartitioning, raw-sector writing, or network transmission
  occurs in this test suite.
- Ordinary 'help' continues to expose only the Tests category and directs
  the user to 'help tests' for the full searchable test catalogue.

COMMANDS
--------
  help               Shows a single Tests heading with 'help tests'.
  help tests         Lists all tests, descriptions, groups and usage.
  tests              Alias for listing the test catalogue.
  test arithmetic    Run one named test.
  testgroup core     Run non-destructive tests in group core.
  testgroup storage  Run non-destructive storage tests.
  testall            Run all non-destructive tests (48 checks).
  testall full       Also perform audio beep and temporary Users file I/O.
  testgroup storage full  Include storage file round-trip test.
  testreport         Show summary of most recent suite run.

OUTCOME SEMANTICS
-----------------
PASS means this code performed the specifically documented check and the
assertions succeeded, NOT that the complete subsystem is proven correct.
FAIL means an assertion failed or an exception escaped a check.
SKIP means a prerequisite was unavailable. SKIP is not counted as a pass.

The SMP topology test checks that four CPUs are reported, not that all cores
are executing simultaneously. The audio-format test inspects the exposed
output, while audio-beep verifies only that the API accepts a brief tone.
Only a listening human can validate audible sound. The filesystem read test
never writes raw sectors. The opt-in file-roundtrip uses /Users and refuses
to overwrite a pre-existing same-named file.

EXISTING STATUS
---------------
The latest supplied build logs show zero warnings/errors for the staged x64
and ARM64 kernels; the DevKernel ISO was generated. This update itself has
NOT been compiled or booted here. The 50 new checks are proposed code and
must be compiled and run in the user's Windows/QEMU environment.

Audio output and beep were confirmed working by the user. The remote AudioCommands.cs contains a WAV playback code path, but working
WAV playback has not been confirmed by the user. MP3 support was not found. No audio driver changes are part of this release.
