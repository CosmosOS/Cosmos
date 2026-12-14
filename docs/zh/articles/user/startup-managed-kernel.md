---
source_hash: b2a75e6e44588de0b6e2e3ca99088a7fc1829ba8
---
<a id="how-the-managed-kernel-comes-up"></a>

# 托管内核如何启动

本页详细介绍[启动链](startup.md#the-boot-chain)的阶段 3。它在 C 引导代码 `kmain()` 设置好 CPU 和平台之后、调用你的内核代码之前运行。

Cosmos 不是单一的库，而是拆分为多个分层的包，从运行时核心（`Cosmos.Kernel.Core`）一直到内核所使用的服务（`Cosmos.Kernel.System`）。每一层只依赖它下面的层。[内核项目结构](../dev/kernel-project-layout.md)页面介绍了这些包及其依赖关系。

每个 Cosmos 包都会提供一个*库初始化器*（library initializer），Dotnet运行时会在你的任何代码之前执行它。SDK 将它们分三个阶段排序：先是堆，然后是运行时自身的初始化器，最后是内核库，每个库都排在它所引用的包之后。

1. **Cosmos.Kernel.Core**：从 Limine 内存映射中划出堆，初始化垃圾回收器，然后注册类型系统（静态字段、立即执行的静态构造函数、模块初始化器）。在这一步之前，没有任何代码进行分配。
2. **运行时自身的初始化器**（`System.Private.CoreLib` 及其配套库）：预分配的 `OutOfMemoryException`、类构造函数运行器、类型加载器和反射回调、栈跟踪元数据。类构造函数运行器在这里创建，因此类型带有惰性静态构造函数的静态字段从这一步起才能读取，在此之前不行。
3. **Cosmos.Kernel.HAL**：平台 HAL；引导加载程序交出的设备树（如果有）会被记录下来（`[Firmware] Device tree at 0x..., N bytes`，在 q35 上以及以 ACPI 方式启动 virt 机器时则为 `[Firmware] No device tree`）；中断控制器、平台硬件（APIC/GIC、定时器），然后是机器的根平台节点，在 `InitializeHardware` 之后立即被发布到驱动工具包中（在 x64 上是 8042 键盘控制器 `platform:i8042@60`，然后是 PCI 主机 `platform:pci@cf8`；在 ARM64 上是来自 MCFG 或设备树的 ECAM 主机，以及每个已占用插槽对应的一个 `platform:virtio_mmio@...` 节点，这些节点来自设备树或 virt 机器的窗口，视开关的设置而定），它们在那里等待驱动阶段。8042、AHCI、NVMe 以及 USB 主机控制器（xHCI、EHCI、OHCI）不在这里启动：它们的驱动程序位于驱动工具包中，并在驱动阶段绑定它们。最后，只要启用了图形，无论是否启用中断，Limine 交出的帧缓冲区都会被记录下来（`[KERNEL]   - Recording the firmware framebuffer...`），供驱动阶段将其作为固件显示设备发布。
4. **Cosmos.Kernel**：CPU 异常处理程序和调度器（每个 CPU 一个空闲线程，以 10 ms 的时间片进行抢占）。
5. **Cosmos.Kernel.System**：服务管理器 `TimerManager`、`KeyboardManager`、`MouseManager`、`NetworkManager`、`DisplayManager`、`StorageManager`。`KeyboardManager`、`MouseManager`、`NetworkManager`、`DisplayManager` 和 `StorageManager` 都在这里、在驱动阶段之前安装各自的驱动工具包消费者，这样工具包驱动程序发布的键盘、指针、接口、显示设备或磁盘都会到达对应的管理器，驱动阶段最先发布的固件显示设备也是如此；这里不注册任何平台网络设备，工具包驱动程序发布的第一个接口会成为主接口。这里同样不注册任何平台键盘或鼠标：PS/2 设备与其他所有输入设备一样，在驱动阶段通过消费者到达。存储管理器的磁盘全部在驱动阶段通过它的消费者到达。

第 3 到 5 步中的每一步都受一个功能开关控制（`CosmosEnableInterrupts`、`CosmosEnablePCI`、`CosmosEnableTimer`、`CosmosEnableKeyboard`、`CosmosEnableMouse`、`CosmosEnableNetwork`、`CosmosEnableStorage`、`CosmosEnableGraphics`、`CosmosEnableScheduler`，默认均为 `true`；以及 `CosmosEnableUsb`，只要键盘、鼠标或存储开关中有一个开启，它默认就开启）。在你的 `.csproj` 中把其中一个设为 `false`，对应的子系统就会在这里被跳过，并从内核中被编译排除。
