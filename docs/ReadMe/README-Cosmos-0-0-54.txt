Cosmos OS 0.0.54 — native SMP IPI linker repair

Base version: 0.0.53 (delta).

The 0.0.53 Windows build compiled C# and native C but failed at ld.lld with
undefined symbols s_ipi_last_apic_id and s_ipi_received from smp.c.
The file-scope assembly handler references those exact ELF names; the two C
variables previously had internal (static) linkage. They now have external
linkage so Clang emits the exact symbol names required by the handler.
No IPI behavior, interrupt policy, or managed-SMP state is changed.

Validation: Clang C compilation and nm symbol/linkage inspection on host.
The full Cosmos Windows build and QEMU IPI delivery are unverified.

Install Cosmos-0-0-54.zip with UpdateAndRun.bat. Once booted, run
  smpirq
  smpipi
  test smp-ipi

Known issue: BuildDiagnosticsAudit(4).txt is stale (17:23) and is not
proof of success for the 20:46-21:00 build.
