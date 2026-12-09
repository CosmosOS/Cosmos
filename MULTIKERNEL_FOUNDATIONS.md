# Cosmos Gen3 multi-kernel foundation — update v5

**Target branch:** `Multi-Kernel-Development` (GitHub branch names are case sensitive).
**Starting code:** `Cosmos_MultiKernel_v4_Windows_Short_Paths.zip`; selected changed files were verified to match the current GitHub branch blob SHAs on 2026-12-08.

## Implemented in this slice

- Introduced `Cosmos.Kernel.Contracts` with a kernel-architecture vocabulary and a driver-host startup contract.
- Reused the existing `Cosmos.Kernel.HAL.Devices.Storage.IBlockDevice` interface as the current block-device seam; did not create a conflicting duplicate. A protected IPC proxy and resource ownership will be added later.
- Extracted existing driver startup behind `MonolithicDriverHost`; it still invokes the unchanged `DriverEngine.Start()` operation during `Kernel.Start()`.
- Introduced `Cosmos.BCL`, a **portable BCL-support assembly**, with the software `BitOperations.Log2` fallback and clock-tick to `DateTime` conversion.
- Reduced the matching two plug files to thin platform/NativeAOT compatibility adapters. The `BitOperationsPlug` delegates to the portable algorithm; `DateTimePlug` still obtains hardware clock ticks and delegates only their conversion.
- Added both projects to `cosmos.slnx` and `Packages.slnx` and linked them into the existing project reference graph.
- Did not touch existing CoreLib or runtime internals, the bootloader, driver hardware semantics, public Cosmos.Kernel.System APIs, or the original `gen3` branch.

## Architecture boundaries

```
Application / .NET System.* API
      | (existing plug/NativeAOT hook, for now)
      v
Cosmos.Kernel.Plugs              [compatibility adapters]
      |        \
      |         -> Cosmos.BCL     [pure algorithms and BCL-facing semantics]
      v
Kernel / platform implementation [monolithic now; isolated proxies later]
      ^
      |
Cosmos.Kernel.Contracts          [stable types/interfaces]
```

`Cosmos.BCL` is **not** the Microsoft `System.Private.CoreLib` assembly. We are factoring portable implementations out of plugs first. Replacing the corresponding CoreLib methods directly is a later, separately validated NativeAOT toolchain task. Treating the compatibility assembly as if it were already CoreLib would be misleading.

`KernelArchitecture.Microkernel`, `Hybrid` and `Custom` are **declarations, not implemented architecture selectors**. No user-mode process isolation or IPC is claimed.

## Plug inventory for next migration stages

- **Portable candidates:** numerics fallbacks, object-independent parsing/formatting and conversions; migrate into `Cosmos.BCL` without referring to HAL or kernel-specific state.
- **Platform-bound adapters:** console/session, filesystem/VFS/PAL (`Interop.Sys`), clock and time source, environment/process state, network sockets, entropy. These must delegate through explicit platform interfaces before relocating their policy into BCL.
- **Core runtime/NativeAOT-sensitive:** NativeMemory, GC, startup helpers, frozen heap, stack trace metadata, AppContext knob/runtime hooks. Retain plugs until the runtime ABI and ownership model is established.

**Never allow Cosmos.BCL to reference Cosmos.Kernel.System, HAL, memory allocators, physical addresses or privileged native imports.** A microkernel BCL needs process-scoped state and authorization, not access to global kernel objects.

## Next concrete slices

1. Define a process-aware `IBclPlatform` with optional console, file, clock, network and entropy capabilities and strict failure semantics.
2. Extract existing console and file PAL logic into portable BCL orchestration plus monolithic adapters, retaining the current `[Plug]` wrappers.
3. Implement x64 separate address spaces and user-mode transition; then an IPC transport adapter for one block service.
4. Add independent NativeAOT user-process runtime state before attempting BCL use in an isolated process.
5. Only after equivalent tests pass, replace or remove specific legacy plugs and modify the CoreLib build where supported.

## Validation status

Static project graph and XML checks can be run with `python tools/verify_foundations.py`.
A full .NET 10 build, NativeAOT patcher check, x64/ARM64 boot, and run-time BCL regression were **not run** in the packaging environment because the dotnet/QEMU tools are absent.

From your existing Windows tree (after applying the delta):

```powershell
python tools/verify_foundations.py
dotnet build cosmos.slnx -c Debug
# Then run the known-good DevKernel build and your normal manual QEMU launch.
```

If new packages are not yet built, run the Gen3 repository's normal package bootstrap/setup script before the kernel build. Preserve and compare to your working monolithic baseline.
