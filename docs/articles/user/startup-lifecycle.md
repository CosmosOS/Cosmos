# Managed Kernel Lifecycle

This page follows your kernel from the moment the [generated entry point](startup-entry-point.md) calls its `Start()` until the CPU halts.

Your kernel class derives from `Cosmos.Kernel.System.Kernel`, whose `Start()` method runs your kernel's whole life, in this order:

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

1. Turns on hardware interrupts on a kernel whose `Main()` runs on the boot stack (one built without the scheduler, or one whose scheduler was stopped at boot), where everything before this step ran with them off. With a running scheduler they are on already: `Start()` runs on the main thread, which only an interrupt could have started.
2. Starts the thread that runs finalizers, the cleanup code of the objects the garbage collector frees ([Finalization](../dev/garbage-collector.md#finalization)). This thread is on by default; set `CosmosEnableFinalizerThread` to `false` to do without it.
3. Starts the drivers: each driver your kernel carries looks for its devices, such as the disks, the keyboard, the network card or the screen, and hands them to their managers. When this step ends, the devices present at boot are ready to use, and a device plugged in later, on USB for example, is picked up as it arrives.
4. Calls `OnBoot()`. By default, it sets up the console on the screen, which is what makes `Console.WriteLine` work.
5. Stops showing the boot log on the screen: until now, the screen showed the serial log; from here on, it belongs to `Console` and the [Canvas](graphics.md). To keep the log off the screen during the boot as well, set `CosmosEnableBootConsole` to `false` in your `.csproj`.
6. Calls `BeforeRun()` once.
7. Calls `Run()` again and again, until `Stop()` is called.
8. Calls `AfterRun()` once.
9. Halts the CPU. There is no operating system to return to: a kernel never exits.

:::column-end:::
:::row-end:::
