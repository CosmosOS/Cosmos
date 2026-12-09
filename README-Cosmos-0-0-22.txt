Cosmos Gen3 DevKernel — release 0.0.22 (incremental over 0.0.21)
====================================================================

PURPOSE
Previously the boot history was loaded during kernel initialization, and
bootime.dat was overwritten on the first shell input. That design both did
unnecessary disk I/O at startup and destroyed the prior measurement before a
lazy bootime command could read it.

CHANGES
1. Remove BootTimeHistory.TryLoadPrevious() from the kernel's BeforeRun().
   No boot-history contents are read when the kernel starts.
2. After the primary shell's first command input, APPEND this boot's elapsed
   microseconds and a newline to Users:bootime.dat, preserving earlier boots.
   This is performed only once, outside the boot timing interval. If Users is
   not yet mounted, later shell input can try saving after Users is activated.
3. bootime and bootime details explicitly load the last two complete history
   records on every invocation. If this kernel appended its measurement,
   the record before it is the previous boot. If it could not append, the
   last existing record is treated as the previous boot. At most the final
   128 bytes are read; long logs do not slow the command materially.
4. Legacy one-line bootime.dat files from releases 0.0.19-0.0.21 are preserved
   as the first record; no disk migration or reformatting is required.
5. Fixed the missing space following 'Kernel to shell' and made the
   no-history message accurate for a new or unavailable Users volume.

SAMPLE OUTPUT (illustrative figures from the prior screenshot)
  Managed Kernel Boot Timing:
    Kernel to shell   1464.910 ms
    Previous boot     1541.938 ms
    Difference         -77.028 ms

IMPORTANT
The new format is an append-only sequence of newline-delimited unsigned
microsecond measurements. A boot is recorded after primary-shell input even
if bootime is never run. No history file is required to measure the current
boot; it remains optional. History is only READ when bootime is executed.

This is a developer-shell feature. The logical Users volume, QEMU 4-CPU
setting, protected A 1 boot partition, A 2 data partition, bootable ELF,
updater commands and separate debug logging remain unchanged.

INSTALL
Place Cosmos-0-0-22.zip in Downloads and run UpdateAndRun.bat. The existing
persistent disk image is not recreated or reformatted.

VERIFICATION
Source/model regression checks and ZIP SHA-256 checks are included. The
Windows .NET/NativeAOT build and QEMU boot have not been performed here.
