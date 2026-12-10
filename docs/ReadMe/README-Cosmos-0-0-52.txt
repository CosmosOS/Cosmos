Cosmos OS 0.0.52 — Native AP interrupt prerequisites

Incremental update: install after 0.0.51 via UpdateAndRun.bat.
Rebuild all Cosmos kernel packages.

Native APs and the BSP now independently capture their local APIC and x2APIC
CPU capabilities (CPUID leaf 1), the current IDTR base/limit (SIDT), and
the RFLAGS interrupt-enable flag. The BSP can query snapshots without
executing managed code on an AP. This data helps guide AP-local IDT and IPI
implementation. It does NOT install an interrupt handler, enable interrupts,
send an IPI, prove interrupt delivery, or implement managed SMP scheduling.

In the running kernel:
  smpinfo
  smpirq
  test smp-irq-discovery
  testall

Results are reported through the existing console/serial output paths.
A passing test verifies only that AP-local capability snapshots were taken,
that the CPU reports local APIC support, and that the hardware APIC identity
matches the Limine processor record.

Native C: gcc -std=c11 -ffreestanding -Wall -Wextra -Werror -fsyntax-only PASSED.
Windows/.NET build and QEMU boot have NOT been tested in this environment.
