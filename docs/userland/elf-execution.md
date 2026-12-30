# ELF userland execution foundation

**Status:** experimental x86-64 bring-up, verified in QEMU on 23 December 2026 (Gen3 development update 0.0.44). This is not a production process scheduler or a general-purpose ELF launcher.

**Contributor:** Dave Gordon (ProjectLithos). The initial ELF parser and load-plan work adapts concepts from the BSD-licensed Cosmospolitan CABI ELF loader. The Gen3 implementation uses its own managed layer boundaries, existing physical memory allocator and native x64 bridge. It does not require the private Cosmospolitan ABI note or runtime.

Tracking issue: [CosmosOS/Cosmos #3271 — Userland](https://github.com/CosmosOS/Cosmos/issues/3271).

## Objective and demonstrated milestone

An independently encoded static ELF64 program runs in an isolated lower-half virtual address range at CPU privilege level 3 (CPL3/Ring 3), accesses the kernel with x86-64 SYSCALL, writes a message, receives syscall results and exits. The original development probe constructs and validates a fixed image in memory. Update 0.0.51 additionally provides a VFS-backed path for that exact approved image, and can prepare other bounded static ELF files without executing them. Arbitrary independently compiled applications are not yet runnable from the shell.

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
- Limits include 128 program headers, 32 loadable segments and a bounded mapped-byte budget. `ElfExecutableFile` provides a bounded file snapshot API (maximum 64 MiB) with explicit file failure statuses. The approved diagnostic can be installed and executed through VFS; general filesystem-to-user execution remains outstanding.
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
| 0: read | fd=0; bounded copy to validated RW/NX stack pages from an eight-byte kernel diagnostic stream; actual bytes read, short read or EOF |
| 1: write | fd=1, complete range inside validated immutable RX fixture or the two admitted RW/NX stack pages, cumulative capacity 15 bytes; returns actual count |
| Invalid descriptor | -9 (EBADF) |
| Invalid nonempty buffer | -14 (EFAULT) |
| Zero-length write to fd=1 | 0, no pointer access |
| Insufficient diagnostic staging capacity | -28 (ENOSPC), no partial write |
| Unsupported number | -38 (ENOSYS) |
| 60: exit | Status 0 and complete capture; return control to kernel |

As of update 0.0.50, `vmsyscall` uses a 528-byte fixed fixture whose readable assembly source is in [fixtures/syscall-probe.s](fixtures/syscall-probe.s). It validates every return value and produces the original greeting through two writes (7 bytes from RX and 8 bytes received through read calls of 2 and 6 bytes across two adjacent RW/NX stack pages). Native dispatch selects by syscall number rather than test phase or exact instruction address. It checks the complete source range with subtraction instead of overflowing pointer arithmetic, with no partial copy on rejected requests. The diagnostic is still BSP-only, runs with interrupts masked, and uses a previously validated immutable RX page and two owned RW/NX stack pages. Both actual stack PTEs and the guard are checked before admission; guard and upper-bound crossings fail before any load. The read destination must be inside the writable stack interval, not RX. The entire requested range is checked even for short reads; zero-length calls do not access pointers. The diagnostic input stream is kernel-owned and reset each run. This adapts Cosmospolitan 0.2.79 `X64UserMemoryValidation` and `cabi_dispatch.c` console-read staged-transfer policy to Gen3’s Linux-style syscall convention. It is not a general active-address-space copy service or real stdin. The original EFER/STAR/LSTAR/FMASK and return/retirement checks are preserved. No arbitrary executable, general file descriptor or unrestricted active-memory access is enabled.


## Disk-backed native ELF diagnostics (0.0.51)

Adapted Cosmospolitan 0.2.79's real disk-backed approved image mechanism
(`examples/DevKernel/Commands/CabiImageCommands.cs` and
`src/Common/Userland/System/Cosmos.Kernel.System/Diagnostics/OfflineAddressSpace.Cabi.Process.cs`).
Gen3 uses its own VFS, static ELF loader, Linux-style syscall numbers,
physical frames and native strict admission. No CABI managed runtime is imported.

- `vmelfinstall <path>` creates a new 1024-byte diagnostic ELF on a writable mounted filesystem, flushes and reopens it to check every byte. Existing files are refused. A failed write can leave an incomplete file; remove it before retrying.
- `vmsyscallfile <path>` reads the file into an owned snapshot, closes the handle, compares every byte with the currently approved image, and maps that same snapshot. Header, code, padding, truncation, extension and different diagnostic virtual addresses are rejected before process allocation. The existing strict native gate remains unchanged. Reinstall under a new name if the diagnostic virtual slot changes across boots.
- `vmelfload <path>` prepares a static x64 ELF from VFS with 8 MiB file/image bounds, a 64 KiB guarded stack and 128 table pages maximum. It verifies the sealed resident size, initial argc and guard rejection, then retires without activating the root. It supports non-fixture static ELF preparation, not unrestricted execution.
- `fixtures/native-hello.s` is an independently assembleable, static Linux-style native example. Building it with GNU as and ld requires no C#, NativeAOT or runtime. Test it with `vmelfload` once copied to an existing mounted volume; `vmsyscallfile` must reject it.

Full managed C# application execution, managed runtime integration and dynamic
linking are expressly outside the current native-userland milestone.

## Persistent command disk (0.0.52)

The normal QEMU launcher keeps the ISO as the boot device and attaches a
separate, persistent 513 MiB raw disk at `Disks/Gen3-Commands.img` (512 MiB
FAT32 partition, 1 MiB alignment). This profile adapts Cosmospolitan 0.2.79
`tools/Cosmos.BootDiskBuilder/Program.cs`, `tools/RunCosmos-Qemu.ps1`
and `examples/DevKernel/Storage/FatBootstrap.cs`, preserving the upstream
Gen3 ISO boot path. Both Windows and Linux launchers use the same disk
path. A new image is created once; an existing image is validated and
never formatted, recreated or overwritten by the run command.

The guest recognizes the unique OEM/volume/serial and FAT32 geometry
instead of a fixed drive number, mounting it at `/System` at boot.
Duplicate identities refuse command-volume auto-mount. Other disks
retain the prior /mnt fallback when no command volume is found.
The volume starts with `COMMAND` and `CONFIG/PATH.CFG` (case-insensitive
FAT directory names; mount paths were case-sensitive until 0.0.56). PATH.CFG is reserved
for upcoming external shell lookup; it is not yet consumed.

A portable host tool creates and validates the image and can add
an ELF to COMMAND offline. It uses the shared updater lock and a
verified shadow image, refuses existing filenames and supports uppercase
8.3 names initially. The guest must be shut down before deploying.
From 0.0.53, Windows startup creates or validates the exact same disk
using PowerShell/.NET FileStream and a tiny deterministic seed; no
Python or WSL is required to boot. The Linux launcher retains its
Python 3 helper. Offline host ELF installation still uses that helper
on Windows Python or WSL. No admin or physical disk formatting is
required. The PowerShell provisioner opens existing images read-only,
validates MBR/BPB and both FAT copies, and only publishes new images
after verifying their complete SHA-256 against the original builder. The host checks the x64 ET_EXEC identification
and size, while the guest ELF parser remains the authority on whether
the file can be loaded; deployment is not execution admission.

This is a development command disk, not a production filesystem trust
boundary. Guest writes are currently allowed for the diagnostic.
Neither full managed application support nor unrestricted ELF execution
is introduced by this update. A limited Cosmos-specific NativeAOT
application build pipeline is the intended next compiler integration.

## Remaining work before general userland

- Complete a reviewed architecture-neutral runnable process/native thread API, scheduler publication, preemption, wait/exit, PID ownership and per-CPU kernel stacks/TSS, exception handling and SIMD/TLS context management.
- Complete remote SMP invalidation and stable shared kernel mapping ownership under all writers; validate with multiple actual CPUs and stress/fault injection.
- Generalize validated copy-from/to-user, syscall dispatch and process fault containment. Preserve safe return, guard kernel stacks, define resource limits and remove dependency on diagnostic allowlists.
- Connect filesystem executable snapshots to a real launcher and independently compiled static programs; introduce descriptors, console input/output, process lifecycle and shell execution.
- Extend architecture support to AArch64 translation/entry/exception/syscall handling and hardware validation. Dynamic linking, TLS, PIE/relocation and managed application support are later work.

See [verification and development history](elf-verification.md) for exact test evidence, reproduction instructions and milestone boundaries.

## External command discovery (0.0.55)

The DevKernel dispatcher's built-in/alias lookup now falls back to
`DiskCommandLoader`, using the Cosmospolitan `KernelCommandHost.TryExecuteExternal`
and `DiskCommandLoader.IsCommandName` pattern. Unlike Cosmospolitan's
protected private CABI storage, Gen3 uses the already mounted marker-identified
FAT32 disk; it does not open a second mount or assume the disk number.

`/System/Config/PATH.CFG` is read fresh for unknown command names and help.
It accepts up to eight ordered ASCII directory names under `/System/`,
one per line, with optional blank lines and whole-line `#` comments.
The provisioned file already contains `/System/Command`. A missing or
malformed config disables disk lookup; no implicit current-directory or
embedded fallback is used. Nested mounts under /System disable lookup.
Names use letters, digits, underscore and hyphen (64 characters maximum),
optionally ending in .elf. FAT performs the case-insensitive file lookup.
Built-ins and aliases always win. Help lists up to 128 regular ELF-named
candidates, not a guarantee of admission. Unknown names remain unknown.

The existing exact-snapshot execution gate is deliberately unchanged:
only the approved diagnostic ELF may run on the boot CPU with the verified
Ring 3 setup. Local-console commands take no arguments yet. The snapshot is
read, checked, mapped, run and retired by the existing diagnostic, including
its PASS output. Configured paths and a .elf filename do not establish trust.
This release does not claim arbitrary static ELF or NativeAOT execution.
The command disk remains writable, and is not a security boundary. The
lookup and mount checks are not an atomic namespace transaction; the
independent whole-file admission is mandatory regardless of lookup outcome.

### QEMU acceptance

On a boot of the updated ISO:
1. `mounts` and `cat /System/Config/PATH.CFG`: verify /System and /System/Command.
2. `vmring3setup` (the verified per-boot descriptor prerequisite).
3. `vmelfinstall /System/Command/HELLO.ELF` (only if the filename is unused).
4. `help` should list HELLO.ELF in the disk candidate section.
5. `hello` and `hello.elf` should both print Hello, Cosmos! and the successful
   diagnostic retirement output.
6. `hello test` must reject arguments rather than silently ignoring them.
7. `touch /System/Command/BAD.ELF`, then `bad`: expect file-snapshot refusal.
   `rm /System/Command/BAD.ELF` removes this test file only.
8. Run a built-in such as `help`; it must never dispatch a disk file of
   the same bare command name.
9. Optional: create /System/Tools with mkdir, install a fresh approved probe
   there, and use `write /System/Config/PATH.CFG /System/Tools` to test live
   path changes, then restore with `write /System/Config/PATH.CFG /System/Command`.
10. Reboot without formatting. Run vmring3setup and hello again if the
    diagnostic virtual address is unchanged. A changed diagnostic slot
    requires creating a new approved image; old bytes are never patched.
11. Unmount /System; lookup must stop. Remount the identified command volume
    at /System; lookup resumes without restarting the shell.

Host-side NUnit policy tests are in
`tests/Cosmos.Kernel.Tests.System/Shell/CommandSearchPolicyTest.cs`.
They link the same pure policy source used by DevKernel, not a duplicate.

## Case-insensitive filesystem namespace (0.0.56)

This also fixes the mount-prefix bug shared with Cosmospolitan's original
VfsManager implementation. The Gen3 kernel now compares mount names, mount
prefixes, driver names, FAT long names and short aliases with ordinal
case-insensitive comparison. Case is preserved in directory entries and
stored mount names, and the VFS slash separator is independent of the host.
The longest matching mount still wins and segment boundaries are respected:
`/system` does not match `/systematic`. A second mount at the same location
with different casing is rejected under the mount-table lock. Lookup,
read-only checks, mount-point guards, virtual-root listing, removal and
unmount therefore agree on mount identity. Driver-specific source strings
are not case-folded. Case-only renaming of FAT entries is not added here.

DevKernel uses case-insensitive command and alias matching without changing
argument casing or file contents. PATH.CFG accepts mixed-case /System
prefixes, and a nested /SYSTEM mount with different casing still disables
external lookup. The exact ELF snapshot admission and boot CPU requirements
are unchanged.

### QEMU acceptance

At a boot with the persistent disk mounted:
- `ls /system`, `LS /SYSTEM/command` and `ls /sYsTeM/CoMmAnD` must list
  the same entries as their original-case equivalents.
- `cd /sYsTeM/cOmMaNd`, `pwd`, `ls`: the directory must work, even if
  the prompt retains the spelling typed by the user.
- `cat /SYSTEM/config/path.cfg` must read the existing configuration.
- `vmring3setup`, then `HELLO.ELF`, `HeLLo`: the existing approved file
  should run without reinstalling it.
- `mkdir /system/CaseTest`, `touch /SYSTEM/cASEtEST/Mixed.Txt`,
  `ls /system/casetest`, `rm /SYSTEM/CASETEST/MIXED.TXT`,
  then `rm /system/casetest`: exercise mixed-case mutations on a fresh
  test directory only. Do not remove pre-existing files.
- With the command disk mounted, use its indices from `mounts` in
  `mount <disk> <part> /SYSTEM`: it must reject the duplicate before
  opening the driver. Never format.
- From /System/Command, `unmount /sYsTeM` should detach and return the
  invoking shell to /. Remount with the actual indices at /system;
  the original data remains and hello should work again.
- `write /system/config/path.cfg /sYsTeM/cOmMaNd` should preserve lookup;
  restore the original /System/Command spelling afterwards if desired.

The NUnit tests directly exercise the actual VFS mount-selection and FAT
name-comparison functions, as well as the previous command-search policy.
They do not exercise real block I/O or the scheduler lock without a booted
kernel. Unicode casing follows .NET ordinal comparison, not full Unicode
normalization or every legacy FAT OEM code page.

## Host .NET ELF command builder (0.0.60)

The console and storage mechanisms remain the Cosmospolitan-inspired
mounted command namespace and offline command disk introduced earlier.
The new dependency-free host .NET 10 application in
`examples/HostTools/Gen3ElfBuilder` shares the exact ELF diagnostic byte encoder with
the kernel. The native gate and syscall dispatch are unchanged.
There are two build modes:

- `probe`: independently writes the same approved static x64 ELF that
  the kernel can create. No existing guest executable is copied. It can
  execute through the current exact-image admission gate.
- `print`: transforms a 1–512 byte text file into a distinct, freestanding
  x64 ELF using a native write/exit instruction sequence. The current
  kernel can prepare it in an inactive address space but **must reject
  attempted live execution**. It is not a C# application compiler or
  managed userland runtime.

Both emit a single read-execute PT_LOAD with a 1024-byte file, no runtime
dependencies, and the same selected page-aligned diagnostic address (entry
offset 0x100). Do not guess the current diagnostic address: boot the guest,
run `vmelfload /System/Command/HELLO.ELF` on its existing approved probe
and record the displayed entry=0x... value. If the current approved image
no longer runs, install an approved probe under a fresh unused name first.

Shut down QEMU before offline installation. From the Windows repository
root, substitute the actual displayed hexadecimal entry for ENTRY below:

```powershell
dotnet run --project examples/HostTools/Gen3ElfBuilder -- probe ENTRY HOST.ELF
"Hello from an independent host-built ELF!" | Set-Content -Encoding ascii native-message.txt
dotnet run --project examples/HostTools/Gen3ElfBuilder -- print ENTRY native-message.txt PRINT.ELF
wsl.exe --cd /mnt/c/OSDev/Cosmos-Gen3 python3 tools/Gen3CommandDisk/command_disk.py install HOST.ELF HOST.ELF
wsl.exe --cd /mnt/c/OSDev/Cosmos-Gen3 python3 tools/Gen3CommandDisk/command_disk.py install PRINT.ELF PRINT.ELF
```

The existing offline helper may instead be run using Python 3 on the host.
It acquires the common updater lock and verifies a shadow copy before
publishing; it refuses existing filenames. No formatting is necessary.
If a destination already exists, use a fresh 8.3 name. Do not install
while QEMU is running. The builder also refuses an existing host file.
The Windows startup path remains Python-free; the optional offline
deployment step still requires WSL/Python.

Reboot and run:

1. `vmring3setup`, then `host`: expect the complete known syscall PASS and
   Hello, Cosmos! If the diagnostic slot has changed, the exact check
   must refuse; regenerate with the new entry and a fresh name.
2. `vmelfload /System/Command/PRINT.ELF`: expect a successful bounded
   preparation and retirement without execution.
3. `print`: expect explicit rejection by the known-image gate; no native
   instructions from PRINT.ELF should execute.

No kernel admission restrictions have been relaxed. The next execution
milestone must define a distinct bounded command runner with fault
containment and validated return/cleanup. General C# managed applications
remain explicitly out of scope.

## Automatic external command build and deployment (0.0.61)

The maintained manifest `examples/HostTools/Gen3ElfBuilder/commands.json`
is the source of truth for automatic build/deployment. Add each new command
to it alongside the source file, rather than adding arbitrary execution
to gitcommand. The previous host installer rejected every FAT long-name
entry. It now validates long-name chains, checks checksums, preserves those
rows, and checks both long and short names case-insensitively before adding
a new uppercase 8.3 command. Malformed/ambiguous entries are still refused.

In 0.0.61 both update scripts automatically built all manifest commands after a
successful kernel build and again before launching QEMU. 0.0.63 removes the
launch-time build and introduces persistent reuse (see below). On Windows the WSL
Python helper invokes the installed Windows .NET SDK via dotnet.exe;
on Linux it invokes dotnet directly. This uses the same shared lock as
the updater. No manual entry address or manual copy is needed: the helper
reads the existing HELLO.ELF (or HOST.ELF) entry address, including a valid
long-name alias, and uses the initial 0x400100 slot only on a fresh disk.
The kernel's exact-image validation is still authoritative on every boot.

All manifest command builds must succeed before installation; installation
uses one verified shadow transaction. Identical already-installed commands
are skipped, different existing bytes are refused (even if their name is
an LFN alias); no overwrite, rename or disk format is performed. Future
replacement of an already-installed version will need an explicit ownership
and replacement policy. The automatic builder currently understands probe
and print entries; future executable build modes will extend the manifest.
At 0.0.61 the print executable remained preparation-only; 0.0.62 adds the bounded live print profile below.

First install this update without a build action so the next invocation
uses the new updater: `update.bat PATH-TO-0-0-61.zip`, then
`update.bat build`, then `update.bat run`. Close QEMU before building.
Windows automatic deployment requires WSL Python and Windows dotnet.exe
interop (the user already used WSL for offline installation). Linux
requires Python 3 and dotnet. The disk seed/provisioner still does not
format an existing disk. Regression tests exercise valid LFN and collision
handling, all-or-nothing batch deployment, and simulated manifest builds.

## 0.0.62 — Automatic Ring 3 and bounded external print execution

The first compatible disk command initializes and verifies the BSP GDT/TSS
automatically; later invocations recheck the installed state. No manual
`vmring3setup`, per-file approval, or command-name registration is needed.
The existing bidirectional diagnostic and the independent host-built print
profile use separate native modes with a shared restoration/retirement path.
The print mode accepts 1–512 bytes of ASCII text (including tab, CR and LF),
validates the entire ELF snapshot, revalidates the machine instructions after
the private CR3 switch, bounds the write, checks exit status, and publishes
only captured output after successful reclamation. Names and messages may vary.

Test from a fresh boot: run `print`, `host`, `PRINT`, then `print` again,
without manually setting up Ring 3. Verify the independent message, host
diagnostics, and serial `[vmprint] PASS` and retirement messages. Reboot and
repeat. No disk reformat or manual deployment is needed.

This follows Cosmospolitan's separation of command discovery, image loading,
syscall dispatch, and process retirement. It remains a bounded bring-up path:
arbitrary static ELF instructions, arguments, general file descriptors,
preemption, and general fault containment are not yet supported. Malformed
and incompatible images must fail rather than enter an unbounded IRQ-masked
trampoline. Full managed C# userland is outside this milestone.


## 0.0.63 — Build-only, persistent external command artifacts

On Windows and Linux, the updater runs external command preparation immediately
after the OS build succeeds. `update.bat run` and `./update.sh run` attach the
already provisioned image and start QEMU, without invoking the ELF builder,
WSL Python, or any host disk installer. If the image is missing, build first.

Host outputs are retained under `artifacts/gen3-command-cache/` with their
manifest 8.3 filenames. The initial migration imports valid installed commands
from `/System/Command` without invoking .NET. Subsequent builds reuse a file
already on disk or redeploy its cached host copy if absent on the disk. Only
a name missing from both locations invokes the .NET host builder. Cached
successful builds survive a later command failure; guest deployment remains
one verified batch transaction under the existing updater lock. No cache or
guest executable is overwritten or reformatted. Conflicts fail explicitly.

This policy is intentionally **build once per command name**, not timestamp
or source-hash rebuild. Editing the message source or builder will not replace
an installed executable. Use a new manifest name for an intentionally new
version, or explicitly remove both copies after backing them up. Cache
directories are excluded from the updater commit scope. The current static
profiles still require the shared guest ELF entry slot; inconsistent copies
are refused rather than relocated automatically.

To test: close QEMU, install the update without an action, then run build twice.
The first build should import the already-installed HOST and PRINT commands
(or build missing ones). The second should report zero built and no .NET host
builder calls. Run should show QEMU and disk attachment only. If a new command
name is added to the manifest, the next build compiles and installs only that
name. Kernel execution capabilities are unchanged from 0.0.62.


## 0.0.64 — Source-aware incremental builds and executable replacement

The build-once rule in 0.0.63 is superseded. After a successful OS build,
each manifest command is compared with a SHA-256 fingerprint of its own
manifest record and source, the shared host builder source/project files,
the linked encoder and SDK selection, and the entry address. If unchanged,
the current compiled output is reused. Adding another manifest entry does
not invalidate existing ones. A change to common builder source rebuilds
all affected commands. Editing only a command's message rebuilds that
command (and any other command sharing that source). Modification times alone
do not trigger rebuilding. Run remains launch-only on Windows and Linux.

The first build under 0.0.64 must establish source fingerprints because
0.0.63 did not record them. Existing manifest executables therefore receive
a one-time rebuild; subsequent builds compile only changed or missing
outputs. The host cache retains the named ELF files, a state.json receipt
and immutable hash-addressed successful build objects. The receipt records
old/new output hashes across interrupted deployment so successful compilation
can be reused even if a later build or deployment failed.

When a rebuilt command changes bytes, only its corresponding existing
manifest ELF is replaced in a verified shadow transaction, and the named
host cache file is published after disk deployment. The current profiles
are fixed 1024-byte images: replacement keeps the existing allocation,
directory record and long filename alias. Cross-linked FAT allocations,
unexpected foreign modifications, conflicting legacy cache copies and
invalid images are refused. Manual offline install cannot overwrite.
No unrelated file is removed and no image is reformatted. This replacement
mechanism does not yet support size-changing profiles or arbitrary ELF
execution; those will require later loader and installer work.

Test with QEMU closed: build twice; the first establishes receipts and
the second compiles zero commands. Edit the text in
examples/HostTools/Gen3ElfBuilder/Messages/Print.txt (plain ASCII, 1–512
bytes), build again, verify only PRINT.ELF rebuilt, and launch with
update run. The new text should appear when executing print. A fourth
build without changes must skip both programs.

## 0.0.65 — Native argc/argv and external ARGS.ELF

The external shell forwards its existing whitespace-separated tokens to the
ELF launcher. The new host-built ARGS.ELF is automatically included in the
command manifest and built/deployed after the OS, using the 0.0.64 incremental
builder. It loads actual argc and argv[] from the initial System V stack
in Ring 3, scans each NUL-terminated argument, calls write(1, ptr, len) and
writes a newline after each, then exits. The kernel independently verifies
the exact ELF snapshot and the instructions in the private RX page. It
validates argc, argv vector bounds and sentinel, and each used argument string within the verified
RW/NX stack page, checks every actual syscall pointer/length and ordering,
and verifies output against the supplied arguments after restoration and
retirement. The existing HOST and PRINT profiles are unchanged and still
accept no arguments.

Run after a successful build: `args Cosmos Gen3 ring3` should display each
token on its own line. `ARGS Test` checks case-insensitive command discovery.
`args` without arguments or more than eight arguments must fail before
entering Ring 3. Test `host` and `print` again to verify the old profiles.
Current limits: 1–8 nonempty printable ASCII tokens, 512 total output bytes
including newlines. The shell continues to split on spaces; quoted arguments,
Unicode, arbitrary syscall sequences and arbitrary machine code are not yet
supported. The bounded profile never enables interrupts in user mode;
scheduler/preemption and general fault containment still remain to be done.


### Native command exit status (0.0.66)

The .NET host builder automatically produces `RETCODE.ELF` and deploys it to
the existing FAT32 command disk after a successful kernel build. The existing
fingerprint cache skips unchanged builds; changes to shared builder code
invalidate affected command fingerprints. At the local console try
`retcode 0`, `retcode 42`, `retcode 255`, then `print` and `args one two`.

The fixed native fixture parses argv[1] and invokes syscall 60 (exit) with the
result in RDI. The native gate independently validates the actual mapped
argument and executable bytes, stages the real exit code, restores the boot
root and publishes a single byte only on verified completion. Reclamation
is required before the managed caller receives the status. Normal nonzero
returns are distinct from launch/cleanup failure (managed exitCode = -1).
Invalid arguments do not enter user mode.

This is a bounded BSP-only milestone, following the Cosmospolitan separation
of launch success and program result. It is not yet arbitrary ELF admission,
general process fault recovery, preemptive scheduling or a managed runtime.


### Verified native exception containment (0.0.67)

After build, the manifest deploys FAULT.ELF automatically. Invoke `fault ud`
(invalid opcode vector 6), `fault gp` (privileged HLT vector 13), and
`fault pf` (read of the verified uncommitted stack guard vector 14).
The argument is validated in managed code and independently in the native
mapped stack. The native IDT has distinct gates for the three vectors;
error-code frames are normalized and validated against the original
CPL3 selectors, TSS stack and private CR3 before any successful return.
For the page fault, require the guard address in CR2 and a user non-present
read error code (4). Require exact fixture RIP, RSP and expected vector
for all cases; mismatches retain the previous failure path. The one-byte
vector is only copied once after the kernel root, CR4, CR2 and IDT are
restored, and the process is retired using the existing LAPIC path.
The shell reports fault termination separately from normal exit.

This remains a bounded local BSP diagnostic, not arbitrary executable
admission or general scheduler fault recovery. No managed runtime work.
Unexpected kernel exceptions and fatal events remain fail-stop.


### Structurally admitted finite native commands (0.0.68)

The host .NET builder reads `examples/HostTools/Gen3ElfBuilder/Messages/Script.txt`
and compiles it to ordinary x64 instructions in SCRIPT.ELF. The disk manifest
deploys the file automatically after the kernel builds. Change the source
and build again to update the executable; an unchanged fingerprint skips
compilation. Additional manifest entries may use mode `script` and independent
ASCII source files. The grammar is zero to eight `write text` or
`stderr text` lines, each adding a newline, followed by `exit 0..255`.
Total data is at most 512 bytes.

The ELF and mapped RX page are checked structurally: exact finite instruction
grammar, RIP-relative data pointers, lengths, descriptors, exit and padding.
No command-name check or per-message byte whitelist is necessary. The native
dispatcher accepts stdout and stderr writes into one ordered staging buffer,
returns ENOSYS for unsupported calls, and captures actual exit status and
output length. Copy-out occurs only after validated kernel-state restoration,
and publication to the shell requires successful retirement. No unbounded
branches, calls, arbitrary native code, scheduler preemption, stdin or managed
userland are admitted by this profile. Existing diagnostic images remain
separate and unchanged.


### Controlled instruction budget (0.0.70)

BUDGET.ELF is an immutable eight-byte native loop (INC R12, JMP back; unreachable
UD2 and NOP). It never invokes exit. Invoke `budget 1`, `budget 16` or
`budget 255` to exercise the boot-CPU instruction-limit mechanism.
The host compiler deploys it with the normal incremental command manifest.

The verified CPL3 IRET frame enables TF for this image only. The private
vector-1 gate accepts actual single-step #DB traps with the expected DR6
status, original RSP, CPL3 selectors, TSS entry stack and CR3. The pure
step state machine checks exact alternating RIP and actual R12 counter
values, preserves GPRs on resumption, and terminates at the bounded positive
limit. DR6 is restored and verified on every returning path after it was
changed; active hardware breakpoints are unsupported. The captured step
count is published once after recovery and normal address-space retirement.
This is not a normal process exit.

This diagnostic is not a general asynchronous timer or arbitrary-code
watchdog: arbitrary code could manipulate TF, and transitions with a
hardware debugger using general-detect (DR7.GD) are unsupported. Real
preemptive scheduling needs independent timer/interrupt entry and full CPU
context, before relaxing executable admission. Other profiles are unchanged.

### Structured external process outcome (0.0.72)

The synchronous external launcher exposes an immutable ExternalCommandResult
with an explicit termination kind: Failed, Exited, Faulted or
InstructionBudgetExhausted. ExitCode, FaultVector and InstructionSteps are
mutually exclusive nullable values; Output contains verified user text, while
Diagnostic retains the original diagnostic response. Failed launches publish
no process result or output. The existing RunX64ExternalCommand overloads
remain compatible, including -1 for non-exit results.

The shell dispatches on the termination enum instead of interpreting output
prefixes. Ordinary successful commands with output do not show diagnostic
headers or an extra exit-code line. Nonzero exit statuses and silent normal
exits display the code. Faults and exhausted budgets are reported separately.
The lower-level BSP probe still returns a diagnostic string internally;
this update does not change hardware admission, scheduling or native code.
The typed contract will allow an eventual process manager to replace that
probe without changing shell interpretation again.

Regression: run print, args Cosmos Gen3, retcode 0, retcode 42, retcode 255,
fault ud, fault gp, fault pf, budget 1, budget 16, budget 255, script and host.
Invalid arguments must report a failure rather than a process exit.
Run print again after each recovered fault and budget termination.
