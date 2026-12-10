# Cosmos DevKernel self-test coverage (0.0.43)

## Architecture

`examples/DevKernel/Commands/TestCommands.cs` registers named tests through
`CommandRegistry` and `CommandShell`. The executor runs inside the guest kernel,
not Windows. All test result lines are written to the current console and to
`Cosmos.Kernel.System.Diagnostics.Log` on the serial port. `PASS`, `FAIL`, and
`SKIP` are different outcomes; the summary counts all three separately.

## Group inventory

| Group | Number | What it exercises |
|---|---:|---|
| core | 17 | arithmetic, exceptions from checked math, bit operations, arrays, spans, parsing, and strings |
| runtime | 8 | generic collections, delegates, exception flow, managed allocations and copying |
| kernel | 9 | shell, boot, console, physical-memory statistics, scheduler, SMP enumeration, thread dispatch, timer delivery |
| hardware | 5 | driver-kit states, published devices, audio presence/format, optional beep |
| network | 3 | NIC enumeration, link readiness and address configuration |
| storage | 8 | geometry, raw read, boot protection, mounts, Users directory, paths and optional file round-trip |
| **Total** | **50** | **48 safe + 2 opt-in extended** |

## Important limitations

- An in-kernel test can prove an assertion about the *current run*, not that an
  entire kernel subsystem is formally verified.
- The current suite contains no destructive disk formatting or partition tests,
  no DNS or TCP traffic generation, no real-time multicore concurrency stress,
  no reboot-persistence comparison, and no WAV/MP3 decoder verification.
- A skipped hardware test does not establish that the hardware works.
- `testall full` performs a small local file write and makes a short audible
  tone. Run it when those side effects are acceptable.
- The temporary filename is `cosmos-kernel-selftest.tmp` in `/Users`. If that
  name already exists, the write test skips rather than replacing it.
- The test writes and flushes 64 bytes, reopens the file, verifies the data,
  and attempts to remove the file even if read/write fails. Inspect the Users
  directory if the suite reports a cleanup failure.

## Extending coverage

Add a unique test to `s_cases` with a short description and a group. Tests
should be bounded, deterministic where possible, and report `SKIP` for missing
preconditions. Place tests with audible, destructive, persistent or externally
visible effects behind `extended: true`. Never turn a lack of actual testing
into a `PASS`; report what was exercised.

## Sample run

```text
help tests
testgroup core
test smp-topology
testall
testreport
testall full
```

Results are emitted as `[TEST] PASS|FAIL|SKIP group/name - explanation` to both
output channels, followed by a summary with total, passed, failed and skipped.
