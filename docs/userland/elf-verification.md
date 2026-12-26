# ELF execution verification and development history

Companion to [ELF userland execution foundation](elf-execution.md). Baseline: experimental Gen3 update 0.0.44. Evidence date: 23 December 2026.

## Reproduce on the Windows development checkout

From the repository root, using the installed .NET 10 SDK (the project otherwise also targets .NET 11):

```powershell
dotnet test tests/Cosmos.Kernel.Tests.System -p:CosmosKernelTargetFrameworks=net10.0 -p:UseSharedCompilation=false --filter "FullyQualifiedName~Processes.Elf"
```

Build and boot the x64 DevKernel ISO using the normal Gen3 development build process. In the ProjectLithos checkout the local updater commands are `.\update.bat build` and `.\update.bat run`. These updater scripts are not a prerequisite for the upstream implementation.

In a freshly booted test VM:

```text
vmring3check
vmring3setup
vmring3check
vmring3
vmsyscall
vmsyscall
vmroot
vmelf
vmring3
```

Run only in a disposable test VM. Save the full serial log and host test output, including failures. A command refusing unsupported CPU or mapping state is not a passing execution test. Repeat setup to verify idempotence; repeat the execution probes to exercise cleanup. These bounded probes do not replace an SMP stress or general process isolation test.

## Evidence from the successful x64 run

Source: developer-provided serial log dated 2026-12-23 00:31:42. Selected exact output from the final 0.0.44 run (addresses and ordinary boot messages omitted):

```text
[vmring3] PASS: CPL3 frame and result 42 verified; boot state restored and private frames reclaimed.
[vmsyscall] Captured actual user write: Hello, Cosmos!
[vmsyscall] PASS: write returned 15, unsupported syscall returned -38, exit(0), MSRs restored and frames reclaimed.
[vmsyscall] Captured actual user write: Hello, Cosmos!
[vmsyscall] PASS: write returned 15, unsupported syscall returned -38, exit(0), MSRs restored and frames reclaimed.
[vmroot] PASS: IPI acknowledged and private frames reclaimed.
[vmelf] Verifying entry and initial argc through actual private CR3.
[vmroot] PASS: IPI acknowledged and private frames reclaimed.
[vmring3] PASS: CPL3 frame and result 42 verified; boot state restored and private frames reclaimed.
```

The setup reported GDTR limit 0x67, TR 0x58, user CS 0x53, SS 0x4B and I/O bitmap offset 0x68. The serial log confirms two successful syscall executions, successful Ring-3 probes before and after syscall execution, and subsequent paging/ELF regression round trips. The self-IPI proves the local interrupt path, not remote SMP shootdown. Frame reclamation and state restoration are assertions checked by the diagnostic itself, not an independent exhaustive leak or isolation audit.

## Host tests

The suite lives in `tests/Cosmos.Kernel.Tests.System/Processes/Elf/`:

| Test class | Coverage |
|---|---|
| Elf64LoaderTest | ELF format, invalid inputs, limits, segments, permissions, transactional load failures |
| Elf64InitialStackTest | Initial stack contents, alignment, vectors, auxiliary data, invalid sizes and overlap |
| Elf64ProcessLoaderTest | File snapshots, process preparation, image and stack transactions and diagnostic fixtures |
| CoreElfProcessTargetTest | Adapter/ownership transfer, rollback and prepared context |
| VirtualMemorySpaceTest | Region reservation, page accounting, memory protection, private tables and retirement |
| AddressSpaceLifetimeTest | Admission, generations, CPU participation, retirement acknowledgement and mailbox semantics |
| X64SharedKernelMappingsTest | Shared topology and private root validation, borrowed branches |
| X64BootUserDescriptorsTest | Descriptor/TSS validation and setup policy |
| X64UserEntryFrameTest | User selector, address, flags and IRETQ frame validation |

Reported host filtered-suite results during development: 51, 79, 157, 159, 180, 192, 204 and 225 passed, no failures reported for those runs. The 225-test run was explicitly reported with zero failures/skips. Later release notes forecast 234, 246, 255, 282, 303, 307 and 311 tests as cases were added. **311 is the expected 0.0.44 total, not a confirmed NUnit result**; the final serial log is runtime evidence only. Record the current actual test total and warnings/errors before requesting merge. No claim is made that the final build is independently reproduced on Linux or ARM64.

Development archives were checked for patch application against reconstructed baselines and, for native changes, assembler/disassembly and fixture encoding consistency. These checks do not substitute for compilation or hardware tests on the complete repository.

## Development sequence

| Development update | Milestone |
|---|---|
| 0.0.25–26 | ELF64 parser, load plans, transactional image loader; initial System V stack builder and tests |
| 0.0.27 | Bounded executable-file snapshots and full process image/stack transaction |
| 0.0.28–29 | Unpublished process owner, physical page allocator adapter, virtual regions and resident page accounting |
| 0.0.30–32 | Analyzer/layer boundary corrections; HAL prepared-process facade; build/diagnostic fixes |
| 0.0.33–35 | Inactive x64 page tables, root template and shared kernel mappings; integration with Gen3 VM infrastructure |
| 0.0.36 | Address-space generation, per-CPU admission and safe retirement |
| 0.0.37 | Stable upper-half kernel topology, deferred local TLB completion and reclaim policy |
| 0.0.38 | Native private CR3 round trip and real LAPIC self-IPI |
| 0.0.39 | Correct boot-lower-map refusal with temporary borrowed supervisor branches and cleanup |
| 0.0.40 | Actual ELF entry and argc translations through private root |
| 0.0.41 | Ring-3 entry prerequisite and descriptor discovery |
| 0.0.42 | BSP user GDT/TSS setup and dedicated RSP0 |
| 0.0.43 | First controlled ELF CPL3 execution and validated hardware return (42) |
| 0.0.44 | Real SYSCALL, bounded write, ENOSYS and exit, with state restoration |
| 0.0.45 | Documentation-only milestone checkpoint |
| 0.0.46–50 | Inactive user copies, strict syscall fixture admission, two-page stack and bounded read/write; 0.0.50 confirmed on Windows/QEMU by Dave |
| 0.0.51 | Disk-backed approved executable and general inactive ELF file preparation; Windows/QEMU binary built, guest test blocked by absent hard drive |
| 0.0.52 | Persistent separate FAT32 command disk, boot auto-mount, offline host deployment; Windows build passed, guest blocked by stale host Python launcher |
| 0.0.53 | Windows PowerShell/.NET disk provisioning without Python; guest validation pending |

These are local development package identifiers, not upstream Cosmos releases.

## Upstream issue #3271 traceability

| Requirement | Current state |
|---|---|
| Platform-agnostic paging API | Internal preparation/ownership foundation implemented; production active mappings and ARM64 backend outstanding |
| Native threads | Initial entry/stack context and controlled native transition; no general thread scheduler/preemption |
| ELF loader | Static bounded parser, loader, stack, private memory and x64 execution verified with fixed in-memory probe; approved VFS path introduced in 0.0.51; arbitrary executable launch outstanding |
| Syscalls | Live x64 proof for bounded read/write/ENOSYS/exit; general dispatch, user copy and FD semantics outstanding |
| Independent shell/apps | Not implemented; depends on general process execution, console and filesystem services |

The appropriate upstream review is a draft userland foundation PR, not closure of the entire feature issue.
