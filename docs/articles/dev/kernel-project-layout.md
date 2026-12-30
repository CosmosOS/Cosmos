# Kernel Project Layout

The Cosmos kernel is composed of layered projects to enforce a clean dependency graph. Dependencies flow **downward only**: a project must never reference a project above it in the hierarchy.

## Dependency Graph

```mermaid
flowchart LR;
	UsersKernel-->Cosmos.Kernel.System;
    Cosmos.Kernel.Drivers-->Cosmos.Kernel.System;
    Cosmos.Kernel.Drivers-->Cosmos.Kernel.HAL;
    Cosmos.Kernel.System-->Cosmos.Kernel.HAL;
	Cosmos.Kernel.Plugs-->Cosmos.Kernel.System;
    Cosmos.Kernel.Plugs-->Cosmos.Kernel.HAL;
    Cosmos.Kernel.Plugs-->Cosmos.Kernel.Core;
    Cosmos.Kernel.HAL.ARM64-->Cosmos.Kernel.HAL;
    Cosmos.Kernel.HAL.X64-->Cosmos.Kernel.HAL;
	Cosmos.Kernel.HAL.ARM64-->Cosmos.Kernel.Core;
	Cosmos.Kernel.HAL.X64-->Cosmos.Kernel.Core;
	Cosmos.Kernel.HAL-->Cosmos.Kernel.Core;
    Cosmos.Kernel.Core-->Cosmos.Kernel.Native.X64;
    Cosmos.Kernel.Core-->Cosmos.Kernel.Native.ARM64;
    Cosmos.Kernel.Core-->Cosmos.Kernel.Native.MultiArch;
```

## Project Descriptions

