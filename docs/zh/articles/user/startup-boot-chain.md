---
source_hash: 1286563722a5ccf807f882266965513b1ce27e8e
---
<a id="the-boot-chain"></a>

# 启动链

从通电到执行你的内核的第一行代码，机器会依次经过它的固件、Limine 引导加载程序，然后是内核的引导代码 `kmain()`。`kmain()` 用 C 编写，自己执行前两个阶段，然后调用由 NativeAOT 编译的 C# 代码，由它执行后两个阶段：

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
        phase4["Phase 4: User kernel<br/>Main() → Kernel.Start()"]
    end
    firmware --> limine
    limine -->|"jumps to kmain()"| phase1
    phase2 -->|"kmain() calls __managed__Startup()"| phase3
    phase3 -->|"then kmain() calls Main(argc, argv)"| phase4
```

:::column-end:::
:::column:::

开机时，首先运行的是设备的固件：无论是 PC 还是 ARM64 设备，都是 UEFI 固件。固件会在ISO镜像中找到引导加载程序，并将控制权交给它。

[Limine](https://limine-bootloader.org/) 引导加载程序加载构建流水线生成的内核 ELF，然后跳转到 `kmain()`，这是一段编译进每个内核的小型 C 引导代码。从这里开始：

- **阶段 1：CPU。** 首先启用 [SIMD](https://zh.wikipedia.org/wiki/%E5%8D%95%E6%8C%87%E4%BB%A4%E6%B5%81%E5%A4%9A%E6%95%B0%E6%8D%AE%E6%B5%81)（NativeAOT 生成的代码从第一条指令起就会使用 XMM 寄存器），并初始化串口，因此这一行之后的所有内容都会记录到日志中。
- **阶段 2：平台。** 引导代码向 Limine 请求 [ACPI RSDP](https://wiki.osdev.org/RSDP) [和高半区直接映射的](https://wiki.osdev.org/Direct_Mapping#Higher_Half_Direct_Map)偏移量，然后进行早期 ACPI 解析：[MADT](https://wiki.osdev.org/MADT)（中断控制器和 CPU 的描述所在）和 [MCFG](https://wiki.osdev.org/MCFG)（[PCIe](https://wiki.osdev.org/PCI_Express) 配置空间所在）。
- **阶段 3：托管运行时。** NativeAOT的启动路径。C# 世界正是在这里一个包接一个包地运转起来（见[托管内核如何启动](startup-managed-kernel.md)）。
- **阶段 4：用户内核。** 引导代码调用托管式的 `Main()` 函数，该函数最终会调用你的内核中的 `Start()` 函数（见[生成的入口点](startup-entry-point.md)）。

:::column-end:::
:::row-end:::
