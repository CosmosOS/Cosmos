Cosmos 0.0.42 - Kernel-resident diagnostic test framework
==========================================================

What's new
- Runs real checks inside the running DevKernel shell rather than on the Windows host.
- 'help' displays only a single Tests entry: 'help tests'.
- 'help tests' and 'tests' show the full catalogue with explanations.
- 'test <name>', 'test all' and 'testall' execute actual kernel checks.
- Every result and summary is emitted to the active console and serial debug port.
- All initial checks are non-destructive.

Initial tests
  arithmetic   Integer arithmetic
  strings      String handling
  boot         Boot timing ready
  console      Console dimensions
  memory       Page allocator invariants
  scheduler    Scheduler active and CPU count nonzero
  drivers      Driver engine and registered drivers
  audio        Audio device published (no sound played)

Test semantics
A successful test means the specified assertion passed, not that the entire
subsystem was exhaustively verified. More tests, including storage persistence,
TCP, SMP work on every CPU, interrupts, and audio formats, should be added
incrementally with explicit PASS/FAIL/SKIP semantics.

Known limitation
The test command design and package structure were inspected; there has been
no Windows build or QEMU execution of this update in this environment.
The source is based on the accessible Multi-Kernel-Development GitHub branch;
locally edited versions of these same files should be reviewed before applying.

Audio: User confirmed hardware/audio beep working. WAV/MP3 playback is a
separate planned task, not part of this release.
