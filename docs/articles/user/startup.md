# Kernel Startup

In this article, we'll explore what happens from the moment your machine is powered on until the first call to your kernel's method: the boot chain, the initialization phases, and the lifecycle on which your kernel is based.

The main differences if you come from Gen2:

| | Gen2 | Gen3 |
|---|---|---|
| Compiler | IL2CPU | .NET NativeAOT (ILC) + the Cosmos IL patcher |
| Firmware | BIOS | UEFI, on x64 and ARM64 |
| Bootloader | Limine | Limine |
| Entry plumbing | IL2CPU emits the call to `Kernel.Start()` | A source generator emits `CosmosEntryPoint.Main()` |
| Lifecycle | `BeforeRun` / `Run` / `AfterRun` | `BeforeRun` / `Run` / `AfterRun` (unchanged) |

The steps from power-on to your kernel's main loop have pages of their own:

- [The Boot Chain](startup-boot-chain.md) follows the machine from power-on to your kernel's `Start()`.
- [How the Managed Kernel Comes Up](startup-managed-kernel.md) details the third phase of that chain, where the C# runtime and the Cosmos packages start.
- [The Generated Entry Point](startup-entry-point.md) details the fourth phase, the `Main()` method the SDK writes for you, which starts your kernel.
- [Managed Kernel Lifecycle](startup-lifecycle.md) follows what your kernel's `Start()` does, from enabling interrupts to calling your `BeforeRun()`, `Run()` and `AfterRun()`.

## A minimal kernel

```csharp
using System;
using Sys = Cosmos.Kernel.System;

namespace MyOS;

public class Kernel : Sys.Kernel
{
    protected override void BeforeRun()
    {
        Console.WriteLine("Cosmos booted successfully!");
    }

    protected override void Run()
    {
        Console.Write("Input: ");
        string? input = Console.ReadLine();
        Console.Write("Text typed: ");
        Console.WriteLine(input);
    }
}
```

- `BeforeRun()`: one-time setup (mount a [filesystem](filesystem.md), configure the [network](network.md), draw a splash screen).
- `Run()`: your main loop body. It is called again as soon as it returns, so it does not need to loop itself; keep it re-entrant.
- `Stop()`: call it from anywhere to exit the loop after the current `Run()` completes.
- `AfterRun()`: optional cleanup once the loop has ended.

> [!WARNING]
> An uncaught exception inside `Run()` propagates out of the loop, so wrap the body in `try`/`catch` if a command failing should not take the kernel down.

## Customizing startup

`OnBoot()` runs before the console exists, the right place for early setup of your own. Interrupts are already enabled and the driver stage has run, so a device a driver bound is usable from here on. Code that must run before the driver stage belongs in an override of `Start()` itself, which runs with interrupts off only on a kernel whose `Main` runs on the boot stack. An `OnBoot()` override looks like this:

```csharp
protected override void OnBoot()
{
    base.OnBoot();   // keep the KernelConsole setup; drop this line to boot headless

    // your early initialization here
}
```

> [!NOTE]
> A headless kernel that later wants `Console` output calls `KernelConsole.Initialize()` itself: `Console.WriteLine` does not bring the console up on its own. The call is idempotent, so it is safe whether or not `base.OnBoot()` already ran, and it returns `false` when graphics are compiled out, no display is published, or the display has no mode.

