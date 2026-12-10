Cosmos Gen3 Multi-Kernel 0.0.55: AP-local software interrupt execution

Builds on 0.0.54. Adds an explicit smpsoftirq command and extended
test smp-softirq. Each secondary native CPU installs a private 256-entry
IDT with an INT 0xF2 handler, which increments a shared counter and IRETQs.
The BSP issues a targeted mailbox request and verifies the AP completed,
that the handler counter advanced exactly once and that the executing
CPU's observed APIC identifier matches the intended target.

This does NOT send an interprocessor interrupt. It never changes the
local APIC mode or enables external IRQs to perform the new test. The
existing smpipi command will still SKIP when x2APIC is not enabled.

Usage (QEMU only): smpinfo; smpirq; smpsoftirq; test smp-softirq.

The new AP-local test IDT uses a fatal stop for all unexpected vectors.
Do not run the experimental interrupt tests on physical hardware.
A future milestone must implement system-wide APIC mode coordination,
safe AP exception tables, IPI delivery and interrupt-driven idle.

Clang x86-64 freestanding -Wall -Wextra -Werror object compilation passed.
Windows/MSBuild/NativeAOT and QEMU execution are NOT verified here.
