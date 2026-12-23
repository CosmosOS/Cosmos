# Stopping the Machine

The last step of [`Start()`](startup-lifecycle.md), halting the CPU, is where a kernel ends up on its own. `Power` is how you get there deliberately, and the three members differ in how far they go:

```csharp
using Cosmos.Kernel.System;

Power.Halt();      // park this CPU until an interrupt wakes it
Power.Reboot();    // restart the machine; does not return
Power.Shutdown();  // power off; does not return
```

`Halt()` is the one that returns. It parks the CPU rather than spinning, so it is what an idle loop should call instead of `while (true) { }`, which burns a core and, on a single-CPU kernel, keeps the scheduler from making progress.

`Reboot()` and `Shutdown()` do not return on success. Both route through the platform's power operations, and where the firmware offers none they fall back to parking the CPU forever rather than continuing, which is why the compiler treats them as never returning.

To end the main loop without ending the machine, call `Stop()` on your kernel. `Run()` stops being called, `AfterRun()` runs once, and the CPU halts.

Static code that has no `this` to call it on reaches the running instance through `Kernel.Current`, which the [generated entry point](startup-entry-point.md) sets before your kernel starts (it is `null` until then, in your kernel's constructor included):

```csharp
using Cosmos.Kernel.System;

Kernel.Current?.Stop();
```

## Summary

| Task | Call |
|---|---|
| Park the CPU until an interrupt | `Power.Halt()` |
| Restart the machine | `Power.Reboot()` |
| Power the machine off | `Power.Shutdown()` |
| End the main loop | `Stop()` |
| Reach the running kernel from static code | `Kernel.Current` |
