# The Boot Chain

From power-on to the first line of your kernel, the machine goes through its firmware, the Limine bootloader, then `kmain()`, the kernel's bootstrap. `kmain()` is written in C and runs the first two phases itself, then it calls the C# code that NativeAOT compiled, which runs the last two:

:::row:::
:::column:::

```mermaid
flowchart TD
    firmware["UEFI firmware"]
    limine["Limine<br/>loads kernel.elf, maps it in the higher half,<br/>sets up the framebuffer"]
    subgraph native["Native C code: kmain() in Cosmos.Kernel/Bootstrap/kmain.c"]
        direction TB
        phase1["Phase 1: CPU<br/>enable SIMD, initialize the serial port"]
        phase2["Phase 2: Platform<br/>RSDP + HHDM from Limine, early ACPI parse (MADT, MCFG)"]
        phase1 --> phase2
    end
    subgraph managed["C# code, compiled by NativeAOT"]
        direction TB
        phase3["Phase 3: Managed runtime<br/>heap, GC, type system, library initializers"]
        phase4["Phase 4: User kernel<br/>the main thread starts, Main() → Kernel.Start()"]
    end
    firmware --> limine
    limine -->|"jumps to kmain()"| phase1
    phase2 -->|"kmain() calls __managed__Startup()"| phase3
    phase3 -->|"then kmain() calls the managed boot code,<br/>which starts the thread Main(argc, argv) runs on"| phase4
```

:::column-end:::
:::column:::

When the power is turned on, the machine's firmware runs first: the UEFI, on a PC as on an ARM64 machine. The firmware locates the boot loader on the ISO and hands control over to it.

The [Limine](https://limine-bootloader.org/) bootloader loads the kernel ELF produced by the build pipeline, and jumps to `kmain()`, a small C bootstrap compiled into every kernel. From there:

- **Phase 1: CPU.** [SIMD](https://en.wikipedia.org/wiki/Single_instruction,_multiple_data) is enabled first (NativeAOT-generated code uses XMM registers from the very first instruction) and the serial port is initialized, so everything after this line is logged.
- **Phase 2: Platform.** The bootstrap asks Limine for the [ACPI RSDP](https://wiki.osdev.org/RSDP) and the [higher-half direct-map](https://wiki.osdev.org/Direct_Mapping#Higher_Half_Direct_Map) offset, then does an early ACPI parse: the [MADT](https://wiki.osdev.org/MADT) (where the interrupt controllers and CPUs are) and the [MCFG](https://wiki.osdev.org/MCFG) (where [PCIe](https://wiki.osdev.org/PCI_Express) configuration space lives).
- **Phase 3: Managed runtime.** The NativeAOT startup path. This is where the C# world comes alive, one Dotnet package at a time (see [How the Managed Kernel Comes Up](startup-managed-kernel.md)).
- **Phase 4: User Kernel.** The boot code starts the thread the managed `Main()` function runs on, which leads to the `Start()` function in your kernel (see [The Generated Entry Point](startup-entry-point.md)).

:::column-end:::
:::row-end:::
