Cosmos OS 0.0.26 — Native socket-address contract and CPU sampling corrections
===============================================================================

Incremental source patch, applied after Cosmos 0.0.25 by UpdateAndRun.bat.
No updater, QEMU, disk image, boot or user-volume changes.

Changes:
- NativeAOT GetDomainSocketSizes now checks all output pointers before writing.
- GetAddressFamily, GetPort, GetIPv4Address and GetIPv6Address initialise
  scalar outputs before an unsuccessful return, where their output slot exists.
- Address readers/setters distinguish inadequate buffer lengths (EINVAL)
  from missing pointers (EFAULT), avoiding unguarded native reads/writes.
- CPU-utilisation sampling uses a floating-point elapsed-capacity calculation,
  avoiding unsigned 64-bit overflow in elapsed_time * cpu_count.
- Native entrypoint names, calling conventions and parameter lists preserved.
- No warnings suppressed or fake backend functionality added.

NuGet pack warnings NU5100/NU5128 remain: Cosmos.Build.Ilc is shipped as
an MSBuild task. Moving that executable task assembly into a compile-time
library reference just to make the warnings disappear could regress builds.
CA1819 remains on the Spectre.Console.Cli repeatable-option array binding;
its underlying CLI binder contract needs testing before changing its type.

Verification: 158 source release tests (18 suites), 10 runtime audit tests,
foundation static checks, ZIP checksum verification pass. These checks do
not prove Windows compilation or boot. No dotnet/Windows/QEMU toolchain in
this environment. Please provide the new build logs if compilation fails.

Install: place Cosmos-0-0-26.zip in Downloads, run UpdateAndRun.bat.
