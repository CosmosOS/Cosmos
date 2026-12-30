---
source_hash: 80879977e706d9a1e892ba517a8f186f749928e1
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
- [生成的入口点](startup-entry-point.md) 详细介绍了第四个阶段，即 SDK 为您生成的 `Main()` 方法，该方法用于启动您的内核。
- [托管内核的生命周期](startup-lifecycle.md)介绍你的内核的 `Start()` 所做的事情，从启用中断一直到调用你的 `BeforeRun()`、`Run()` 和 `AfterRun()`。

<a id="a-minimal-kernel"></a>

## 最小内核

Cosmos 内核是一个 .NET 项目。你可以用 `dotnet` 命令创建它并构建成可启动 ISO，也可以用 Cosmos 的命令行程序 `cosmos`，它会替你运行同样的 `dotnet` 命令。两种方式都从[安装](install.md)时装好的 Cosmos 模板开始，并在以内核命名的文件夹中创建内核：

| 使用 `dotnet` | 使用 `cosmos` |
|---|---|
| `dotnet new cosmos-kernel-csharp -n MyKernel` | `cosmos new MyKernel` |
| `cd MyKernel` | `cd MyKernel` |
| `dotnet publish -r linux-x64 -o output-x64` | `cosmos build -a x64` |
| `dotnet publish -r linux-arm64 -o output-arm64` | `cosmos build -a arm64` |

> [!NOTE]
> 如果想用 Visual Basic 编写内核，请参阅 [Visual Basic 内核](visual-basic.md)。

x64 的 ISO 是 `output-x64/MyKernel.iso`，ARM64 的是 `output-arm64/MyKernel.iso`。`cosmos run` 会在 QEMU 中启动它，启动 ARM64 的 ISO 时加上 `-a arm64`。不加 `-a` 时，`cosmos build` 会为你这台机器的架构构建。

内核类位于 `Kernel.cs` 中。模板生成的版本能响应几条命令。如果想从空方法开始，请用 `cosmos new MyKernel -t blank` 创建内核，或在 `dotnet new` 命令中加上 `--blank`。最小的内核只会回显你输入的内容：

```csharp
using System;
using Sys = Cosmos.Kernel.System;

namespace MyKernel;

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

> [!WARNING]
> `Run()` 中未捕获的异常会传播到循环之外，因此如果某条命令失败不应导致内核崩溃，请用 `try`/`catch` 包裹循环体。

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

> [!NOTE]
> 一个无控制台内核若后续需要 `Console` 输出，需自行调用 `KernelConsole.Initialize()`：`Console.WriteLine` 并不会自动启动控制台。该调用具有幂等性，因此无论 `base.OnBoot()` 是否已执行，调用都是安全的；当图形功能被编译掉、未发布显示器，或显示器无模式时，该方法将返回 `false`。

> [!NOTE]
> 如果需要完全的控制，你可以重写 `Start()` 本身并接管生命周期：[`Cosmos.Kernel.System/Kernel.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Kernel.cs) 中的默认实现很短，是一个很好的复制起点。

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
[Drivers] manifest: HdAudioDriver(prio 0) EhciDriver(prio 0) OhciDriver(prio 0) PcieRootPortDriver(prio 0) VirtioPciTransportDriver(prio 0) XhciDriver(prio 0) AmdDcnDriver(prio 0) IntelGraphicsDriver(prio 0) VmwareSvgaDriver(prio 0) E1000EDriver(prio 0) Rtl8168Driver(prio 0) AhciDriver(prio 0) NvmeDriver(prio 0) I8042Driver(prio 0) PciHostDriver(prio 0) VirtioMmioTransportDriver(prio 0) Ps2KeyboardDriver(prio 0) Ps2MouseDriver(prio 0) UsbHubDriver(prio 0) UsbKeyboardDriver(prio 0) UsbMouseDriver(prio 0) UsbMassStorageDriver(prio 0) VirtioGpuDriver(prio 0) VirtioInputDriver(prio 0) VirtioNetDriver(prio 0) VirtioBlkDriver(prio 0)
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
