---
source_hash: f58838b30477c5b06c74a47283e7a78e193c3df6
---
<a id="stopping-the-machine"></a>

# 停止机器

[`Start()`](startup-lifecycle.md) 的最后一步，即让 CPU 停机，是内核自然到达的终点。`Power` 则让你主动到达那里，它的三个成员的区别在于做到哪一步：

```csharp
using Cosmos.Kernel.System;

Power.Halt();      // park this CPU until an interrupt wakes it
Power.Reboot();    // restart the machine; does not return
Power.Shutdown();  // power off; does not return
```

`Halt()` 是其中唯一会返回的成员。它让 CPU 停下等待，而不是空转，因此空闲循环应当调用它，而不是 `while (true) { }`；后者会占满一个核心，并且在单 CPU 内核上会让调度器无法推进。

`Reboot()` 和 `Shutdown()` 在成功时不会返回。两者都通过平台的电源操作完成，而在固件不提供任何电源操作时，它们会退而让 CPU 永远停下等待，而不是继续执行，这就是编译器将它们视为永不返回的原因。

如果要结束主循环而不关闭机器，请在你的内核上调用 `Stop()`。此后 `Run()` 不再被调用，`AfterRun()` 运行一次，然后 CPU 停机。

没有 `this` 可供调用的静态代码，可以通过 `Kernel.Current` 访问正在运行的实例；[生成的入口点](startup-entry-point.md)会在你的内核启动之前设置它（在此之前它为 `null`，在你的内核构造函数中也是如此）：

```csharp
using Cosmos.Kernel.System;

Kernel.Current?.Stop();
```

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 让 CPU 停下等待中断 | `Power.Halt()` |
| 重启机器 | `Power.Reboot()` |
| 关闭机器电源 | `Power.Shutdown()` |
| 结束主循环 | `Stop()` |
| 从静态代码访问正在运行的内核 | `Kernel.Current` |