> [!NOTE]
> For total control you can override `Start()` itself and take over the lifecycle: the default implementation in [`Cosmos.Kernel.System/Kernel.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Kernel.cs) is small and a good starting point to copy from.

## The kernel command line

Limine passes a command line to the kernel: the `cmdline:` entry of the `Bootloader/limine.conf` file in your kernel project. It comes out the standard way:

```csharp
foreach (string arg in Environment.GetCommandLineArgs())
{
    Console.WriteLine(arg);
}
```

## Watching a boot

Every phase of the [boot chain](startup-boot-chain.md) logs to the serial port (COM1), which `cosmos run` connects to your terminal, the first thing to read when a kernel does not come up:

```
========================================
  CosmosOS v3.0.62 (gen3)
  Architecture: x86-64
========================================
[KMAIN] Phase 1: CPU initialization
[KMAIN] Phase 2: Platform initialization
[KMAIN]   - RSDP found at: 0xFFFF8000000F52D0
[KMAIN]   - Initializing ACPI...
[KMAIN] Phase 3: Managed kernel initialization
[KERNEL]   - Initializing heap...
[KERNEL]   - Initializing garbage collector...
[KERNEL]   - Initializing HAL...
[KERNEL]   - Recording the firmware device tree...
[Firmware] No device tree
[KERNEL]   - Initializing interrupts...
[KERNEL]   - Initializing platform hardware...
[KERNEL]   - Publishing platform nodes...
[KERNEL]   - Recording the firmware framebuffer...
[KERNEL]   - Initializing scheduler...
[KMAIN] Phase 4: User kernel
[KernelEntry] Registering kernel
[Kernel] Enabling interrupts...
[Kernel] Starting drivers...
[Drivers] manifest: HdAudioDriver(prio 0) EhciDriver(prio 0) OhciDriver(prio 0) PcieRootPortDriver(prio 0) VirtioPciTransportDriver(prio 0) XhciDriver(prio 0) AmdDcnDriver(prio 0) IntelGraphicsDriver(prio 0) VmwareSvgaDriver(prio 0) E1000EDriver(prio 0) AhciDriver(prio 0) NvmeDriver(prio 0) I8042Driver(prio 0) PciHostDriver(prio 0) VirtioMmioTransportDriver(prio 0) Ps2KeyboardDriver(prio 0) Ps2MouseDriver(prio 0) UsbHubDriver(prio 0) UsbKeyboardDriver(prio 0) UsbMouseDriver(prio 0) UsbMassStorageDriver(prio 0) VirtioGpuDriver(prio 0) VirtioInputDriver(prio 0) VirtioNetDriver(prio 0) VirtioBlkDriver(prio 0)
[Display] primary: firmware "framebuffer" (the only display)
[Drivers] firmware published display "framebuffer" (consumed)
[Drivers] engine started, worker thread
...
[StorageManager] sata0 registered by AhciDriver (primary)
[Drivers] pci:0000:00:03.0 AhciDriver published block "sata0" (consumed)
...
[Kernel] Calling OnBoot()...
[Kernel] Calling BeforeRun()...
[Kernel] Entering main loop...
[Kernel] Calling Run()...
```

The lines that start with `[Drivers]` come from the [driver kit](drivers.md), the part of Cosmos that matches each device of the machine with a driver. A line about a device starts with the device's name, such as `pci:0000:00:03.0` for the PCI device at that address, then says what happened to it: a driver bound it (`offer XhciDriver -> bound`), or a driver published what it found there, such as a disk or a display.

For example, the two `sata0` lines appear only when a disk is attached (`cosmos run --disk disk.img`): the AHCI driver found the disk and published it, and the storage manager registered it. With the disk attached as a USB stick instead (`cosmos run --disk disk.img,usb`), the USB drivers log the same steps: the xHCI driver finds the stick, then the mass storage driver binds it and publishes its disk, `usb0`:

```
[Drivers] pci:0000:00:03.0 XhciDriver: usb 1-1: 46f4:0001 SuperSpeed, 1 interface(s)
[Drivers] pci:0000:00:03.0 XhciDriver: version 0x100, 64 slots, 8 ports, 32-byte contexts, 0 scratchpad buffers, events via message interrupt, 1 device(s)
[Drivers] pci:0000:00:03.0 offer XhciDriver -> bound
[Drivers] usb:1-1:0 UsbMassStorageDriver: usb0 (LUN 0): QEMU QEMU HARDDISK, 524288 blocks of 512 bytes
[StorageManager] usb0 registered by UsbMassStorageDriver (primary)
[Drivers] usb:1-1:0 UsbMassStorageDriver published block "usb0" (consumed)
[Drivers] usb:1-1:0 UsbMassStorageDriver: 1 unit(s), max LUN 0
[Drivers] usb:1-1:0 offer UsbMassStorageDriver -> bound
```

For interactive debugging on top of the serial log, see [Debugging with VSCode and QEMU](debugging.md).

## Summary

| Task | Call |
|---|---|
| Set up once before the main loop | `BeforeRun()` |
| Write the main loop body | `Run()` |
| Clean up after the loop ends | `AfterRun()` |
| End the main loop | `Stop()` |
| Run early setup before the console exists | `OnBoot()` |
| Bring the console up on a headless kernel | `KernelConsole.Initialize()` |
| Take over the whole lifecycle | `Start()` |
| Read the kernel command line | `Environment.GetCommandLineArgs()` |
