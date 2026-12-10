Cosmos OS 0.0.49 — DevKernel SMP compile repair

Fixes 14 IDE0011 build errors introduced in 0.0.48 by adding required braces to the
SmpCommands and TestCommands control-flow statements. No tests, hardware startup,
SMP work dispatcher, or existing commands are disabled.

The host logs also contain warnings from separate modules: NU5100 from the
Cosmos.Build.Ilc MSBuild task package, CA1819 in Cosmos.Tools, and NAOT0007
from DevKernel directly accessing Core. These are not claimed fixed in this patch.

Build and run the updated kernel, then execute smpinfo, smpprobe, smpstress,
test smp-native, and test smp-affinity. Native SMP is not managed SMP.
