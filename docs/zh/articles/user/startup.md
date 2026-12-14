---
source_hash: 1d59d4a8d9a002379e03f622500271a1d04dcdcd
---
<a id="kernel-startup"></a>

# 内核启动

在本文中，我们将探讨从计算机通电到首次调用内核方法之间的过程：启动链、初始化阶段以及内核所依赖的生命周期。

如果你之前使用的是 Gen2，主要区别如下：

| | Gen2 | Gen3 |
|---|---|---|
| 编译器 | IL2CPU | .NET NativeAOT（ILC）+ Cosmos 的 IL patcher |
| 固件 | BIOS | UEFI，x64 和 ARM64 均如此 |
| 引导加载程序 | Limine | Limine |
| 入口衔接机制 | 由 IL2CPU 生成对 `Kernel.Start()` 的调用 | 由源代码生成器生成 `CosmosEntryPoint.Main()` |
| 生命周期 | `BeforeRun` / `Run` / `AfterRun` | `BeforeRun` / `Run` / `AfterRun`（未变） |

从通电到你的内核主循环的各个步骤都有专门的页面：

- [启动链](startup-boot-chain.md)介绍机器从通电到调用你的内核的 `Start()` 的过程。
- [托管内核如何启动](startup-managed-kernel.md)详细介绍这条链的第三个阶段，即 C# 运行时和 Cosmos 包启动的阶段。
- [生成的入口点](startup-entry-point.md)详细介绍第四个阶段，即 SDK 为你编写、负责启动你的内核的 `Main()` 方法。
- [托管内核的生命周期](startup-lifecycle.md)介绍你的内核的 `Start()` 所做的事情，从启用中断一直到调用你的 `BeforeRun()`、`Run()` 和 `AfterRun()`。

如需在你的内核中让 CPU 停下等待、重启或关闭机器，请参阅[停止机器](stopping.md)。

<a id="a-minimal-kernel"></a>

## 最小内核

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

- `BeforeRun()`：一次性的初始化工作（挂载[文件系统](filesystem.md)、配置[网络](network.md)、绘制启动画面）。
- `Run()`：主循环的循环体。它一返回就会被再次调用，因此它本身不需要循环；请保持它可重入。
- `Stop()`：可以在任何地方调用，用于在当前的 `Run()` 完成后退出循环。
- `AfterRun()`：循环结束后可选的清理工作。

`Run()` 中未捕获的异常会传播到循环之外，因此如果某条命令失败不应导致内核崩溃，请用 `try`/`catch` 包裹循环体。

<a id="customizing-startup"></a>

## 自定义启动过程

`OnBoot()` 在控制台存在之前运行，是进行你自己的早期初始化的合适位置。此时中断已经启用，驱动阶段也已运行，因此从这里开始，驱动程序已绑定的设备都可以使用；必须在中断关闭时运行的代码，应当放在对 `Start()` 本身的重写中：

```csharp
protected override void OnBoot()
{
    base.OnBoot();   // keep the KernelConsole setup; drop this line to boot headless

    // your early initialization here
}
```

之后需要 `Console` 输出的无头（headless）内核要自己调用 `KernelConsole.Initialize()`：这是受支持层上唯一的途径，`Console.WriteLine` 不会自行启动控制台。这个调用是幂等的，因此无论 `base.OnBoot()` 是否已经运行，调用它都是安全的；当图形被编译排除、没有发布任何显示设备，或者显示设备没有任何模式时，它返回 `false`。

如果需要完全的控制，你可以重写 `Start()` 本身并接管生命周期：[`Cosmos.Kernel.System/Kernel.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Kernel.cs) 中的默认实现很短，是一个很好的复制起点。

<a id="the-kernel-command-line"></a>

## 内核命令行

Limine 会向内核传递一条命令行，即内核项目中 `Bootloader/limine.conf` 文件的 `cmdline:` 条目。通过标准方式即可获取它：

```csharp
foreach (string arg in Environment.GetCommandLineArgs())
{
    Console.WriteLine(arg);
}
```

<a id="watching-a-boot"></a>

## 观察启动过程

[启动链](startup-boot-chain.md)的每个阶段都会把日志输出到串口（COM1），`cosmos run` 会把串口连接到你的终端；当内核无法启动时，这是首先要查看的内容：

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

以 `[Drivers]` 开头的日志来自[驱动工具包](drivers.md)，它是 Cosmos 中为机器的每个设备匹配驱动程序的部分。与某个设备有关的日志行以该设备的名称开头，例如 `pci:0000:00:03.0` 表示位于该地址的 PCI 设备，后面说明这个设备发生了什么：某个驱动程序绑定了它（`offer XhciDriver -> bound`），或者某个驱动程序发布了它在设备上找到的东西，例如磁盘或显示设备。

例如，只有在连接了磁盘时（`cosmos run --disk disk.img`），才会出现那两行 `sata0` 日志：AHCI 驱动程序找到并发布了该磁盘，存储管理器注册了它。如果把磁盘作为 U 盘连接（`cosmos run --disk disk.img,usb`），记录同样步骤的就是 USB 驱动程序：xHCI 驱动程序找到 U 盘，然后大容量存储驱动程序绑定它，并发布它的磁盘 `usb0`：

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

如需在串口日志之外进行交互式调试，请参阅[使用 VSCode 和 QEMU 调试](debugging.md)。

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 在主循环之前进行一次性初始化 | `BeforeRun()` |
| 编写主循环的循环体 | `Run()` |
| 循环结束后进行清理 | `AfterRun()` |
| 结束主循环 | `Stop()` |
| 在控制台存在之前进行早期初始化 | `OnBoot()` |
| 在无头内核上启动控制台 | `KernelConsole.Initialize()` |
| 接管整个生命周期 | `Start()` |
| 读取内核命令行 | `Environment.GetCommandLineArgs()` |
