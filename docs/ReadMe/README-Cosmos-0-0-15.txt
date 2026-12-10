Cosmos OS 0.0.15 — 4-vCPU QEMU and expanded correctness/warning cleanup
======================================================================
Base: Cosmos 0.0.14  |  Type: incremental package  |  NuGet version remains 3.0.99

INSTALL
-------
Place Cosmos-0-0-15.zip into Downloads and launch UpdateAndRun.bat from the
existing C:\OSDev\Cosmos-Git checkout. UpdateAndRun.bat still supports
its previous run and commit options. The updater checks SHA-256 hashes and
rebuilds base packages before launching QEMU on a successful build.

QEMU / CPU
----------
- tools/RunCosmos-Qemu.ps1 explicitly launches x64 q35 or ARM64 virt with
  `-smp 4` (four virtual processors). Both retain the existing 512 MiB RAM.
- Cosmos.Tools.Launcher.QemuLauncher defaults to 4 vCPUs for both architectures.
- `cosmos run --cpus <COUNT>` can select 1 through 256 vCPUs, default 4.
- RhGetProcessCpuCount now reads SchedulerManager.CpuCount, with a safe
  bootstrap fallback of one CPU. This reports how many CPUs the GUEST has
  actually brought online. Exposing four QEMU vCPUs is not proof that guest
  AP startup/SMP scheduling is operational; inspect boot logs to verify it.

CORRECTNESS AND WARNING-CLEANUP WORK
------------------------------------
- Core's six previously no-op NativeRuntimeEventSource exports now capture
  lock contention, wait handles, and thread pool settings into a bounded,
  allocation-free-per-event 256-entry in-memory diagnostic buffer. Exact ABI
  signatures stay intact. Runtime traces are not printed on the console.
- System audio logging no longer references Core's Serial directly;
  AudioManager queries the audio feature through the HAL bridge.
- NativeMemory.AlignedAlloc / AlignedRealloc / AlignedFree now honour requested
  alignments and remember the original heap pointer and allocation length;
  bounds and overflow are checked before narrow uint allocations.
- File-copy operations now respect sourceLength and do not read beyond it.
- File descriptor locking gains bounded in-memory advisory lock conflict
  tracking (per descriptor/path, released on close); conflicting attempts
  report EAGAIN rather than pretending a lock was obtained. No waiting loop.
- File region locks are tracked independently of whole-file locks.
- File allocation extends the VFS file when required, with argument checks;
  POSIX advisory file hints are validated before being ignored, as permitted.
- Timestamp setters now fail with ENOTSUP instead of returning false success;
  valid UTIME_NOW/UTIME_OMIT special nanosecond values are recognised. Full
  timestamp writes require subsequent VFS support.
- Link/symlink probes distinguish bad paths and existing destinations from
  the VFS's lack of link support. GetFileSystemType checks file descriptors.
- Socket constructors reject unsupported non-IPv4 address families rather
  than silently accepting them. IPv6 address creation likewise fails
  explicitly instead of corrupting it into 0.0.0.0.
- TcpClient buffer settings validate values, retain requested settings per
  client and clear them on dispose; the actual kernel TCP window remains
  fixed and dynamic sizing is not claimed. TCP and UDP Dispose(false) now
  avoid managed disposal.

REMAINING WORK / LIMITATIONS
----------------------------
- Baseline (Cosmos 0.0.14, last fully logged build): 187 DISTINCT warning
  locations; 179 IDE0060, 7 CA2201, 1 NAOT0007. Some warnings are from
  required NativeAOT ABI entry points or deliberate runtime exception types.
- This release addresses dozens of warning-producing code sites through
  functional improvements, not NoWarn / pragma suppression. The precise
  number actually eliminated is UNKNOWN until a Windows .NET 10 build.
- The layered architecture analyser may uncover another prohibited Core
  reference after the audio ones are removed; it reports one at a time.
- NativeRuntimeEventTelemetry is an internal diagnostic ring, not yet a user
  command or serial dump. Contended writers may overwrite old records.
- Advisory file locks are cooperative and per-descriptor; they are not an
  inter-process POSIX lock implementation. Non-blocking conflicting requests
  return EAGAIN; no kernel task is blocked waiting for a file lock.
- 0.0.15 is NOT certified as warning-free, nor has Windows QEMU boot testing
  been performed in this environment (dotnet/pwsh/QEMU unavailable).

TESTS
-----
`python tools/verify_foundations.py`
`python tools/test_audit_cosmos_runtime.py`
`python tools/test_release_0_0_15.py`
Prior release regression tests are retained in tools/ and should be rerun.

DIAGNOSTICS
-----------
Logs/BuildOutput.txt          overall build and result
Logs/BuildMSBuildOutput.txt   compiler/analyser details
Logs/BuildNativeOutput.txt    native tool details
Logs/BuildDebugOutput.txt     DEBUG/IL traces, not console output

0.0.14 warning inventory included at reports/Cosmos_0_0_14_Warning_Inventory.csv.
