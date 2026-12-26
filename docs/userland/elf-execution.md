# ELF userland execution foundation

**Status:** experimental x86-64 bring-up, verified in QEMU on 23 December 2026 (Gen3 development update 0.0.44). This is not a production process scheduler or a general-purpose ELF launcher.

**Contributor:** Dave Gordon (ProjectLithos). The initial ELF parser and load-plan work adapts concepts from the BSD-licensed Cosmospolitan CABI ELF loader. The Gen3 implementation uses its own managed layer boundaries, existing physical memory allocator and native x64 bridge. It does not require the private Cosmospolitan ABI note or runtime.

Tracking issue: [CosmosOS/Cosmos #3271 — Userland](https://github.com/CosmosOS/Cosmos/issues/3271).

## Objective and demonstrated milestone

An independently encoded static ELF64 program runs in an isolated lower-half virtual address range at CPU privilege level 3 (CPL3/Ring 3), accesses the kernel with x86-64 SYSCALL, writes a message, receives syscall results and exits. The current development probe constructs and validates a fixed image in memory; it does not yet run an arbitrary independently compiled file from the shell.

The 0.0.44 diagnostic captured the actual user bytes `Hello, Cosmos!\n`, returned 15 to write, returned -38 for an unsupported call, and accepted exit(0). The kernel restored its prior execution state and reclaimed private frames. The earlier 0.0.43 diagnostic verified a hardware privilege transition and returned a calculated value of 42.

## Architecture and ownership

```text
System: bounded ELF snapshot -> parser -> load plan -> image/stack loader
                                  |
                                  v
HAL: prepared-process facade, architecture provider and diagnostic adapter
                                  |
                                  v
Core: unpublished process -> virtual region map + resident page account
                                  |
                                  v
Core x64: inactive page tables + shared kernel root + lifetime coordination
                                  |
                                  v
Native x64: validated CR3 switch, GDT/TSS, IRETQ, interrupt/SYSCALL return
```

The System code works in terms of target virtual addresses rather than host pointers. HAL's `PreparedUserProcess` bridges the boundary; the ELF pipeline does not manipulate native page tables directly. Architecture-specific root and execution mechanics remain in Core.X64/Native.X64. The DevKernel commands are opt-in consumers, not boot-time userland services.

### ELF format and loading (System)

Sources: `src/Cosmos.Kernel.System/Processes/Elf/`.

- `Elf64Parser` validates ELF identification, version, machine, type, sizes, program-header bounds, file/memory ranges, alignment, non-overlapping page ranges and executable entry-point placement. Only little-endian 64-bit ET_EXEC images are supported. ELF machine policies include x86-64 and AArch64; actual hardware execution is x86-64 only.
- Program headers, rather than section headers, define the in-memory load. PT_LOAD ranges must fit the policy's user range and resource budget. File bytes are copied and the remainder (including BSS and page padding) is zeroed. Writable/executable segments and executable stacks are rejected; entry must point into executable file bytes.
- Unsupported dynamic loading, PT_INTERP, PT_DYNAMIC, PT_TLS, ET_DYN/PIE, nonempty GNU_RELRO and unknown segment semantics fail closed. PT_NOTE and GNU_EH_FRAME bounds are checked; PT_PHDR consistency is checked.
- Limits include 128 program headers, 32 loadable segments and a bounded mapped-byte budget. `ElfExecutableFile` provides a bounded file snapshot API (maximum 64 MiB) with explicit file failure statuses. Live filesystem-to-user execution is not yet wired up.
- `Elf64ImageLoader` and `Elf64ProcessLoader` use target transactions: begin, map, zero, write, protect, reserve guard and stage initial context, then commit/seal. Failure rolls back without publishing a runnable process. `CoreElfProcessTarget` owns the HAL preparation until transfer or disposal.
- `Elf64InitialStackBuilder` prepares a 16-byte-aligned System V stack containing argc, argv, envp, NUL-terminated UTF-8 strings and auxv (PHDR, PHENT, PHNUM, PAGESZ, BASE, FLAGS, ENTRY, RANDOM, NULL). If the program headers are not mapped, a readable copy is placed on the stack. The caller supplies 16 random bytes; production entropy policy is not established by the diagnostic. The initial stack is RW/NX and an adjacent guard page is left unmapped. The staging stack is bounded to 8 MiB and each argument/environment vector to 4096 entries.

### Virtual memory and frame allocation (Core)

Sources: `src/Cosmos.Kernel.Core/Memory/`, `src/Cosmos.Kernel.Core/Processes/`.

- `VirtualRegionMap` tracks aligned reservations, range containment/overlap, aligned free-range selection and release. The x64 implementation uses 4 KiB pages and a four-level lower-half user address limit.
- `ProcessFrames` adapts Gen3's existing `PageAllocator` (unmanaged, zeroed physical frames) rather than adding a competing physical allocator. The writable supervisor alias is used while the process root is inactive; frames are scrubbed before return.
- `ProcessPageAccount` tracks resident/peak pages and enforces quotas, with explicit ownership and leases. `VirtualMemorySpace` coordinates reserve, commit, map, zero, write, finalize permissions, query, decommit, seal and retirement. Table allocation has a separate bound. Guard reservations do not acquire resident pages.
- `UnpublishedUserProcess` holds owned memory and staged entry/stack context. Sealing freezes preparation; this is not a scheduled process, PID registry or general thread abstraction.
- `X64InactiveProcessPageTable` constructs private lower-half page-table branches, sharing validated kernel upper branches without owning them. User mappings are finalized as user-accessible and appropriately RW/RX/NX. Shared upper entries are supervisor-only. Private pages and tables are reclaimed separately from borrowed/shared kernel tables.

### Kernel mapping lifetime and invalidation

Sources: `AddressSpaceLifetime`, `X64KernelRootTemplate`, `X64SharedKernelMappings`, `DeviceMapper`, `X64ProcessRootProbe`.

The x64 HAL initializer records the original boot CR3 identity. On demand the mapper captures its kernel template under the existing IRQ-safe mapping lock, validates existing upper branches, and fills absent upper PML4 slots with permanent kernel-owned supervisor PDPTs. This costs roughly 1 MiB worst case in this diagnostic and prevents later top-level slot creation from silently diverging between roots. Partial allocation is append-only and can be retried. Shared topology is checked on subsequent use; changed root branches are refused. DeviceMapper refuses mapping changes from a different active root. Other page-table writers must adopt the same invariants before production activation.

The lifetime coordinator admits participating CPU tickets for a given address-space identity/generation. Retirement permanently closes admission; all recorded participants (including prior residents) must confirm safe exit and TLB invalidation before a single reclaimer destroys private translations and releases data frames. Completion can be posted through lock-free per-CPU mailboxes from interrupt context, then consumed in thread context. A failure retains ownership rather than freeing possibly reachable pages.

The live diagnostic uses one BSP participant and a real LAPIC self-IPI through the existing interrupt dispatcher (vector F1) to acknowledge a local non-global flush. No remote AP shootdown, production scheduler integration, CPU-hotplug policy or shared/global mapping coherence is demonstrated. The pinned scheduler's current CPU identification is not adequate for a general SMP implementation.

A failed 0.0.38 probe showed the boot root could contain lower-half mappings. The 0.0.39 correction selects an unused lower PML4 slot, temporarily borrows the remaining boot entries for transition continuity and detaches them only after restoring the boot root. Borrowed entries are supervisor-only for the CPL3 probe. They are not owned by the private process; unsafe aliases, conflicts, invalid topology and incompatible CPU modes cause refusal.

### Hardware transition and descriptor prerequisites (x64)

The native bridge is in `src/Cosmos.Kernel.Core.X64/Bridge/Import/X64CpuNative.cs`; the assembly is in `src/Cosmos.Kernel.Native.X64/CPU/CpuOps.s`. The following ladder is deliberately opt-in:

1. `vmroot`: switches to a real private physical CR3 and back, confirms exact restoration and retirement acknowledgement.
2. `vmelf`: loads a genuine diagnostic ELF through the same allocator/loader and checks its entry bytes and initial argc=2 through the private CR3, without executing a user instruction.
3. `vmring3check`: reads descriptor registers and validates candidate user CS/SS, TSS and five-word IRETQ frame. A successful snapshot alone is not proof of readiness.
4. `vmring3setup`: copies the existing BSP GDT, preserves its descriptors/selectors and appends user data/code and a 64-bit TSS descriptor. The permanent 104-byte TSS provides a dedicated aligned 16 KiB RSP0 stack (not guard-protected yet); its I/O bitmap offset lies beyond the segment limit, denying user I/O at IOPL=0. It refuses incompatible existing descriptor/IST state, verifies readback, and verifies rather than reinstalls an already busy TSS.
5. `vmring3`: validates fixed ELF entry bytes and argc, enters CPL3 with IRETQ, then uses the DPL3 INT F2 gate to return through TSS.RSP0. It verifies the hardware privilege frame, user CS/SS, IP/SP, flags and computed result 42. A temporary IDT handles the controlled transition. Borrowed boot mappings are supervisor-only and global translations are flushed by temporarily disabling PGE. The native path restores original root, IDTR, CR4, stack, saved registers and segment state, then retires the private root.
6. `vmsyscall`: adds the real x86-64 SYSCALL instruction and bounded services described below.

Probes require the verified BSP, stable four-level paging, compatible selectors, NXE, non-PCID operation and an appropriate interrupt/CPU state. Unsupported configurations are refused. The translation probe also refuses SMAP. Maskable interrupts are disabled during the controlled user transition. Synchronous user exceptions can report controlled failure; unexpected fatal exceptions, NMI or Ring-0 transition failures may fail-stop the VM. This is not a general fault containment guarantee. No AP user entry, preemption, general SIMD/TLS saving or complete scheduling context exists yet.

## First system-call ABI subset

The diagnostic follows the Linux x86-64 number/register convention, not a claim of Linux ABI compatibility:

| Register | Meaning |
|---|---|
| RAX | Syscall number; result on return |
| RDI, RSI, RDX, R10, R8, R9 | Argument registers |
| RCX, R11 | Hardware-saved user RIP and flags (clobbered) |

| Call | Demonstrated behavior |
|---|---|
| 1: write | fd=1, approved fixed user RX-page buffer, count=15; bounded copy of actual user bytes; return 15 |
| Unsupported number | Return -38 (ENOSYS) for the fixed test sequence |
| 60: exit | Status 0; return control to kernel |

`vmsyscall` validates a fixed 83-byte fixture, temporarily enables EFER.SCE and programs STAR/LSTAR/FMASK on the BSP, verifies these MSRs and enters the user program. Hardware entry switches to the dedicated known kernel stack before using any stack memory, and IRETQ returns to the validated user context derived from RCX/R11. The user program checks both return values before exiting. Original MSRs are restored and read back. Captured bytes are staged under the mapper lock and printed by the managed caller after retirement. This is neither a general console/file descriptor subsystem nor a general syscall dispatcher; arbitrary calls, pointers and executable images are not admitted.

## Remaining work before general userland

- Complete a reviewed architecture-neutral runnable process/native thread API, scheduler publication, preemption, wait/exit, PID ownership and per-CPU kernel stacks/TSS, exception handling and SIMD/TLS context management.
- Complete remote SMP invalidation and stable shared kernel mapping ownership under all writers; validate with multiple actual CPUs and stress/fault injection.
- Generalize validated copy-from/to-user, syscall dispatch and process fault containment. Preserve safe return, guard kernel stacks, define resource limits and remove dependency on diagnostic allowlists.
- Connect filesystem executable snapshots to a real launcher and independently compiled static programs; introduce descriptors, console input/output, process lifecycle and shell execution.
- Extend architecture support to AArch64 translation/entry/exception/syscall handling and hardware validation. Dynamic linking, TLS, PIE/relocation and managed application support are later work.

See [verification and development history](elf-verification.md) for exact test evidence, reproduction instructions and milestone boundaries.
