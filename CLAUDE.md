# NativeAOT-Patcher (Cosmos Gen3)

Bare-metal C# kernel framework using NativeAOT. Ports the Cosmos plug system to NativeAOT for building x64 and ARM64 OS kernels.

## Setup

Requires .NET SDK 11.0.100+ (see `global.json`). First time or after `src/` changes:

```bash
./.devcontainer/postCreateCommand.sh
```

This builds all packages in dependency order, installs global tools (`cosmos-patcher`, `cosmos`), and configures a local NuGet source at `artifacts/package/release/`.

## Makefile (development with DevKernel)

Defaults: `ARCH=x64`, `TIMEOUT=30`, `KERNEL=HelloWorld`. Append `ARCH=arm64` to any target for ARM64.

```bash
make setup                          # Build all packages (.devcontainer/postCreateCommand.sh)
make build                          # Build DevKernel ISO
make run                            # Build + run in QEMU (x64 uses KVM)
make clean                          # Remove output-x64/, output-arm64/, artifacts/
make test KERNEL=Memory             # Run a kernel test suite (HelloWorld, Memory, TypeCasting, Timer, Network, Runtime, Threading, Math, GarbageCollector, Graphic, Audio, Storage, Fat, File, Iso9660, ...)
make test KERNEL=HelloWorld ARCH=arm64 TIMEOUT=90
make test KERNEL=Runtime FRAMEWORK=net10.0   # Build the test kernel for .NET 10 (the test kernels target net11.0)
```

Build pipeline: Source -> Patcher (IL method replacement via Mono.Cecil) -> ILC (AOT) -> GCC (linking) -> ISO (xorriso + Limine bootloader).

## Code style

The full rules are in the [Coding Guidelines](docs/articles/dev/coding-guidelines.md); naming and formatting are enforced by `.editorconfig`.

## Architecture

Dual-arch (x64/ARM64) with compile-time selection via `DefineConstants` and `RuntimeIdentifier`:

- **Native x64**: `src/Cosmos.Kernel.Native.X64/` - YASM `.asm` files (Runtime, WriteBarriers, InterfaceDispatch, Interrupts, etc.)
- **Native ARM64**: `src/Cosmos.Kernel.Native.ARM64/` - GAS `.s` files
- **HAL x64**: `src/Cosmos.Kernel.HAL.X64/` (platform code only: the machine description, the line routing, the tick source, the firmware clock)
- **HAL ARM64**: `src/Cosmos.Kernel.HAL.ARM64/` (platform code only: the machine description over ACPI, the device tree and the virt table, the line routing, the tick source, the firmware clock)
- Multi-arch packages bundle both architectures; NuGet selects by RID at build time

A kernel targets net10.0 or net11.0. The libraries compiled into a kernel (`CosmosKernelLibraryNames` in `Directory.Build.props`) build for both (`CosmosKernelTargetFrameworks`), the tools for net10.0, and each package carries both builds, so a kernel gets the one of its target framework. Code for one version only sits under `#if NET11_0_OR_GREATER`: in Core, where the NativeAOT runtime contract changed (interface dispatch cells, module section rows, the runtime exports each version calls). The native packages assemble `Runtime/net10.0/` or `Runtime/net11.0/` (dispatch stubs, write barriers).

## Feature switches

Kernel features are toggled via MSBuild properties in kernel `.csproj` files (all default to `true`):