| Project | Purpose |
|---------|---------|
| **Cosmos.Kernel.System** | High-level OS APIs: Console, FileSystem (the VFS with the FAT, ext2 and ISO 9660 filesystems), Graphics (with the opt-in 3D types under `Graphics.Rendering3D`), Input, Network (with the experimental packet seam under `Network.Protocols`), Timers. The layer user kernels interact with. |
| **Cosmos.Kernel.Drivers** | The twenty-six drivers Cosmos ships over the driver kit: the PCI host and PCI Express root port drivers, the Intel E1000E and Realtek RTL8168 drivers, the virtio PCI and MMIO transport drivers, the virtio-net and virtio-input drivers, the four display drivers, `VirtioGpuDriver`, `VmwareSvgaDriver` (with its SVGA3D command layer and `Canvas3D`), `AmdDcnDriver` and `IntelGraphicsDriver`, the three block drivers, `AhciDriver`, `NvmeDriver` and the virtio leaf `VirtioBlkDriver`, whose disks the storage manager consumes, the HD Audio driver, `HdAudioDriver`, the USB drivers: `XhciDriver`, `EhciDriver` and `OhciDriver` with the hub, HID boot keyboard, HID boot mouse and mass storage class drivers, and the PS/2 drivers: `I8042Driver` with `Ps2KeyboardDriver` and `Ps2MouseDriver`. Each driver sits in a bus kind / category / driver folder, and its namespace follows the folder ([Driver Folders](coding-guidelines.md#driver-folders)): `Pci/` (`Audio/HdAudio`, `Bus/Ehci`, `Bus/Ohci`, `Bus/PcieRootPort`, `Bus/VirtioPci`, `Bus/Xhci`, `Display/AmdDcn`, `Display/IntelGraphics`, `Display/VmwareSvga`, `Network/E1000E`, `Network/Rtl8168`, `Storage/Ahci`, `Storage/Nvme`), `Platform/Bus/` (`I8042`, `PciHost`, `VirtioMmio`), `Ps2/Input/` (`Ps2Keyboard`, `Ps2Mouse`), `Usb/` (`Bus/UsbHub`, `Input/UsbKeyboard`, `Input/UsbMouse`, `Storage/UsbMassStorage`) and `Virtio/` (`Display/VirtioGpu`, `Input/VirtioInput`, `Network/VirtioNet`, `Storage/VirtioBlk`), so the xHCI driver is `Cosmos.Kernel.Drivers.Pci.Bus.Xhci.XhciDriver`. A User-layer driver assembly (`CosmosDriverAssembly`), held by the layer analyzer to what a kernel author can name, with no `InternalsVisibleTo` grant from any project; one RID-less package, with a `lib/net10.0` and a `lib/net11.0`, since it holds no architecture-specific code. Referenced by Cosmos.Kernel, so every kernel carries its drivers in the manifest. |
| **Cosmos.Kernel.HAL** | Hardware Abstraction Layer: shared logic, the platform contracts, all internal (`Boot/`: the boot contract `IPlatformInitializer` and platform registration `PlatformHAL`; `Timers/`: the tick source base with its timer entries (each `SoftwareTimer` handle in **System** wraps one)), the device categories (`Devices/`: `Display/` (with the display facets), `Input/`, `Network/` and `Storage/`, each holding the kind's contract and vocabulary, the sink a driver reports through (the block kind has none) and the ring's internal consumer; `IBlockDevice`, which kernels implement and drive directly, and `MacAddress` are the stable ones), the driver kit (`DriverKit/`, with the driver and its binding at its root, what a binding hands out under `Resources/`, `Interrupts/` and `Threading/`, its six bus kinds under `DriverKit/Buses/` (synthetic, platform, PCI, virtio, USB and PS/2, a folder each), and its internal registry and engine under `DriverKit/Engine/`). The firmware display the kit publishes over the boot framebuffer sits with the display kind. No unsafe code ([Unsafe Code](coding-guidelines.md#unsafe-code)). [HAL Folders](coding-guidelines.md#hal-folders) gives the rules for its folders. |
| **Cosmos.Kernel.HAL.X64** | x86-64 platform code: the machine description (the 8042 and PCI host nodes), the I/O APIC line routing, the PIT and the CMOS RTC. No device driver. |
| **Cosmos.Kernel.HAL.ARM64** | ARM64 platform code: the machine description (the ECAM host and the virtio-mmio slots, from ACPI's MCFG, the device tree or the virt machine's table), the GIC line routing, the generic timer and the PL031 RTC. No device driver. |
| **Cosmos.Kernel.Core** | Low-level runtime: memory management, GC, scheduler, serial I/O, panic handler, the kernel CSPRNG behind `RandomNumberGenerator` ([Random numbers](../user/random.md)), and what the bootloader and the firmware hand over (`Firmware/`: the boot framebuffer, the device tree parser the ARM64 description reads, the boot time, the bridge to the ACPI MCFG table the native boot code parses, and the clock read through the UEFI runtime services). The kernel layer that holds the unsafe code: the layers above reach memory through its address-based entry points (`MemoryBlock` with `PageAllocator.AllocBlock`, `AddressSpace.HhdmOffset`). |
| **Cosmos.Kernel.Native.X64** | x86-64 assembly files (`.s`, GAS syntax): interrupt stubs, context switching, SIMD. |
| **Cosmos.Kernel.Native.ARM64** | ARM64 assembly files (`.s`, GAS syntax): exception vectors, context switching. |
| **Cosmos.Kernel.Native.MultiArch** | Cross-platform native C code (ACPI, libc stubs). |
| **Cosmos.Kernel.Plugs** | IL-level method replacements for BCL types (`Console`, `Thread`, `Environment`, etc.). |
| **Cosmos.Kernel.Boot.Limine** | Limine bootloader protocol integration. |
| **Cosmos.Kernel** | The aggregator every kernel references. Pulls in Boot.Limine, Core, Drivers, HAL, Plugs and System, ships the `kmain` bootstrap C sources, and holds the library initializer that wires up the CPU exception handlers and the scheduler. No public types. |

## Build System Projects

| Project | Purpose |
|---------|---------|
| **Cosmos.Build.Patcher** | IL patcher: applies plugs and patches at build time. |
| **Cosmos.Build.Ilc** | Custom ILC (IL Compiler) integration for NativeAOT. |
| **Cosmos.Build.Asm** | Clang assembly compilation (GAS-syntax `.s` files for both x64 and ARM64). |
| **Cosmos.Build.CC** | Clang cross-compilation for x64 and ARM64 bare-metal targets. |
| **Cosmos.Build.Common** | Shared build props, architecture picker. |
| **Cosmos.Build.API** | Plug attributes (`[Plug]`, `[PlugMember]`) and enums. |
| **Cosmos.Build.Analyzer.Patcher** | Roslyn analyzer for plug correctness. |

## Rules

- **Never** reference upward (Core must not reference HAL or System)
- **Never** reference a platform-specific HAL project from Core
- Cross-cutting concerns (memory, scheduler, serial) go in **Core**
- Unsafe code goes in **Core**: HAL, HAL.X64, HAL.ARM64, System and Drivers compile with `AllowUnsafeBlocks=false`, and what they need from memory or the firmware is a Core entry point
- Platform code (machine descriptions, interrupt line routing, tick sources, firmware clocks) goes in **HAL.X64** / **HAL.ARM64**; device drivers go in **Cosmos.Kernel.Drivers** over the kit
- User-facing APIs go in **System**
- The hardware contracts the ring still shares (`IBlockDevice`, `MacAddress`) are defined in **HAL**, outside the kit's experimental seam; the other device kind types beside them under `Devices/` are on the seam, and the network device the stack drives is internal to **System**
- A driver written over the driver kit for a device the kit's buses reach goes in **Drivers**, which references only System and HAL and never the arch assemblies

For coding style and implementation patterns, see [Coding Guidelines](coding-guidelines.md).
