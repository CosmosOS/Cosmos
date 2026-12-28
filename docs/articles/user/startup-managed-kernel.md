# How the Managed Kernel Comes Up

This page details phase 3 of the [boot chain](startup-boot-chain.md), where the C# part of Cosmos starts. It comes after `kmain()`, the C bootstrap, has prepared the CPU and the platform, and before your kernel's code runs.

Cosmos is not one C# library: it is split into several packages stacked in layers, each one building on the ones below it. The [Kernel Project Layout](../dev/kernel-project-layout.md) page describes them.

Each package has a small piece of startup code, its *library initializer*, which the Dotnet runtime runs before any of your code. They run from the bottom layer to the top one, so each package finds what it needs already in place:

1. **Cosmos.Kernel.Core** sets up the memory, with the heap and the garbage collector, then the C# type system. Nothing can allocate before this step.
2. **The Dotnet runtime** finishes its own setup, which C# features such as exceptions and static constructors rely on.
3. **Cosmos.Kernel.HAL** prepares the machine: the interrupt controller and the timers. It also lists the places where the drivers will look for devices, such as the PCI bus. The drivers themselves start later, with your kernel ([Managed Kernel Lifecycle](startup-lifecycle.md)).
4. **Cosmos.Kernel** starts the handling of CPU exceptions and the scheduler, which shares the CPU between threads.
5. **Cosmos.Kernel.System** creates the managers your kernel works with: timers, keyboard, mouse, network, display, audio and storage. Apart from the timer manager, they start empty and fill up once the drivers start, as the keyboard, the screen or the disks are found.

The `[KERNEL]` lines of the boot log, shown in [Watching a boot](startup.md#watching-a-boot), follow these steps.

> [!NOTE]
> Most of what steps 3 to 5 start can be left out of your kernel. Each part has a feature switch, on by default: a kernel that needs no network, for example, sets `CosmosEnableNetwork` to `false` in its `.csproj`. The step is then skipped and its code is not compiled into the kernel. [Trimming and feature switches](driver-concepts/trimming.md) explains how this works.
