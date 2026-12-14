---
source_hash: c04786cb3f077f66700d77daf5fca3ca626b111e
---
<a id="managed-kernel-lifecycle"></a>

# 托管内核的生命周期

本页跟随你的内核，从[生成的入口点](startup-entry-point.md)调用它的 `Start()` 开始，直到 CPU 停机为止。

你的内核类派生自 `Cosmos.Kernel.System.Kernel`，它的 `Start()` 方法按以下顺序完成你的内核的整个生命周期：

:::row:::
:::column:::

```mermaid
%%{init: {"flowchart": {"rankSpacing": 28, "nodeSpacing": 30}}}%%
flowchart TD
    entry(["Main() calls Kernel.Start()"])
    irq["1. Enable interrupts"]
    finalizer["2. Start the finalizer thread"]
    drivers["3. Start the drivers"]
    onboot["4. OnBoot()<br/>sets up the console"]
    bootlog["5. Take the boot log off the screen"]
    before["6. BeforeRun()"]
    run["7. Run()"]
    after["8. AfterRun()"]
    halt(["9. Halt the CPU"])
    entry --> irq --> finalizer --> drivers --> onboot --> bootlog --> before --> run
    run -->|"Stop() called"| after --> halt
    %% loop: run "called again"
```

:::column-end:::
:::column:::

1. 启用硬件中断。在此之前的一切都是在中断关闭的情况下运行的。
2. 启动运行终结器的线程。终结器是垃圾回收器释放对象时执行的清理代码（[终结](../dev/garbage-collector.md#finalization)）。这个线程默认开启；如果不需要它，请将 `CosmosEnableFinalizerThread` 设置为 `false`。
3. 启动驱动程序：内核携带的每个驱动程序都会查找它的设备，例如磁盘、键盘、网卡或屏幕，并把它们交给对应的管理器。这一步结束时，启动时已连接的设备都可以使用了；之后再插入的设备（例如 USB 设备）也会在插入时被接管。
4. 调用 `OnBoot()`。默认情况下，它会在屏幕上建立控制台，`Console.WriteLine` 正是因此才能工作。
5. 不再在屏幕上显示启动日志：在此之前，屏幕上显示的是串口日志；从现在起，屏幕归 `Console` 和[画布](graphics.md)所有。如果在启动过程中也不想在屏幕上显示这些日志，请在你的 `.csproj` 中将 `CosmosEnableBootConsole` 设置为 `false`。
6. 调用一次 `BeforeRun()`。
7. 反复调用 `Run()`，直到 `Stop()` 被调用。
8. 调用一次 `AfterRun()`。
9. 让 CPU 停机。没有可以返回的操作系统：内核永远不会退出。

:::column-end:::
:::row-end:::
