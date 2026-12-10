Cosmos OS 0.0.45 - SMP execution verification and worker stress
==============================================================

The diagnostic difference between QEMU -smp 4 and real online kernel CPUs
is now explicit. Merely reporting CPU-count >= 4 is not evidence of SMP.

New extended test: test smp-execute
- Creates four real managed kernel threads and runs bounded arithmetic work.
- Reports observed worker progress to the screen and serial port.
- Inspects newly created scheduler thread records and their charged CPU time.
- Requires CPU0, CPU1, CPU2 and CPU3 each to have nonzero managed-worker
  runtime, and verifies the scheduler has four online CPUs.
- Reports FAIL when only the boot processor is online, not a false PASS.
- Caps worker duration and signals workers to finish when testing ends.

Command: test smp-execute
Also included in: testgroup kernel full; testall full

IMPORTANT: This is an execution verification test, NOT application processor
bring-up. Current Core SchedulerManager.GetCurrentCpuId() returns constant 0
and is documented TODO(SMP). The actual x64 AP boot procedure, CPU-local
state, APIC timer/interrupt setup and SMP-safe scheduling are still required
before this test can pass. Enabling -smp 4 alone does not do that.

File changed: examples/DevKernel/Commands/TestCommands.cs
No changes to audio, storage, networking or protected boot partitions.
The current package is not compiled / booted by this release builder.