`CosmosEnableInterrupts`, `CosmosEnableUART`, `CosmosEnablePCI`, `CosmosEnableTimer`, `CosmosEnableKeyboard`, `CosmosEnableMouse`, `CosmosEnableNetwork`, `CosmosEnableStorage`, `CosmosEnableGraphics`, `CosmosEnableScheduler`, `CosmosEnableUsb`, `CosmosEnableFinalizerThread` (the finalizers' own thread, off with the scheduler), `CosmosEnableBootConsole`

## Key paths

- `src/Cosmos.Sdk/Sdk/` - SDK props/targets consumed by kernel projects
- `src/Cosmos.Patcher/` - IL patcher CLI tool (Mono.Cecil-based)
- `src/Cosmos.Kernel.Core/Runtime/` - Runtime stubs (RhpThrowEx, exception handling, etc.)
- `src/Cosmos.Kernel.Core/Memory/` - Memory allocation, and `MemoryBlock`, the view over memory at an address that the layers built without unsafe code read and write through (`PageAllocator.AllocBlock` hands out pages as one)
- `src/Cosmos.Kernel.Core/Firmware/` - What the bootloader and the firmware hand over: the boot framebuffer (`BootFirmware`), the device tree parser the ARM64 description reads, the boot time, the bridge to the ACPI MCFG table the native boot code parses, and the clock read through the UEFI runtime services
- `src/Cosmos.Kernel.System/` - Higher-level services (Graphics with `DisplayManager`, the canvas over the kit's display kind and the opt-in 3D types under `Graphics.Rendering3D`, Network with `NetworkManager` and the experimental packet seam under `Network.Protocols`, Input, Timers with `TimerManager`, `AlarmManager` and the `SoftwareTimer` handle, Storage with `StorageManager` and its consumer of the kit's block kind, FileSystem with `VfsManager`, the VFS contracts and the Fat, Ext2 and Iso9660 filesystems, the last one read-only, and `Tmp`, the RAM filesystem behind the `/tmp` that exists with nothing mounted)
- `src/Cosmos.Kernel.HAL/Devices/` - What a device is, one folder per category (`Display/`, `Input/`, `Network/`, `Storage/`, the categories `Cosmos.Kernel.Drivers` uses beside `Bus/`): the kind's contract with its facets and vocabulary (`IDisplay` with `IDisplayModes` and `IHardwareCursor`, `IKeyboard`, `IPointer`, `INetworkInterface`, `IBlockDevice`), the sink a driver reports through (none for storage) and the ring's internal consumer; `IBlockDevice` (`Storage/`), which kernels implement and drive, and `MacAddress` (`Network/`) are stable, the rest is on the driver kit seam; `Display/` also holds `FirmwareDisplay`, the display the kit publishes over the boot framebuffer Core read
- `src/Cosmos.Kernel.HAL/DriverKit/` - How a driver finds and binds a device: the driver and its binding at the root (`Driver`, `DeviceBinding`, `DeviceNode`, matching and probing), what a binding hands out under `Resources/` (registers, regions, DMA), `Interrupts/` and `Threading/` (locks, events, threads, deferred work), the bus kinds under `Buses/`, a folder each (synthetic, platform, PCI with the bridge describe and resource placement behind hot-plug slots, virtio, USB, PS/2), and the internal plumbing (the registry, the engine, arbitration, `DriverLog`) under `Engine/`
- `src/Cosmos.Kernel.HAL/Boot/` - Internal only: the boot contract (`IPlatformInitializer`) and platform registration (`PlatformHAL`)
- `src/Cosmos.Kernel.HAL/Timers/` - Internal only: the tick source base with its timer entries (`TimerEntry`); `SoftwareTimer`, the handle `TimerManager.Schedule` returns, is the ring's wrapper over one, in `System/Timers/`
- `src/Cosmos.Kernel.Drivers/` - Shipped drivers over the kit (PCI host and PCI Express root port (hot-plug), E1000E, Realtek RTL8168 and RTL8169, the virtio PCI and MMIO transports, virtio-net, virtio-input, the display drivers virtio-gpu, VMware SVGA II with its SVGA3D layer, AMD DCN 3.1.5 (the Raphael integrated GPU) and Intel integrated graphics (Sandy Bridge to Raptor Lake), the storage drivers AHCI, NVMe and virtio-blk, whose disks `StorageManager` consumes, the xHCI, EHCI and OHCI host controllers with the USB hub, HID boot keyboard, HID boot mouse and mass storage class drivers, and the 8042 controller with the PS/2 keyboard and mouse class drivers), filed in bus kind / category / driver folders (`Pci/Bus/Xhci/`, `Virtio/Display/VirtioGpu/`) whose namespaces follow the folders; a User-layer driver assembly, one RID-less package
- `examples/DevKernel/` - Development kernel (use for testing changes)
- `examples/CSharpKernel/`, `examples/VisualBasicKernel/` - The simplest kernel, once in each language: prints a line at boot, then echoes back each line typed
- `tests/Kernels/` - 20 kernel test suites and the Drivers suite's driver library
- `dotnet/runtime/` - .NET runtime submodule (release/11.0 branch)
- `artifacts/` - Build outputs, NuGet packages, Limine bootloader

## GitHub

```bash
gh issue list --repo valentinbreiz/nativeaot-patcher
gh issue view <number> --repo valentinbreiz/nativeaot-patcher
```

Priority board: https://github.com/users/valentinbreiz/projects/2/views/2
