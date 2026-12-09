COSMOS GEN3 MULTI-KERNEL — UPDATE 0.0.12
=========================================

Install: Place Cosmos-0-0-12.zip in your Downloads folder, then run the
existing UpdateAndRun.bat from the Cosmos repository root. The launcher
updates the source, builds the required packages, and only starts QEMU after
a successful build. No new activation script is needed.

WHAT CHANGED
------------
* Fixed two CS1503 compiler errors in src/Cosmos.Kernel.System/Network/DnsClient.cs
  at previous lines 182 and 186. Cosmos 0.0.11 changed DnsAnswer.Address from
  byte[]? to ReadOnlyMemory<byte>? but missed the DNS resolver's IPv4 and IPv6
  conversion code. The resolver now pattern-matches the expected 4 or 16
  payload bytes, captures the unwrapped ReadOnlyMemory<byte>, and passes its
  Span to the address constructor. It does not allocate or copy an array.
* Added tools/test_release_0_0_12.py regression checks for the new nullable
  memory contract and both call sites, including the public API manifest.
* No warning diagnostics were suppressed; 0.0.11 API changes remain intact.

KNOWN ISSUES
------------
0.0.11 failed while compiling Cosmos.Kernel.System, so its 141 distinct
warning locations are only an INCOMPLETE build diagnostic snapshot. The
previous fully successful build, 0.0.10, reported 205 distinct locations.
Most remaining warnings concern fixed NativeAOT runtime entry signatures
(IDE0060), with runtime exception construction (CA2201) and a system/core
layer violation (NAOT0007). These must be resolved without breaking the
runtime ABI or weakening architecture rules. This patch fixes the two build
errors; it does not claim to make the build warning-free.

All included source tests and package SHA256 checks are run on the release
worktree. A real .NET build and QEMU boot require your Windows machine.

UpdateAndRun.bat commands 'run' and 'commit' are unchanged. Debug traces
remain in Logs\BuildDebugOutput.txt; build, native and MSBuild diagnostic
logs remain available.
