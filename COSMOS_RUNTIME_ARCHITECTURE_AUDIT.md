# Cosmos OS Gen3 — foundational runtime and multi-kernel audit (6.7.0)

**Scope:** Source snapshot supplied in `Cosmos_MultiKernel_v6_Interrupts_Windows_Build_Full.zip`, with the latest `BuildCosmos-Windows.ps1` overlaid from `Cosmos-6-6-0.zip` (the Windows build the user reported successful).

**This is evidence, not certification.** No .NET 10 SDK, Windows Cosmos NativeAOT linker, or QEMU was available in the audit environment. The linked DevKernel ELF from the user's computer has **not** been inspected here. Never interpret a successful build or this report as confirmation that the microkernel/hybrid architecture works.

## Verified from source

| Question | Evidence | Finding |
|---|---|---|
| Does `linux-x64` just label NuGet assets? | `src/Cosmos.Build.Ilc/build/Cosmos.Build.Ilc.targets`, `--targetos:linux`, `--targetarch:$(CosmosArch)` | **No.** NativeAOT deliberately selects Linux-targeted code generation/platform paths. |
| Which runtime pack? | `src/Cosmos.Sdk/Sdk/Sdk.targets`, `Microsoft.NETCore.App.Runtime.NativeAOT.$(RuntimeIdentifier)` | A Linux-RID NativeAOT runtime pack is resolved for the kernel build. |
| Does Cosmos demand Linux's system libraries at link time? | `src/Cosmos.Build.Common/build/Cosmos.Build.Common.targets`, `-nostdlib` and `-static` | The *intended* ELF link is static with no standard OS libraries; the *actual* final ELF must still be checked. |
| How are `libSystem.Native` imports handled? | `src/Cosmos.Kernel.Core/build/InteropAPI.txt`; `src/Cosmos.Sdk/Sdk/Sdk.targets` | The direct-P/Invoke list requests static link-time resolution; Cosmos native exports and plugs replace selected interfaces. |
| Who implements file I/O? | `src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs` | Existing `Interop.Sys` file plugs use `FileDescriptorTable`/Cosmos VFS rather than a Linux kernel. |
| Is the .NET PAL fully implemented? | `src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs` | **No.** Sockets and memory-mapped file services have unsupported/failing implementations; Linux socket-address layouts are retained for compatibility. |
| Are the kernel styles implemented? | `src/Cosmos.Kernel.Contracts/KernelArchitecture.cs`; `src/Cosmos.Kernel.System/Hosting/MonolithicDriverHost.cs` | `Microkernel`, `Hybrid`, and `Custom` currently have enum declarations. The visible driver host is monolithic and invokes `DriverEngine.Start()`. |
| Is Cosmos.BCL already a separate CoreLib? | `MULTIKERNEL_FOUNDATIONS.md`; `src/Cosmos.BCL` | **No.** It is a separate portable support assembly. Current CoreLib is still `System.Private.CoreLib`. |

## What is **not** demonstrated yet

- No verified inspection of the final `DevKernel.elf` for PT_INTERP, DT_NEEDED, strong undefined references and potential syscall instructions.
- No confirmed boot test of this exact 6.6/6.7 binary in QEMU, including clean interrupt handling and SMP.
- No demonstrated userspace privilege transitions (x64 ring 3 / ARM64 EL0), separated kernel/user address spaces, protected IPC, or restartable user-mode device services for both architectures.
- No proven per-process NativeAOT runtime state, exception state, thread-local storage or garbage-collection isolation.
- No demonstrated selection of independent monolithic, microkernel, hybrid and custom hosts from a shared verified ABI.

## New audit tool in 6.7.0

`tools/audit_cosmos_runtime.py` (Python 3.8+, Python standard library only):

1. Records source evidence, with file paths and source line numbers.
2. Optionally opens the final ELF64 and verifies the architecture, ELF type, PT_LOAD presence, absence of PT_INTERP, absence of DT_NEEDED and absence of strong undefined symbols when a symbol table exists.
3. Scans executable PT_LOAD bytes for candidate x64 `syscall`, `sysenter`, `int 0x80` or ARM64 `svc` instructions and marks them **for review**, not as proven Linux calls. X64 raw-byte matches can be data inside other instructions; conversely, zero matches does not prove the whole runtime never requires OS services.
4. Writes a readable Markdown report and machine-readable JSON. It **fails** the structural test for external-loader/shared-library dependency, unexpected architecture and strong undefined symbols, but does **not** claim a kernel boot succeeded.

### On the user's Windows computer

After a successful `UpdateAndBuild.bat`, run from `C:\OSDev\Cosmos-Git`:

```bat
AuditCosmosRuntime.bat
```

If `output-x64\DevKernel.elf` is present, the default command audits it. The results are saved to:

`artifacts\architecture-audit\latest.md` and `latest.json`.

If the ELF is absent, the script runs a **source-only** audit and states that no binary inspection occurred. Python 3.8+ is needed by the new standalone audit; **the existing build script remains unchanged** and has no new Python requirement.

For an ARM64 linked ELF, if one has been produced separately:

```bat
python tools\audit_cosmos_runtime.py --elf path\to\kernel-arm64.elf --arch arm64 --markdown artifacts\architecture-audit\arm64.md
```

Tests (10 synthetic positive/negative cases, including missing loader/dependency, arch mismatch, unresolved symbol and syscall-opcode candidate detection):

```bat
python -m unittest discover -s tools -p test_audit_cosmos_runtime.py -v
```

## Implementation sequence after the linked ELF has been checked

1. **Runtime contract:** enumerate every native import/runtime requirement of the linked kernel; resolve each to a Cosmos implementation or an intentionally unsupported operation. Keep the original Linux-targeted runtime usable until replacing it is justified and tested.
2. **Architecture-neutral BCL and platform boundary:** introduce process-scoped optional console, files, clock, entropy, network and memory services, preserving the working monolithic adapters; prevent portable BCL code from accessing kernel globals.
3. **Protection foundations:** implement userspace entry/exit and separate page tables for x64 and ARM64 with fault containment; verify that user code cannot write kernel pages or another process's memory.
4. **IPC:** define a transport and ownership model with message validation, capability/handle lifetime, scheduling and cancellation. Test address-space crossings under load.
5. **Microkernel:** move one block-device driver service into a genuinely isolated user process and run a persistent end-to-end read/write test; add controlled service restart.
6. **Hybrid:** select which verified services run in kernel or user mode under the same interfaces and security policy. Assert equivalent behavior under both placements.
7. **Custom kernels:** document a stable ABI and implement a minimal third-party kernel-host example. Check that architecture selection changes actual startup and privilege boundaries—not just an enum.

**Gate before declaring any architecture implemented:** a passing independent test suite, successfully linked ELF, actual QEMU boot, isolation/security tests, fault and recovery tests, and an explicit feature coverage report. No release label may equate build success with architectural completion.
