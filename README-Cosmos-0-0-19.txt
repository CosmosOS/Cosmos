Cosmos OS 0.0.19 — managed kernel-to-shell boot timing
======================================================

This is a changed-files-only incremental update for UpdateAndRun.bat.
It follows 0.0.18; package version remains 3.0.99.

FEATURES
--------
- Records a high-resolution timestamp at the FIRST statement of the generated
  managed CosmosEntryPoint.Main, before driver manifest registration and
  construction of the user kernel. C# and Visual Basic entry generators and
  their expected-output tests are both updated.
- Records named milestones for driver registration, kernel registration,
  interrupts/finalizer setup, driver startup, OnBoot, filesystem mount attempt,
  virtual console startup, and completion of BeforeRun.
- Ends the measurement once, after drawing the primary shell prompt and
  immediately before the first primary-console Console.ReadLine(). Virtual
  consoles cannot end this measurement prematurely.
- Adds shell command: "bootime" (kernel-to-shell time in milliseconds), and
  "bootime details" (stage delta and cumulative milliseconds).
- Best-effort previous-boot comparison: if a writable FAT filesystem is
  auto-mounted at /mnt, /mnt/bootime.dat stores the last full measurement.
  The file is read at startup but written only AFTER primary-shell input has
  been accepted, so persistence does not artificially shorten the measurement.
  If no such volume is available, the timer works and comparison is unavailable.
- Uses the Stopwatch monotonic counter (x64 TSC / ARM64 generic timer through
  existing Cosmos plugs); stores only 24 named milestones, no continuous log.

MEASUREMENT SCOPE
-----------------
The START is managed Main — after firmware, bootloader and NativeAOT runtime
initialization. Those pre-managed phases are NOT included in the result.
The END is at primary shell readiness, before waiting for user input.
Stages named "filesystem mount attempted" and "interrupt setup complete" do
not assert a filesystem actually mounted or that extra CPUs came online.

UNMODIFIED
----------
- Existing 4-vCPU QEMU configuration (x64/ARM64).
- UpdateAndRun.bat, run/commit options and Git ignore handling.
- Separate DEBUG logging.
- Compiler/analyzer warning rules (no new suppression).

VALIDATION
----------
- Python source/generator regression tests + carried-forward release suites.
- Foundation and runtime audit checks.
- Package SHA-256 manifest and ZIP integrity checks.

IMPORTANT
---------
This environment cannot execute the Windows .NET/NativeAOT build or QEMU.
Please compile with UpdateAndRun.bat and verify the shell commands on the
running guest. Boot-time values cannot be asserted from source tests.
