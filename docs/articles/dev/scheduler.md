## Overview

The scheduler is **[preemptive](sched-concepts/preemption.md)**, **[pluggable](../user/scheduler-plugging.md)**, and by default **[virtual-time fair-share](sched-concepts/virtual-time-fair-share.md)**. Every context switch happens in interrupt context: the hardware tick lands, the interrupt stub has already saved the current thread's registers on its stack, and the scheduler decides which saved stack the interrupt returns into. There is no dedicated scheduler thread, and nothing switches outside an interrupt: a thread runs until an interrupt exit switches away from it (the tick, or a device interrupt whose handler woke another thread), until it parks on a blocking primitive or yields to a queued thread, both of which raise an interrupt on its own CPU, or until it exits. Each linked term has a short background note in the [glossary](scheduler-glossary.md); pluggable links to the how-to instead.

The design splits [policy from mechanism](sched-concepts/policy-and-mechanism.md). Mechanism is fixed and shared: the thread registry, the lifecycle transitions, the timer-tick entry, the assembly that saves and restores registers, and the bridge the GC scans threads through. Policy, everything that decides *which* thread runs *when*, is a single interface, [`IScheduler`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/IScheduler.cs), that any algorithm can implement. The default implementation is [Stride](#the-stride-policy), a virtual-time fair-share scheduler; [Writing a scheduler](../user/scheduler-plugging.md) shows how to replace it.

<img src="images/diagrams/sched-mechanism-policy.svg" alt="The policy-mechanism split. Top box, mechanism, fixed: SchedulerManager for lifecycle dispatch, thread registry and tick entry; Thread and PerCpuState as extensible TCB and per-CPU state; the IRQ stubs in assembly for register save and restore; Mutex, ConditionVariable, Monitor and InterruptEvent parking and unparking through SchedulerManager; the GC stack-scan bridge walking the thread registry during collections. An arrow labeled IScheduler interface leads to the bottom box, policy, pluggable: StrideScheduler, the default virtual-time fair-share, and alternatives such as RoundRobin, MLFQ, EDF or FIFO sketched in Writing a scheduler." style="width:100%;min-width:620px;max-width:760px">

At boot, [`LibraryInitializer`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel/Internal/Runtime/CompilerHelpers/LibraryInitializer.cs) wires the whole thing up when the feature switch is on. It calls `SchedulerManager.Initialize` with the CPU count, then creates one idle thread per CPU and makes it that CPU's current thread; an idle thread is the context its CPU booted in, so it owns no separate stack. It installs a `StrideScheduler`, which starts with nothing to run because a policy is never handed an idle thread, flips `SchedulerManager.IsRunning`, and finally starts the scheduler timer with a 10 ms quantum. The idle threads come first because thread statics live on the current thread and a policy hook may run a class constructor, whose runner takes a lock keyed by a thread static. The kernel's `Main` does not run on that boot context (SMP phase 5b, [#3344](https://github.com/CosmosOS/Cosmos/issues/3344)): once every library initializer has run, the boot CPU starts a thread for it and falls into its own idle loop ([The idle threads and the main thread](#the-idle-threads-and-the-main-thread)).

Everything the scheduler does is constrained by the two consumers that see its state from the outside: the timer interrupt and the garbage collector. The interrupt can fire at any [instruction boundary](sched-concepts/instruction-boundary.md): after one machine instruction, before the next, anywhere in the stream, splitting any code sequence longer than one instruction. So every state transition runs with interrupts disabled, and the blocking primitives follow a strict [park protocol](#the-park-protocol) so a wake-up arriving mid-transition is never lost. And the [garbage collector](garbage-collector.md) walks the [thread registry](#thread-registry) during collections, so every live thread must be registered and its saved state must be exactly where the registry says it is.

The code lives in `src/Cosmos.Kernel.Core/Scheduler/`. [`SchedulerManager`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SchedulerManager.cs) is the mechanism; `Stride/` holds the default policy; the synchronization primitives and the alarm service sit in their own files next to them. The architecture-specific register save and restore lives in the native projects. The full file map is in [Source files](#source-files) at the end of this article.

---

## Thread model

This section answers what a thread physically is: the control block, the stack it runs on, the register snapshot that preserves it across preemption, the registry that makes it visible to the scheduler and the GC, and the two kinds of thread the kernel starts with, the idle threads and the main thread.

### The Thread control block

A [`SchedulerThread`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SchedulerThread.cs) is a managed class on the GC heap:

| Field | Purpose |
|-------|---------|
| `Id`, `CpuId` | Globally unique id (a bare incrementing counter) and the assigned CPU |
| `Affinity`, `IdealCpu` | The CPUs the thread may run on (a `CpuSet`, never empty) and the one the policy prefers, inside the set ([CPU affinity](sched-concepts/cpu-affinity.md)) |
| `_onCpu` | 1 while a CPU has staged a switch to the thread or is still on its stack, cleared by that CPU's interrupt stub after its stack switch; what a resume on another CPU waits on. Manager bookkeeping, not on the seam |
| `State` | One of `Created`, `Ready`, `Running`, `Blocked`, `Sleeping`, `Dead` |
| `Flags` | `IdleThread`, `Managed`; bits 8 to 15 are reserved for schedulers. `IsIdle` reads the first: a CPU's fallback thread, which no policy is handed and which must not wait |
| `StackBase`, `StackSize`, `StackPointer` | The stack allocation and the saved stack pointer (see below) |
| `InstructionPointer` | The entry point, staged into the initial context. Manager bookkeeping, not on the seam |
| `LastScheduledAt`, `WakeupTime` | Accounting kept by the manager, not on the seam; `WakeupTime` is the sleep deadline in `Stopwatch` ticks |
| `TotalRuntime` | Accumulated CPU time, charged to the current thread by the active policy |
| `AllocContext` | The thread's [TLAB](gc-concepts/tlab.md) (see [the GC article](garbage-collector.md#alloccontext-tlab)) |
| `_threadStaticStorage` | The backing store for `[ThreadStatic]` fields, handed to CoreLib by ref |
| `_exceptionDispatchState` | The exception dispatcher's state for the thread, which throws, unwinds and catches on its own stack: the head of its ExInfo chain, its guard against a throw from inside a dispatch, and the funclets running on it. `ExceptionHelper.State` reads it by ref, and the boot code uses the dispatcher's own before it is a scheduler thread (valentinbreiz/nativeaot-patcher#440) |
| `SchedulerData` | A single `object?` slot the active scheduler attaches its bookkeeping to (inherited from `SchedulerExtensible`) |

Two flags change behavior elsewhere:

- `IdleThread`: the CPU's own thread, pinned to it by its set, never moved and never evicted, in no run structure and handed to no policy hook; a thread it creates takes the kernel's default set rather than its own ([The idle threads and the main thread](#the-idle-threads-and-the-main-thread)).
- `Managed`: the entry parameter is a `GCHandle` of a `System.Threading.Thread`, and the entry trampoline calls into CoreLib's `Thread.StartThread` instead of decoding the parameter as a free `Action`.

### Per-thread stack

`SchedulerThread.InitializeStack` allocates one contiguous block, `DefaultStackSize` = 256 KiB when the creator does not specify a size (explicit requests are honored down to a 64 KiB floor; see [Creation and first run](#creation-and-first-run)). The register context of a thread that has not yet run is fabricated at the bottom (the lowest address, rounded up to 16 bytes), and the usable call stack grows downward from the top toward it:

<div style="overflow-x:auto">
<img src="images/diagrams/sched-thread-stack.svg" alt="Layout of one thread stack at creation. The fabricated ThreadContext sits at the base, at StackBase rounded up to 16 bytes, and the initial StackPointer points at it. The usable stack occupies the rest, with live frames at the top growing downward. StackBase + StackSize marks the top. There is no guard page. After the first run, each preemption saves a fresh context at the interrupted stack position instead." style="width:100%;min-width:620px;max-width:760px">
</div>

`StackPointer` always points at the current saved context, so the IRQ stub knows where to restore from and the GC knows where a parked thread's saved state begins. For a `Created` thread that is the fabricated context at the base shown above, which the first run consumes; from then on, every preemption saves a fresh context at whatever stack position the interrupt hit, and `StackPointer` follows it. Two size floors matter (issue [#433](https://github.com/valentinbreiz/nativeaot-patcher/issues/433)):

- `DefaultStackSize` must stay above 128 KiB, CoreLib's `MinExecutionStackSize`: `RuntimeHelpers.EnsureSufficientExecutionStack` compares the live stack pointer against the bounds the runtime reports, and a smaller stack makes it throw on every call.
- The boot stack is separate: the kernel asks Limine for 1 MiB, and [`BootStack`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/BootStack.cs) captures its top before any managed code runs. Code running before the scheduler starts, and an idle thread, which owns no allocation of its own, report these bounds instead. `Main` does not run there: its thread gets a stack of the same 1 MiB (`KernelMain.StackSize`), so a kernel finds under `Main` the depth it had on the boot stack.

There is no guard page: a thread that recurses past `StackBase` runs straight into whatever the allocator placed below it, and nothing detects the overflow.

### The saved context

[`ThreadContext`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/ThreadContext.X64.cs) mirrors, field for field, the frame the IRQ stub pushes when an interrupt fires. That equivalence is the core trick: preempting a thread and creating a thread produce the same structure, so resuming either is the same code path.

| | x64 (448 bytes) | ARM64 (816 bytes) |
|---|---|---|
| SIMD area | `Xmm[256]` (XMM0 to XMM15) | `Neon[512]` (Q0 to Q31) |
| General registers | R15 up to RAX (15 slots in memory order; the stub pushes RAX first) | X0 to X30 |
| Fault info | `Interrupt`, `CpuFlags`, `Cr2`, plus a `TempRcx` relay slot | `Interrupt`, `CpuFlags` (ESR_EL1), `Far` (FAR_EL1) |
| Return frame | `Rip`, `Cs`, `Rflags`, `Rsp`, `Ss` (the `iretq` frame) | `Sp`, `Elr`, `Spsr` |

(The rows follow x64's memory order; on ARM64 the return frame sits before the fault info.)

For a new thread, `ThreadContext.Initialize` fabricates the snapshot a preempted thread would have: every register zeroed except the entry argument (RDI on x64, X0 on ARM64), a zero frame pointer so stack walks terminate, the entry point in the resume slot (`Rip` / `Elr`), and an aligned initial stack pointer (on x64, top aligned to 16 then minus 8, the post-`call` state the ABI expects; on ARM64, just aligned, since AArch64 keeps SP 16-aligned at all times).

### Thread registry

`SchedulerManager` owns a flat, fixed `SchedulerThread?[256]` array (`SchedulerThread.MaxThreadCount`), allocated once at `Initialize` and exposed as `SchedulerManager.Threads`. Every live thread occupies one slot from `CreateThread` until `ExitThread` clears it; blocked and sleeping threads stay registered even though no run queue holds them.

<div style="overflow-x:auto">
<img src="images/diagrams/sched-thread-registry.svg" alt="The thread registry: SchedulerManager.s_allThreads, a flat array of 256 slots allocated once at Initialize. Slots 0 to 3 point down at thread boxes: Thr 0 (idle, Running), Thr 1 (Ready), Thr 2 (Blocked), Thr 3 (Sleeping). Slot 4 is null, free. The elided middle leads to slot 255. The GC's mark phase iterates this array directly." style="width:100%;min-width:620px;max-width:760px">
</div>

The registry exists for the GC. During a collection the mark phase iterates the array directly, with no interface dispatch (interface dispatch can allocate, and nothing may allocate mid-collection), and scans every registered thread's stack; a thread missing from the registry would keep running while the GC frees the objects its stack points to. That is why the fixed capacity fails closed: on a full registry, `RegisterThread` refuses the thread and the creation seams do not start it, so `Thread.Start` throws and `KernelThread.TryStart` returns false (issue [#444](https://github.com/valentinbreiz/nativeaot-patcher/issues/444)). Registration runs under the registry lock ([the scheduler's locks](#the-schedulers-locks)), since two creators scanning for a free slot at once would otherwise pick the same one.

### The idle threads and the main thread

Each CPU has an idle thread that nothing started: its control block describes the context that CPU booted in, on the stack the bootloader gave it. Boot makes it that CPU's current thread before the first policy is installed, and registers it so that the collector scans its stack. It ends in a halt loop, in `KernelMain.Run` on the boot CPU and in `Smp.ApMain` on an application processor.

An idle thread belongs to the mechanism, not to the policy (SMP phase 5b, [#3344](https://github.com/CosmosOS/Cosmos/issues/3344)). `SetScheduler` never hands one to `OnThreadCreate`, so it carries no record, holds no share and waits in no run structure. The mechanism runs it when its CPU has nothing else, and a thread that can go on keeps its CPU when the policy has nothing else to offer, so a thread alone on a CPU runs every tick ([The tick](#the-tick) has the rule). Before that phase the idle threads held tickets and waited in the run queues, and such a thread took turns with the halt loop, one tick each.

Nothing queues an idle thread, so nothing can wake one either, and an idle thread must not wait. `BlockThread` and `MarkSleeping` stop the kernel with a panic when they are handed one. While the scheduler runs, the only code on an idle thread outside the halt loop is the boot code between the scheduler's start and `Main`'s, `Cosmos.Kernel.System`'s library initializer among it. That code may take a free `Mutex`. The waits that never park a caller with no thread treat an idle thread the same way: the driver kit's delays spin on the clock, and `TickSource.Wait` halts between ticks ([Synchronization primitives](#synchronization-primitives)).

`Main` runs on a thread of its own. Once every library initializer has run, the C bootstrap calls the managed export `__managed__boot_main` (`MainNative.BootMain`), which calls `KernelMain.Run`. It enables the boot CPU's interrupts, since a thread only reaches a CPU through an interrupt exit. It then starts the main thread with `KernelThread.TryStart`: a 1 MiB stack, the CPU set `SchedulerManager.DefaultAffinity`, and a body that calls the entry point ILC generates (`__managed__Main`). That entry point records the command line and calls the kernel's `Main`. The boot context then falls into its halt loop and is CPU 0's idle thread from there on. On a machine with several CPUs the default set is the compute CPUs, every CPU but CPU 0, so the main thread runs beside CPU 0, where the device interrupts and the kernel's own threads are.

The main thread is a thread like any other for the scheduler: it parks on a contended mutex, sleeps and is preempted. It also moves, between the CPUs of its set when the scheduler places it, and to wherever the kernel sends it through `ThreadAffinity.Current`. Two things set it apart. It records itself as `SchedulerManager.MainThread` before it calls `Main`, and a thread it creates takes `KernelCpus.DefaultAffinity`, not the main thread's own set, so a kernel that pins `Main` to one CPU does not pin every thread it starts ([CPU affinity and load balancing](sched-concepts/cpu-affinity.md)). And it ties itself to its managed `Thread` object, which CoreLib did not start, so that `ThreadAffinity` resolves it from another thread as it resolves a thread `Thread.Start` created.

Two kernels run `Main` on the boot context instead. A kernel built without the scheduler has one flow, and `KernelMain.Run` calls the entry point itself. The other is a kernel whose main thread cannot start: there is no memory for its stack, or the scheduler cannot give it a CPU because its timer never ticks or its ticks switch nothing, which `KernelThread.TryStart` detects ([Creation and first run](#creation-and-first-run)). `Run` then masks interrupts again, clears `SchedulerManager.IsRunning` and says so on the serial log. The kernel goes on as one without a scheduler: `KernelThread.TryStart` returns false, a `Thread.Start` waits for ever on a thread that never runs, mutexes are no-ops and waits poll.

---

## Lifecycle

Every transition runs with interrupts masked: the `SchedulerManager` entry points below take `InternalCpu.DisableInterruptsScope()`, and the switch itself (`ScheduleFromInterrupt`) relies on already running in interrupt context. Each entry point notifies the active policy through the matching `IScheduler` hook; the table lists what else it does:

```mermaid
stateDiagram-v2
    [*] --> Created: InitializeStack
    Created --> Running: first pick (new-thread tail)
    Running --> Ready: preempted (OnTick says reschedule)
    Ready --> Running: ScheduleFromInterrupt picks it
    Running --> Blocked: BlockThread (Mutex, CV.Wait, InterruptEvent)
    Running --> Sleeping: MarkSleeping (Sleep, CV.WaitTimeout)
    Blocked --> Ready: ReadyThread (Release / Signal)
    Sleeping --> Ready: CheckSleepingThreads on its CPU (deadline) or ReadyThread
    Running --> Dead: ExitThread
    Dead --> [*]: registry slot cleared
```

| Entry point | State change | Policy hook | Also |
|-------------|--------------|-------------|------|
| `CreateThread` | none (`InitializeStack` already set `Created`) | `SelectCpu`, then `OnThreadCreate` | gives the thread its CPU set and its CPU, registers it in the registry |
| `ReadyThread` | `Ready`, unless the thread is still `Created`, after the hook | `SelectCpu` for a parked thread no CPU is on, then `OnThreadReady` | moves the thread to the CPU the policy chose, sets that CPU's `_needReschedule` flag and sends it the reschedule interrupt when it is another one |
| `BlockThread` | `Blocked` | `OnThreadBlocked` | sets `_needReschedule` |
| `MarkSleeping` | `Sleeping`, after computing `WakeupTime` | `OnThreadBlocked` | no halt; the caller parks itself (see [the park protocol](#the-park-protocol)) |
| `Sleep` | via `MarkSleeping` | | then `Park` |
| `Park` | none | none | sets `_needReschedule` and raises the controller's reschedule interrupt; returns once the thread runs again (see [Parking](#parking)) |
| `YieldThread` | none | none; the switch it asks for calls `OnThreadYield` | when the policy has a thread queued, sets `_needReschedule` and raises the reschedule interrupt, as `Park` does, but does not wait for the switch (see [Yielding](#yielding)) |
| `ExitThread` | `Dead` | `OnThreadExit` | runs the exit callback, returns the TLAB to the GC, clears the registry slot |

Three details are deliberate:

- A `Created` thread keeps that state even after `ReadyThread` queues it. `ScheduleFromInterrupt` uses `State == Created` to detect a first run, which needs the special exit path described below.
- `ReadyThread`, `BlockThread` and `YieldThread` set `_needReschedule` so the next interrupt exit reschedules immediately. Without it, a thread woken by a device interrupt would sit in the run queue for up to a full quantum, a thread that just blocked would spin in its halt loop for the rest of its quantum, and a yielding thread would keep the CPU until its quantum ran out.
- `WakeupTime` is stored in `Stopwatch` ticks, not nanoseconds. The tick check compares against `Stopwatch.GetTimestamp()`, and converting through nanoseconds distorted timeouts by 16x on ARM64's 62.5 MHz timer.

### Creation and first run

Kernel code creates threads through one seam: the `SystemNative_CreateThread` export in [`libSystemNative.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs), which backs CoreLib's `Interop.Sys.CreateThread` P/Invoke. So `new System.Threading.Thread(...).Start()` in kernel code flows through CoreLib into this export, which rounds the requested stack size up to a page multiple (floor 64 KiB), builds a `SchedulerThread` flagged `Managed`, points its context at the `ThreadNative.EntryPointStub` trampoline, and calls `CreateThread` plus `ReadyThread`. (`System.Threading.Thread` carries no plug: `Thread.CreateThread` runs CoreLib's unmodified body, and `Thread.Yield` reaches the runtime's `RhYield`.)

The main thread, the driver kit's threads (its worker, and a driver's `TryStartThread` thread such as the USB host controller drivers' hot-plug threads or the PCI Express root port driver's slot thread), and the collector's finalizer thread while `GarbageCollector.ThreadedFinalizer` is on, do not go through CoreLib: `Thread.Start` returns only once the new thread has run, so on a machine where nothing ever switches to it (a timer that never ticks, or a boot CPU whose APIC ID is not 0, whose ticks never schedule) it spins forever. [`KernelThread.TryStart`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/KernelThread.cs) builds the `SchedulerThread` itself, without the `Managed` flag and with a `GCHandle<Action>` as its parameter, then waits for the thread to flip a handshake word from pending to started. It waits as long as the scheduler works, and ends only on the two failures it exists for: no tick for `KernelThread.NoTickTimeoutMs` (1 s) of `Stopwatch` time, a timer that stopped, or `KernelThread.NoSwitchTicks` (10) of `SchedulerManager.TickCount` without `SchedulerManager.SwitchCount` moving, ticks that switch nothing. While ticks switch threads, the policy gives the new thread its turn however many quanta the threads it ranks first take: a woken stride thread can sit two quanta behind the global pass, so several ticks can pass before a new thread runs. Neither bound is measured against the new thread's own start, and neither is time alone: under emulation the TSC or the generic timer's counter runs on host time, so a descheduled virtual CPU sees milliseconds pass while it takes no tick. When the wait ends it flips the word to abandoned instead; the two compare-exchanges decide the race, and a thread that loses it returns without running its entry. A thread that never ran is also taken off the run queue at once with `SchedulerManager.TryReapCreated`, which takes the verdict again under the thread's queue lock: left queued, the next device interrupt would still switch to it, and its exit would park the CPU until a timer tick that such a machine never delivers.

Both seams can be refused a stack. `InitializeStack` returns false when the allocation fails, after one collection and a second attempt: the collector runs only when its own heap cannot grow, so the free pages may all be held by segments of dead objects when a stack is asked for. `Thread.Start` then throws and `KernelThread.TryStart` returns false, as for a full registry. Without the check the initial context was written at address 0.

The first run of a `Created` thread cannot end in `iretq`, because there is no interrupted frame to return into. Instead the IRQ exit path is told (via a flag staged from C#) to take the new-thread tail: it loads the entry point and the fabricated initial stack pointer from the context, re-enabling interrupts along the way, and jumps. The landing point is always `EntryPointStub`, which forwards to `SchedulerManager.InvokeCurrentThreadStart`: it decodes the parameter (CoreLib `Thread.StartThread` for `Managed` threads, a `GCHandle<Action>` otherwise), runs it inside a catch-all so a throwing thread exits with code 1 instead of taking down the kernel, and ends in `ExitThread` followed by a halt loop. After that first entry, the thread is indistinguishable from any preempted thread.

---

## Preemption

This section answers how the tick becomes a context switch: which hardware fires it, what the interrupt path saves, how the policy's decision is staged, and how the exit path consumes it.

### Timer sources

The scheduler does not own a timer; it exposes `OnTimerInterrupt` and lets the platform call it. The wiring differs per architecture:

| Architecture | Scheduler tick | Software timers ([Timers and alarms](#timers-and-alarms)) |
|--------------|----------------|------------------------------|
| x64 | LAPIC timer, vector 239, periodic, 10 ms | PIT on IRQ 0, one-shot re-armed per interrupt, 10 ms |
| ARM64 | Generic Timer, INTID 30, re-armed per interrupt, 10 ms | same interrupt, dispatched before the scheduler tick |

In both cases the handler passes the *configured* interval as `elapsedNs`, not a measured elapsed time, and computes the saved-context address itself: the managed IRQ entry receives a pointer to the general-register block, and the handler subtracts the SIMD save area (256 bytes on x64, 512 on ARM64) to recover the `ThreadContext` base. That address is what a preempted thread's `StackPointer` will hold.

Every CPU takes the tick of its own timer through the same `OnTimerInterrupt` (SMP phase 2): the handler reads the state of the CPU it runs on, counts the tick in that state's `TickCount`, and asks the policy about that CPU's current thread, under that CPU's queue lock ([the scheduler's locks](#the-schedulers-locks)), since a wake from another CPU may be queuing a thread there at the same time. CPU 0's ticks alone advance `SchedulerManager.TickCount`, the thread clock, so the timed waits and the suites' tick budgets keep the pace of one CPU whatever the machine has. Every CPU's tick walks the registry for the expired sleepers assigned to it, before it takes its own lock (SMP phase 5, [#3343](https://github.com/CosmosOS/Cosmos/issues/3343)): a timeout is found by the CPU the sleeper is assigned to, the one it went to sleep on unless a set change moved it since, and the wake goes through [placement](#placement-and-load-balancing) like any other. The walk takes no lock, so what it reads of a thread is a hint, and the wake takes its verdict again under the thread's queue lock, the lock `MarkSleeping` writes the deadline and the state under: a thread another CPU woke in between, which ran and went back to sleep on a later deadline, is left asleep. An application processor's tick writes nothing to the polled UART: the boot log of the first ticks follows CPU 0's ticks, as the thread clock and the snapshot refresh do.

### The tick

```mermaid
sequenceDiagram
    participant ASM as IRQ stub (asm)
    participant TH as Timer handler (LocalApic / GenericTimer)
    participant SM as SchedulerManager
    participant SC as IScheduler (policy)

    Note over ASM: Timer IRQ, interrupts disabled
    ASM->>ASM: push GPRs, fault info, SIMD registers (a ThreadContext at RSP)
    ASM->>TH: __managed__irq(GPR block pointer)
    TH->>SM: OnTimerInterrupt(cpuId, contextBase, intervalNs)
    SM->>SM: CheckSleepingThreads (wake this CPU's expired sleepers)
    SM->>SC: Balance(state, all), one tick in a hundred
    SM->>SC: OnTick(state, current, elapsedNs), unless current is idle or ended
    SC-->>SM: needsReschedule
    alt needsReschedule
        SM->>SM: ScheduleFromInterrupt
        SM->>SC: PickNext(state)
        SC-->>SM: next (on null, prev goes on if it can, else the idle thread)
        opt next is null, prev cannot go on, several CPUs
            SM->>SC: Balance(state, all)
            SC-->>SM: a thread to pull, or null
            SM->>SC: PickNext(state) again when one was pulled
        end
        alt next is not prev
            SM->>SM: prev.StackPointer = contextBase, demote Running to Ready
            SM->>SC: OnThreadYield(state, prev) if prev stayed Ready and is not idle
            SM->>ASM: stage new-thread flag, then target stack pointer
        end
    end
    SM-->>TH: return
    TH-->>ASM: return
    alt a switch is staged
        ASM->>ASM: switch RSP to the target context, restore registers
        alt new thread
            ASM->>ASM: load entry RIP and initial RSP, jump (no iretq)
        else
            ASM->>ASM: iretq into the resumed thread
        end
    else
        ASM->>ASM: restore registers, iretq into the same thread
    end
```

The policy never touches a register. Everything between the stub's save and restore is plain managed C# operating on `SchedulerThread` and `PerCpuState`; the handoff in each direction is one pointer. The run queue never holds a thread twice, and `Ready` means queued for every thread but an idle one, which turns `Ready` when its CPU switches away from it and waits in no structure. The switch-out bookkeeping re-queues `prev` through `OnThreadYield` (the policy's re-queue hook), demoting it to `Ready`, only if it was `Running` and is not the idle thread. A thread that blocked or went to sleep just before the tick keeps its parked state and is not re-queued, and one already `Ready` is queued already: it parked itself and a wake readied it before the switch took it off the CPU (the tick's sleeper check wakes a sleeper on the very tick that would switch it out). When the policy hands back the current thread's own entry, the thread stays on and goes back to `Running`. `ReadyThread` does nothing for a thread already `Ready` or `Running`, and `YieldThread` queues nothing itself: the switch it asks for re-queues the thread like any other `Running` `prev`. A second entry is not harmless: the thread's pass keeps rising while the stale entry keeps its place, so the queue stops being sorted, and `PickNext`, which only takes the head, never reaches whatever was queued behind that entry.

A null pick does not always mean the idle thread. When `PickNext` returns null and the thread on the CPU can go on, still `Running` on a CPU its set allows, that thread keeps the CPU and no hook is called: the quantum of a thread alone on its CPU ends with nothing to switch to. The CPU falls back on its idle thread only when the outgoing thread parked, ended or is being evicted. The tick itself handles two current threads without `OnTick`. For an idle thread it charges the time to that thread and asks for a pick every time, which finds whatever a wake queued meanwhile and otherwise lets the CPU pull work from another ([Placement and load balancing](#placement-and-load-balancing)). A thread that ended on the CPU halts there until a switch takes it off, and the policy has already let go of it, so the tick asks for a pick for it as well.

The staging itself is two writes into the running CPU's per-CPU block: the new-thread flag first (`SwitchIsNewThread`), then the target stack pointer (`SwitchTargetSp`; nonzero means switch). Every one of the 256 interrupt vectors reads that slot on exit, so any interrupt can carry out a staged switch, not just the timer. The block is found through a register that always points at the running CPU's, `IA32_GS_BASE` on x64 (`gs:[slot]`) and `TPIDR_EL1` on ARM64, so the staging a handler writes and the switch the stub carries out are the same CPU's by construction. Core owns the table of blocks (`PerCpuBlock`, a static, and the layout's home: the stubs mirror its offsets); the boot CPU installs block zero in Core's library initializer, the first managed code the boot runs, and the block also carries the CPU's index (what `GetCurrentCpuId` reads), its interrupt controller identity (the Local APIC id or the MPIDR affinity, which the MSI binder and the I/O APIC routing aim messages at), the top of its boot stack, and the address of the running thread's ExInfo chain head (see [Runtime bridge](#runtime-bridge)).

### Waking from an interrupt handler

Device interrupt handlers wake threads too: the NVMe driver's message interrupt handler signals a driver kit `DeviceEvent`, an [`InterruptEvent`](#interruptevent) underneath, whose waiter must run. The tick path alone would leave that thread queued for up to a full quantum, so wake-ups take a shortcut. `ReadyThread` (and `BlockThread` and `YieldThread`) set a per-CPU `_needReschedule` flag, and the interrupt dispatcher calls `ReschedulePendingFromIrq` when a handled hardware interrupt exits: if the flag is set and no switch is already staged for this interrupt, it runs `ScheduleFromInterrupt` right there, on the device interrupt's own exit path. The already-staged check matters: the timer handler may have staged a switch during the same interrupt, and a second `ScheduleFromInterrupt` would save this frame's stack pointer into a thread whose real context lives elsewhere.

A wake for a thread that goes to another CPU (SMP phase 3a, [#3340](https://github.com/CosmosOS/Cosmos/issues/3340)) queues it there, under that CPU's queue lock, sets that CPU's flag, and once the lock is released sends that CPU the reschedule interrupt (`IInterruptController.SendReschedule`: a fixed-delivery IPI to the target's APIC id on x64, SGI 8 routed to the target's affinity on ARM64), so its exit switches to the woken thread at once; a CPU halted in its idle loop wakes on it. The interrupt is sent after the lock, not under it, since the target's exit takes the lock first thing.

### Placement and load balancing

What bounds where a thread may go is its CPU set (SMP phase 3b, [#3341](https://github.com/CosmosOS/Cosmos/issues/3341), [CPU affinity and load balancing](sched-concepts/cpu-affinity.md)): a set change on a parked or queued thread moves it at once through `SchedulerManager.MigrateThread`, the primitive that rewrites its `CpuId` under both CPUs' queue locks and moves its bookkeeping through `OnThreadMigrate`, and a set change on a running thread is carried out by its CPU's next switch-out, which evicts a thread its CPU is excluded from and moves it on the same interrupt exit. Every resume on another CPU waits on the thread's on-CPU marker, which the previous CPU's stub clears right after its stack switch, since the handler that took the thread off ran on the thread's own stack.

Inside its set, where a thread runs is the policy's choice (SMP phase 5, [#3343](https://github.com/CosmosOS/Cosmos/issues/3343)): it places a thread when it is created and each time it wakes, and it names a thread for a CPU that has run out of work to pull. The mechanism performs every move, under both CPUs' queue locks, and a wake and a pull only take a thread no CPU is on.

At creation, `CreateThread` asks `SelectCpu` among the thread's effective set and assigns the answer before `OnThreadCreate` makes the policy's record and before the registry takes the thread. Both creation seams ready the thread right after, so this is the placement of its first start.

At the wake of a parked thread, `ReadyThread` asks `SelectCpu` first, before it takes a queue lock. When the answer is another CPU, both queue locks are taken in index order, the thread's `CpuId` is rewritten, the lock of the CPU it left is released, and the wake goes on under the destination's. A blocked or sleeping thread is in no run structure, so nothing of the policy's moves with it: `OnThreadReady` on the destination queues it.

When `PickNext` returns null and the thread on the CPU cannot go on, the CPU has nothing to run: the switch releases its queue lock, asks `Balance` for a thread to pull from another CPU and moves it when the answer still holds under both locks (`Ready`, still on the CPU the policy named, off that CPU's stack, its set allowing the puller). It then takes its lock again and, when a thread was pulled, picks once more. A thread another CPU woke onto this one in the meantime is left to its wake, whose reschedule interrupt is taken right after this exit. Every CPU's tick also asks once in `BalanceIntervalTicks` (100, a second at the 100 Hz tick), whatever it runs, for a policy that evens out queues none of which is empty.

Two things are left where they are. A thread its CPU is still on, one that marked itself parked and was woken before its CPU switched away, is queued where it is: its CPU runs on its stack, and only that CPU's switch takes it off. And a set of one CPU is answered without the hook, so the kernel's own threads, all pinned to the housekeeping CPU, wake without a call into the policy and without a second lock.

What does not move is the interrupt side. Every device line, an I/O APIC input on x64 or a GIC SPI on ARM64, and every message stays aimed at the boot CPU, the software timers' callbacks run on its tick, and the kernel's own threads (the driver kit's worker and its drivers' threads, the finalizer, the console sessions', audio, the alarm thread) carry the housekeeping set whatever the default says, since `KernelThread.TryStart` starts each of them with it; the main thread, which it starts with the default set, is the one exception. Steering a device's interrupts to another CPU is a later step on the kit's `InterruptSource`.

A thread that may move at any interrupt exit can no longer find itself in two steps. `SchedulerManager.CurrentThread` used to read the CPU's index and then that CPU's current thread; preempted between the two and pulled by an idle CPU, a thread would have read the thread its old CPU runs now, and with it another thread's statics, lock ownership and exception state. The two steps run with interrupts masked, and every caller that asks for itself, the blocking primitives and the runtime exports included, goes through that one property. `CurrentCpuState` remains for a caller that cannot move: an interrupt handler, a masked section. The exception stubs make the same lookup for the head of the thread's ExInfo chain, through the per-CPU block. On x64 it is one `gs`-relative load, which no interrupt can split; on ARM64 it is `TPIDR_EL1` and then a load, so the stubs mask interrupts across the two (`LOAD_EXINFO_HEAD` in [`ExceptionHandling.s`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Native.ARM64/CPU/ExceptionHandling.s)). What comes out is the address of the thread's own slot, which stays right wherever the thread runs next.

### Parking

A thread that blocks or sleeps gives the CPU away through `SchedulerManager.Park`, called after its state flip, once its IRQ-off scope is disposed. `Park` sets `_needReschedule` and raises the controller's reschedule interrupt on the current CPU (`IInterruptController.TryRaiseReschedule`). Its handler does nothing: the interrupt only exists for its exit, which runs `ReschedulePendingFromIrq` and switches to the next thread.

| Architecture | Reschedule interrupt |
|--------------|----------------------|
| x64 | Local APIC self-IPI, vector `0xF0` |
| ARM64 | SGI 8, through `ICC_SGI1R_EL1` on GICv3 or `GICD_SGIR` on GICv2 |

`Park` then waits until the state leaves `Blocked` or `Sleeping`, which happens once a wake readied the thread and the scheduler ran it again, or at once when the wake landed before the switch. Halting instead left the CPU idle for the rest of the tick every time a thread blocked. A thread parking before the controller can raise the interrupt still halts. An idle thread never gets here: `BlockThread` and `MarkSleeping` refuse it with a panic ([The idle threads and the main thread](#the-idle-threads-and-the-main-thread)).

A thread must not park with interrupts masked. The reschedule interrupt and the tick would both stay pending, nothing could switch away from the thread or wake it, and the CPU would spin with the timer off until something outside killed the machine. `Park` checks the flag first and panics instead, naming the member that parked (`Mutex.Acquire`, `ConditionVariable.Wait`, `InterruptEvent.WaitCore`...), so a blocking lock reached from a masked section, or from under an IRQ-safe spinlock, stops the kernel with its location rather than freezing it without a word ([#3387](https://github.com/CosmosOS/Cosmos/issues/3387): the network stack's receive path ran masked and hung on a contended CoreLib lock).

### Yielding

A thread that calls `Thread.Yield` gives the CPU away through the same interrupt. `Thread.Yield` reaches the runtime's `RhYield`, which calls `SchedulerManager.YieldThread`. When the policy has a thread queued on the CPU (its `GetRunQueueCount` is not 0), `YieldThread` sets `_needReschedule` and raises the reschedule interrupt, as `Park` does, and the interrupt's exit switches. The switch picks the replacement first and re-queues the yielding thread through `OnThreadYield` afterwards, exactly as a preemption does, so the thread is never queued while it still runs. Unlike `Park`, `YieldThread` does not wait for the switch: the interrupt lands a few instructions after the raise, usually before the call returns, and the caller resumes where it was taken once the policy gives it the CPU back. Before the interrupt controller can raise that interrupt, `YieldThread` only sets `_needReschedule`, and the next interrupt exit switches. When nothing is queued, or interrupts are masked, it returns at once and asks for nothing. This is what `SwitchToThread` does for `Thread.Yield` on Windows, which also yields only to a thread ready on the caller's processor.

Switching at once when a thread is queued, and returning at once when none is, both matter because CoreLib calls `Thread.Yield` once per spin of its spin-then-block loops: on one CPU, an idle thread pool worker spins 70 times before it parks, and `Thread.Start` spins until the new thread reports started. A yield that halted until the switch made those loops last 70 ticks, and one that only set `_needReschedule` left the thread they waited for queued until the next interrupt exit, the tick at the latest, while the loop kept the CPU. Now each spin lets the policy pick among the queued threads at once, and a spin with nothing queued costs one call.

`Thread.Yield` still reports that no other thread ran (`RhYield` returns 0), as NativeAOT does on Linux, where `sched_yield` does not say whether a switch took place. Here too nothing records it, and a policy may keep the yielding thread on the CPU: Stride never does, since `PickNext` takes the head of the queue before the yielding thread is back in it, but a `PickNext` that returns the current thread, as the [FIFO sketch](../user/scheduler-plugging.md#fifo-cooperative) does, keeps it.

Nothing in the tree switches from a call, which is why a thread that gives the CPU up, by blocking or by yielding, raises an interrupt on its own CPU. `SchedulerManager.Schedule` and `ContextSwitch.Switch` exist but have no callers, and neither can complete a synchronous switch: they only *stage* a target stack pointer, the staged switch is consumed on an interrupt exit, and a call has no interrupt-saved register frame for that exit to restore (`Schedule`'s helper does not even save the outgoing stack pointer). Switching from a call would need a save path of its own, the equivalent of the IRQ stub's entered from a call instead of an interrupt.

---

## The Stride policy

[Stride scheduling](https://web.eecs.umich.edu/~mosharaf/Readings/Stride.pdf) is proportional-share scheduling with deterministic, virtual-time bookkeeping. Each thread holds `Tickets` (default 100), its share weight. From the tickets follows a `Stride`, the constant `Stride1` (2^20) divided by tickets, and a `Pass`, the thread's virtual time. The run queue stays sorted by `Pass` and `PickNext` always pops the lowest: the thread that has consumed the least of its share runs next. As a thread runs, its `Pass` advances proportionally to runtime (`Stride * elapsed / quantum`, so exactly one stride per full 10 ms quantum), and more tickets mean a smaller stride, a slower-rising `Pass`, and more CPU.

Each CPU carries a `StrideCpuData`: the run queue (a `List<SchedulerThread>` kept sorted ascending by `Pass`), `TotalTickets` (the aggregate share, which doubles as the load metric), and `GlobalPass`, the CPU's own virtual clock, advanced at the aggregate rate (`Stride1 / TotalTickets` per quantum). While a CPU has nothing runnable, which is what a CPU on its idle thread is, `TotalTickets` is 0 and `GlobalPass` stands still: `UpdateGlobalPass` drops the idle stretch, since adding it at the next wake would carry `GlobalPass` past the thread that just woke, and the yield floor would then flatten ticket ratios into equal shares. `GlobalPass` is the reference point that wakeup placement and priority changes are computed against.

<div style="overflow-x:auto">
<img src="images/diagrams/sched-run-queue.svg" alt="One Stride run queue: StrideCpuData.RunQueue, a List of threads kept sorted ascending by Pass. Thr A with Pass 1042 sits at index 0, where PickNext pops. Thr B with Pass 1130 follows, then an elided middle, then Thr T with Pass 1320 at the tail, where Balance steals from. Each thread's StrideThreadData carries Tickets, Stride and Pass." style="width:100%;min-width:620px;max-width:760px">
</div>

What Stride does in each hook:

| Hook | Behavior |
|------|----------|
| `InitializeCpu` / `ShutdownCpu` | Create / drop the per-CPU `StrideCpuData` |
| `OnThreadCreate` | Attach `StrideThreadData` (100 tickets, `Pass = 0`); the thread is not queued yet |
| `OnThreadReady` | Place the thread (see wakeup placement below), insert sorted by `Pass`, add its tickets to `TotalTickets` |
| `OnThreadBlocked` | Save `Remain = Pass - GlobalPass`, remove from the queue, subtract tickets |
| `OnThreadExit` | Remove from the queue, subtract tickets, drop the thread's bookkeeping |
| `OnTick` | Advance the current thread's `Pass` and the CPU's `GlobalPass`; reschedule when the queue head is due, its `Pass` at or below the place the current thread would take if it yielded now, and never when nothing is queued |
| `OnThreadYield` | Clamp `Pass` up to `GlobalPass` if it fell behind, then re-insert |
| `PickNext` | Pop the head (lowest `Pass`); null on an empty queue, and the manager keeps the current thread when it can go on and runs the idle thread otherwise |
| `OnPickFailed` | Re-insert a thread the manager could not switch to |
| `SelectCpu` | Start from the CPU a woken thread is assigned to, or for any other placement from the ideal CPU, else the thread's CPU, else the set's first; then look at the ideal CPU and at every other allowed CPU in index order, moving to each one whose load (`TotalTickets`, the tickets of the threads runnable there; an idle thread holds none, so a CPU with nothing else weighs nothing) is under 80% of the best found so far. A woken thread thus stays where its data is unless another allowed CPU carries under 80% of that CPU's load |
| `Balance` | Only when this CPU is out of work, its queue empty and no thread of its own going on. Among the peers that run a thread and queue at least one, take the longest queue that holds a thread allowed to move here and name the one nearest its tail (highest `Pass`). Threads whose set excludes this CPU, threads their CPU has not left yet and threads queued for their first run do not count. A peer on its idle thread is left what it queues, a thread just woken onto it. The counts are read under no lock; the walk of a peer's queue runs under that peer's queue lock; the manager moves the thread |
| `OnThreadMigrate` | Move the tickets between CPUs and rebase `Pass` on the destination's `GlobalPass + Remain`; for a thread the switch-out evicted (still `Running`), `Remain` is its distance from the source's clock now |
| `SetPriority` / `GetPriority` | Set / read tickets; on a change, the current offset from `GlobalPass` is scaled by the stride ratio so relative position survives |

The rule in `OnTick` is what turns tickets into shares on a CPU that threads compete for. `PickNext` pops the head of the queue whatever the running thread's `Pass`, so a tick that asked for a pick every quantum would make two threads alternate, one quantum each, whatever their tickets. The running thread therefore keeps the CPU until a queued thread is due: the head's `Pass` is at or below the place the running thread would take if it yielded now, its own `Pass`, or `GlobalPass` when it lags behind, which is the floor `OnThreadYield` applies. A tie goes to the queued thread, so equal threads take turns tick by tick, and a thread with four times its neighbour's tickets runs four ticks for the neighbour's one. With nothing queued the answer is no, and the thread goes on. Until SMP phase 5b the rule also fired once a whole quantum had elapsed, which is every tick, and the alternation went unseen because the idle thread waited in every queue as a third thread.

Wakeup placement is where fairness needs judgment. A woken thread cannot keep its old `Pass`: it fell far behind `GlobalPass` while parked, and running it until it caught up would starve everyone else. `ReadyThread` calls the hook before it marks the thread `Ready`, so the hook tells a wake (`Blocked` or `Sleeping`) from a first start (`Created`, placed at `GlobalPass`), and a wake takes one of two placements:

- a **starvation cap**, `Pass = max(GlobalPass + Remain, GlobalPass - 2 * Stride1)`: `Remain` restores the fraction of its quantum the thread had left when it blocked, and the cap bounds how far behind `GlobalPass` any waker can be placed;
- an **interactive boost**, `Pass = GlobalPass - Stride / 2`, half a quantum of head start for threads classified interactive, so input-driven threads preempt batch work promptly. A thread is interactive when it stayed parked more than twice as long as it ran since its previous wake. `OnThreadBlocked` timestamps the park, `OnTick` adds the run time since the wake, both are compared in nanoseconds, and the classification is redone at every wake, so a thread that turns CPU-bound loses it. The run side is as coarse as [the tick](sched-concepts/scheduler-tick.md): a thread is charged a whole period when the tick lands on it and nothing when it parks before, so one wake can read interactive and the next not for the same behaviour; the average is right, the per-wake answer is not. A thread inherited parked at a policy swap has neither on record: its park is dated from the swap and its lifetime runtime stands in for the run, so that first wake can withhold a boost, never grant one the real measure would refuse.

Two implementation notes carry over to anyone touching this code. Queue removal runs under `DisableInterruptsScope` and scans with `ReferenceEquals` instead of `List.Remove`, because `EqualityComparer<T>.Default` needs runtime helpers the kernel does not have. And `OnTick` tolerates a thread with no Stride record, one that carries another policy's, by giving way to whatever is queued; a thread that ended on the CPU never reaches it, since the tick takes that thread off itself.

---

## Synchronization primitives

Blocking synchronization sits on top of three manager calls, `BlockThread`, `ReadyThread`, and `MarkSleeping`, so it works unchanged under any policy. The primitives are: `SpinLock` (non-blocking), `Mutex`, `ConditionVariable`, `Monitor` (their composition), and `InterruptEvent` (interrupt-to-thread completion). All of them live next to the scheduler because their correctness depends on scheduler internals, most of all on the park protocol below.

### SpinLock and the IRQ-safe scope

[`SpinLock`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SpinLock.cs) is a single-word CAS lock with two acquire forms, and choosing the right one is the whole contract. Plain `Acquire`/`Release` is only safe for locks never touched from interrupt context: on one CPU, an interrupt handler that spins on a lock its own interrupted thread holds spins forever. `AcquireIrqSafe` returns a scope that disables interrupts before taking the lock and restores them after releasing it, in that order on both ends, so an interrupt can never fire while the lock is held on this CPU. Every lock in `Mutex`, `ConditionVariable`, and `InterruptEvent` is taken exclusively through `AcquireIrqSafe`: their wait sides hold the lock with interrupts masked, so a plain-acquire holder preempted mid-section would deadlock every other spinner, and `InterruptEvent`'s signal side additionally does run from interrupt handlers.

### The scheduler's locks

Three locks keep the mechanism correct with several CPUs touching it at once (SMP phase 3a, [#3340](https://github.com/CosmosOS/Cosmos/issues/3340)). Each CPU's **queue lock** (`PerCpuState._lock`) is held around every policy hook that touches that CPU's run structure, around its current thread and around its reschedule request: the owning CPU takes it from its tick and its interrupt exits with the plain acquire, interrupts being masked there already, and a remote CPU takes it IRQ-safe to wake a thread onto that CPU or to pull one off it. The **registry lock** guards the thread registry, its counts and the exited-runtime total; `RegisterThread` runs under it, which is what makes a full registry refuse a thread instead of letting it run unregistered ([#444](https://github.com/valentinbreiz/nativeaot-patcher/issues/444)). The **heap lock** is the collector's, around every allocation slow path and the collection itself (SMP phase 4, [#3342](https://github.com/CosmosOS/Cosmos/issues/3342)). The order is queue locks in ascending CPU index, then the registry lock, then the stop, then the heap lock and the two locks the collector takes inside it; two queue locks are held at once only by a migration, of which the wake that places a parked thread on another CPU and the pull of a queued one are two ([Placement and load balancing](#placement-and-load-balancing)). The locks of the ring and the HAL, a session's, the keyboard queue's, the session manager's, the tick source's and the network table's, sit outside that order (SMP phase 4b, [#3347](https://github.com/CosmosOS/Cosmos/issues/3347)): none is taken under a scheduler lock or held across a call into the scheduler, and only the session manager's takes another of them inside it ([spinlocks and interrupt masking](sched-concepts/spinlocks-and-masking.md)). One rule governs all of them, nothing allocates while holding a spinlock, because an allocation can collect, a collection stops every other CPU, and while a CPU that spins on a spinlock with interrupts masked answers that stop from inside its spin (`CpuStop.Safepoint`), a CPU holding one of the locks the collector takes cannot answer until it releases, so a holder that collected would wait for it into the stop's panic; `CpuStop.Enter` panics on such a holder at once, naming it ([GC integration](#gc-integration)). The policy swap is the one path that must allocate while nothing else may touch a run structure, so `SetScheduler` holds no lock at all: it masks its own interrupts, claims the stop (`CpuStop.Enter`, the stop IPI on x64 vector `0xF1`, SGI 9 on ARM64), which holds every other online CPU in its stop handler or at a safepoint, swaps, asks every CPU to reschedule and releases them; a collection its allocations start enters the same stop a second time and stops nobody twice. The policy sees the lock from the other side: a hook that touches a run structure runs under its CPU's queue lock and never takes it ([spinlocks and interrupt masking](sched-concepts/spinlocks-and-masking.md)); `SchedulerManager.LockCpu` is the public scope for the callers that walk a run queue through the diagnostics hooks, and for the two hooks the mechanism calls under no lock, `SelectCpu` and `Balance`, when they walk another CPU's structure, one CPU at a time.

### The park protocol

A blocking primitive must move a thread from running to parked while a wake-up can arrive at any instruction, from the timer path or from a device interrupt. The failure mode is the lost wakeup: the waiter is readied *before* it finishes blocking, the block then lands on top, and the thread never wakes (issue [#357](https://github.com/valentinbreiz/nativeaot-patcher/issues/357), which was exactly this race in `ConditionVariable.Wait`). Every blocking path in the kernel follows the same three rules:

```mermaid
flowchart TD
    A["Take the primitive's lock with AcquireIrqSafe
    (interrupts now masked)"] --> B["Insert self into the wait queue"]
    B --> C["Release any covering lock (CV releases the mutex)"]
    C --> D["BlockThread / MarkSleeping (state flips while IRQs are still masked)"]
    D --> E["Dispose the scope (interrupts back on: a pending wake can land now)"]
    E --> F{"Still Blocked / Sleeping?"}
    F -->|yes| G["Park: raise the reschedule interrupt, run the next thread"]
    F -->|no| H["Already woken: continue"]
```

1. **One atomic section.** Queue insertion, any covering release, and the state flip happen inside a single `AcquireIrqSafe` scope. A wake cannot interleave, because the signal side needs the same lock and interrupts are masked.
2. **State-guarded park.** `Park` after the scope acts only while the thread is still parked. A wake that lands in the window between scope exit and the switch flips the state back to `Ready`, and the guard sees it; an unconditional halt would sleep through it.
3. **Membership-based results.** For timed waits, "was I signaled or did I time out" is answered by wait-queue membership, not by flags: a signal removes the thread from the queue, so after waking, still-in-queue means timeout (and the thread removes its own stale entry so a later signal cannot be spent on it).

`MarkSleeping` exists as a separate entry precisely for rule 1: `Sleep` is `MarkSleeping` plus `Park`, but `ConditionVariable.WaitTimeout` needs the state flip inside *its* lock scope, so it calls `MarkSleeping` there and `Park` afterwards.

### Mutex

[`Mutex`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/Mutex.cs) is a recursive blocking lock: an owner reference, a recursion depth, and a FIFO wait list. A contended acquire parks by the protocol above on the first failed attempt; there is no spin-then-park stage. Release at depth zero performs a **direct hand-off**: still under the lock, it dequeues the head waiter and makes it the owner before readying it, so a running thread cannot barge in and retake the mutex during the waiter's wake-up latency. The woken waiter recognizes the hand-off (it owns the mutex it never explicitly acquired) and returns.

There is one special case: without a running scheduler (the switch off, boot code before the scheduler starts, or a scheduler stopped at boot), `Acquire`/`Release` are no-ops and `TryAcquire` succeeds, so early-boot code can run through mutex-protected paths. An idle thread may take a free mutex, as boot code does between the scheduler's start and `Main`'s, and stops the kernel if it has to wait for one. Until SMP phase 5b `Main` ran on CPU 0's idle thread, and `Acquire` carried a spin path for that caller, which could not park.

### ConditionVariable and Monitor

[`ConditionVariable`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/ConditionVariable.cs) is wait/signal with mutex integration. `Wait(mutex)` inserts itself, releases the mutex, and blocks, all in one scope (rule 1; releasing the mutex outside the scope is the #357 bug), then re-acquires the mutex on wake. `WaitTimeout` parks through `MarkSleeping` with the deadline, and reports signaled-vs-timeout by membership (rule 3). `Signal` readies the FIFO head; `SignalAll` readies everyone.

Without a running scheduler there is one flow and no thread to signal, so `Wait` returns at once, as a wait that woke for no reason, and `WaitTimeout` returns false; CoreLib's loops around them check their condition and their clock again. Until SMP phase 5b this primitive carried a second wait for the idle thread, which checked the waiter list between halts: CoreLib's `Thread.Sleep` and `Thread.Join` reach it through the low-level monitor, `Main` ran on CPU 0's idle thread, and parking that thread took its tickets out of the Stride total without the wake that returns them. `Main`, on a thread of its own, parks here like any thread.

[`Monitor`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/Monitor.cs) composes one `Mutex` and one `ConditionVariable` into the classic monitor shape; its `Signal`/`SignalAll` also release the mutex, so signaling exits the monitor.

### InterruptEvent

[`InterruptEvent`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/InterruptEvent.cs) is the interrupt-to-thread completion primitive: an interrupt handler signals it, a thread waits on it. The driver kit's `DeviceEvent` wraps one: the NVMe driver in `Cosmos.Kernel.Drivers` creates one per command slot through its binding and signals it from its message interrupt handler, through `InterruptContext.Signal`, when the slot's completion lands.

Signals are **counted**, not latched: two signals wake two waiters, and signals arriving with no waiter are banked and consumed one per future wait (auto-reset). The signal side is interrupt-safe by construction: it takes the IRQ-safe lock, bumps the count, dequeues one waiter, and calls `ReadyThread`, with no allocation and no interface dispatch on the path (the waiter list is pre-sized to four, so typical waits do not allocate under the lock the interrupt handler spins on either). The `ReadyThread` sets `_needReschedule`, so the woken waiter runs on this same interrupt's exit path (see [Waking from an interrupt handler](#waking-from-an-interrupt-handler)).

The wait side follows the park protocol, with two twists. Callers with no thread to park (a kernel without the scheduler, code running before it starts, a kernel whose scheduler was stopped at boot) poll the signal count with interrupts enabled between checks and deliberately never halt: if the signaling interrupt fired just before a halt, no further interrupt might ever arrive to end it. And `Wait(maxIterations)` bounds the wait by loop passes, a hang-breaker for lost device interrupts rather than a clock.

---

## Timers and alarms

Deferred work has two tiers, split by execution context. The rule is in the API docs of both: interrupt context must not block, thread context may.

| | [`TimerManager`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Timers/TimerManager.cs) | [`AlarmManager`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Timers/AlarmManager.cs) |
|---|---|---|
| Callback runs in | interrupt context (the timer tick) | a dedicated kernel thread |
| May block, take a Mutex | no | yes |
| Resolution | the tick source's period | the scheduler tick |
| Backed by | `TimerEntry` registry on the tick source | [`AlarmSystem`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/AlarmSystem.cs): a deadline-sorted list, a `Mutex`, a `ConditionVariable` |
| Scheduled with | `Schedule(Action, TimeSpan)`, `ScheduleRecurring(Action, TimeSpan)` | the same two signatures |
| Handle | a `SoftwareTimer`, null when no tick source is registered | a `ulong` id, 0 when the scheduler is not running |
| Cancelled with | `Cancel(SoftwareTimer?)` | `Cancel(ulong)` |
| Cancel returns | true only when the timer was still pending | true only when the alarm was still pending |
| Callable from | any thread on any CPU, and `Cancel` from a timer callback: the members take the registry's interrupt-safe spinlock, which the tick releases before it runs a callback, and scheduling allocates the entry | thread context only: every member takes the alarm list's mutex and parks if it is held |
| One-shot / recurring | both (recurring period must be positive) | both (recurring period must be positive) |

The two managers take the same arguments in the same order and report cancellation the same way, so the only thing the call site chooses is the context the *callback* runs in, which is what the manager name says. What does not converge is the context each manager may be called *from*: scheduling or cancelling an alarm parks on a mutex, so doing it from a `TimerManager` callback parks inside the timer interrupt and hangs. The handle types differ too, because an alarm is owned by `AlarmSystem`, which is internal to `Cosmos.Kernel.Core`, while a software timer is a public handle the ring wraps around the tick source's registry entry.

The first tier is hardware-near: `TickSource` keeps a registry of `TimerEntry` countdowns (each `SoftwareTimer` handle wraps one) and drives them from its tick interrupt (`HandleTick`), invoking due callbacks right there in interrupt context. On x64 the PIT provides this tick, separate from the LAPIC scheduler tick; on ARM64 the single Generic Timer interrupt drives both, software timers first. `TickSource.Wait`, what `TimerManager.Wait` calls, is built on the same registry. A thread parks on an `InterruptEvent` that a one-shot entry signals, so the wake reaches whatever CPU the thread runs on and that CPU is free meanwhile. A caller with no thread to park halts between ticks until the entry has fired. The ARM64 generic timer overrides it with a halt between two reads of its counter, which each CPU's own tick ends.

The second tier is a service built entirely on the primitives above, and doubles as a reference use of them. `AlarmSystem` keeps its alarms in a list sorted by deadline, guarded by a `Mutex`; a lazily started kernel thread, one of the kernel's own (`KernelThread.TryStart`) and so on the housekeeping CPU whichever thread scheduled the first alarm, waits on a `ConditionVariable` with `WaitTimeout` clamped to the next deadline (or a 1 s heartbeat when idle), fires due alarms outside the lock inside a catch-all, and re-arms recurring alarms from *now* rather than from their nominal due time, so a late wake does not produce a catch-up burst. `Add` signals the condition variable so a new nearest deadline shortens the running wait. Because insertion and waiting share the mutex, no alarm can slip in unseen between the deadline computation and the park (rule 1 again, one level up).

---

## GC integration

The scheduler is the GC's source of truth for stack roots; the full story is in [the GC article](garbage-collector.md#mark-phase). The scheduler-side contract has three parts. The registry is the root set: the mark phase iterates `SchedulerManager.Threads` directly, a flat array walk with no interface dispatch and no allocation, every registered, non-`Dead` thread gets scanned, and a thread the registry does not hold does not exist for the GC. The triggering thread is scanned precisely: it entered `Collect` through a managed call chain, so its stack is walked frame by frame from GCInfo (see [Precise Stack Scanning](garbage-collector-gcinfo.md)), and the scheduler contributes the stack bounds. Every other thread is scanned conservatively from its saved state. For a thread that is switched out, evicted or not yet run, the GC reads the saved `ThreadContext` through `SchedulerThread.GetContext()` and treats the saved general registers as root candidates (the SIMD area and the flags are skipped), then scans every pointer-sized word from `StackPointer` to the stack top. A thread that was running on another CPU when the collection began has the frame its CPU's stop handler recorded as that context, or, when the stop found the CPU inside a masked wait, a capture of the callee-saved registers the safepoint made on the thread's stack, scanned from the capture up with no register decode ([Stopping the world](garbage-collector.md#stopping-the-world)). Precise scanning of those threads needs return-address hijacking, tracked in issue [#385](https://github.com/valentinbreiz/nativeaot-patcher/issues/385).

Conservative scanning is also why `TryMarkRoot` validates aggressively: a stack word is only a candidate if it points into the GC heap, and the `MethodTable` pointer found there must point into the kernel image or the unmanaged heap, the two places a `MethodTable` can be (see [MethodTable](garbage-collector.md#methodtable)), before it is dereferenced.

Collections run with interrupts masked on the triggering CPU and every other CPU held by the stop (`CpuStop`), so no tick, no switch, no interrupt handler and no other CPU can mutate thread state mid-scan. A CPU answers the stop from the stop interrupt, or, when its interrupts are masked, from the safepoint inside the three waits that can outlast a collection: the spin of a `SpinLock`, the claim of the stop itself and the interrupt exit's wait on the on-CPU marker. The same discipline protects the other direction: because `AllocObject` is interrupt-atomic too, and its slow path takes the heap lock, interrupt handlers (the tick itself, input drivers) may allocate on any CPU.

Placement changes how often this matters, not how it works. The threads a kernel starts from `Main` run on the compute CPUs by default, so a collection started on one of them usually finds threads running on the others and stops them where they are, where before it mostly found CPUs in their idle loop. A thread's allocation context travels with it: it belongs to the thread, not to the CPU, and a thread runs on one CPU at a time, since a resume on another CPU waits until the previous one has left the thread's stack, so the masked fast path stays lock-free wherever the thread runs next.

---

## Runtime bridge

The runtime and CoreLib see the scheduler through exports in [`Runtime/Thread.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/Thread.cs):

| Export | Behavior |
|--------|----------|
| `RhGetCurrentThreadStackBounds` | The current thread's real `[StackBase, StackBase + StackSize)`; the boot stack's bounds before the scheduler runs, for the idle thread, and when the switch is off (issue [#433](https://github.com/valentinbreiz/nativeaot-patcher/issues/433)) |
| `RhGetThreadStaticStorage` | Ref to the current thread's `[ThreadStatic]` backing store (a static spine when the switch is off) |
| `RhGetDefaultStackSize` | `SchedulerThread.DefaultStackSize`, 256 KiB |
| `RhSetThreadExitCallback` | Stores the callback `ExitThread` invokes; CoreLib uses it for managed thread cleanup |
| `RhYield` | Backs `Thread.Yield`: through `YieldThread`, raises the reschedule interrupt when the policy has a thread queued, so the policy picks the next thread at once, and returns 0; see [Yielding](#yielding) |
| `RhSpinWait` | A counted empty loop |
| `RhGetThreadEntryPointAddress`, `RhSetCurrentThreadName` | Stubs: zero, and a serial log |

Every export in the table that answers for the current thread finds it through `SchedulerManager.CurrentThread`, whose two steps run masked so that a thread moved between them does not answer for another ([Placement and load balancing](#placement-and-load-balancing)). One more export, `RhGetProcessCpuCount` in [`Runtime/Stdllib.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/Stdllib.cs), is what `Environment.ProcessorCount` reads. It answers with the number of CPUs the default CPU set names, not the number online, because those are the CPUs the thread pool's workers run on; the count honors the affinity mask on Linux and Windows for the same reason. It is counted over the CPUs the bootloader lists, so the answer is the same before and after the application processors come up: CoreLib reads it once and keeps it.

The native side of switching is [`ContextSwitchNative`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Bridge/Import/ContextSwitchNative.cs): five tiny `[SuppressGCTransition]` imports, identical on both architectures. The staging pair (`_native_set_context_switch_sp`, `_native_set_context_switch_new_thread`) and the staged-pointer getter (whose nonzero read doubles as the "switch already staged" guard) write and read the running CPU's per-CPU block; `_native_get_sp` reads the live stack pointer for the GC's scan of a running thread; and `_native_capture_regdisplay` bootstraps the GC's precise stack walk.

The exception dispatcher's native stubs (`RhpThrowEx`, `RhpCallCatchFunclet`, `RhpRethrow`) find the running thread's ExInfo chain head the same way: the block's `CurrentExInfoHead` slot holds the address of the current thread's `ExceptionDispatchState.ExInfoHead`, the switch path points it at the next thread's (`SchedulerThread.ExInfoHeadSlot`) before staging the switch, and before any thread is current it points at the boot code's dispatcher state, so a throw works from the library initializer on. One load through the per-CPU register, masked on ARM64 where the register read and the load are two instructions, replaced the managed callout the stubs used to make.

---

## Feature switch

The scheduler is gated by `CosmosEnableScheduler` in the kernel `.csproj`, surfaced as `CosmosFeatures.SchedulerEnabled` and checked at three levels:

- `SchedulerManager.IsEnabled` (internal) mirrors the switch. The creation entry points (`Initialize`, `CreateThread`, `ReadyThread`) throw when it is off; with the switch off nothing else is reachable, since no thread ever exists. On the ring the same fact is `KernelFeatures.Scheduler` and `SchedulerDiagnostics.IsSupported`.
- `SchedulerManager.IsRunning` (internal) is the runtime arm switch, read on the ring as `SchedulerDiagnostics.IsRunning`. `LibraryInitializer` flips it only after the manager, the policy, and the idle threads are fully wired, and the interrupt-side entries (`OnTimerInterrupt`, `ReschedulePendingFromIrq`) return early until it is set, so the first tick cannot race a half-built scheduler. `KernelMain.Run` clears it again when the main thread cannot start, which leaves the kernel one flow. The blocking primitives ask for their caller through `SchedulerManager.CurrentThreadIfRunning`, which is null while the switch is clear: `Mutex` is then a no-op, `InterruptEvent` polls instead of parking and `ConditionVariable` returns at once.
- `SchedulerManager.IsReady` (`IsEnabled` plus initialized state) is the guard for touching per-CPU state, and the one of the three the seam publishes. The runtime exports guard the same state through the feature check plus null propagation on the CPU state: when the scheduler is not ready, the stack bounds fall back to the boot stack.

---

## Limitations and evolution

- **The interrupts stay on CPU 0.** Threads spread over the CPUs their sets allow ([Placement and load balancing](#placement-and-load-balancing); the epic is CosmosOS/Cosmos#3336), but every device line and message is still routed to the boot CPU, with the software timers, the alarm thread and the driver kit's threads beside them. Steering a device's interrupts to another CPU is a later step on the kit's `InterruptSource`, one driver at a time.
- **Boot code must not wait.** Between the scheduler's start and `Main`'s, the ring's library initializers run on CPU 0's idle thread, which nothing can wake: a contended `Mutex`, a `Thread.Sleep` or an event wait there stops the kernel with a panic instead of parking. The driver kit's delays and `TimerManager.Wait` do not park an idle thread, so the initializers Cosmos ships are unaffected; a library that has to wait while it initializes does it from `Main` on, or on a thread.
- **A main thread that cannot start costs the whole scheduler.** When `Main`'s thread cannot start, the kernel runs without the scheduler for good: `Main` on the boot context, no service thread, and a `Thread.Start` that waits for ever. That holds on every CPU, the ones whose timers tick included.
- **`Main` can be killed.** `SchedulerDiagnostics.RequestKill` refuses an idle thread, which is what `Main` ran on until SMP phase 5b. The main thread is an ordinary one, so a kernel that passes its id ends its own main loop.
- **Balancing only pulls.** A CPU asks for work when it has none, and the periodic call is there for a policy that evens out queues; Stride's answers only for a CPU out of work and compares queue lengths read under no lock. The load its `SelectCpu` compares is a ticket count, also read under no lock, and each CPU's tick walks the whole registry for its sleepers, where a per-CPU list would do.
- **On two CPUs the main flow gets one.** The compute CPUs are every CPU but CPU 0, so on a two-CPU machine `Main` and the threads started from it all share CPU 1, as they share the only CPU on a one-CPU machine ([CPU affinity and load balancing](sched-concepts/cpu-affinity.md)). A kernel that wants both sets `KernelCpus.DefaultAffinity` to `KernelCpus.Online`.
- **A voluntary switch borrows an interrupt.** A thread that blocks, or that yields while the policy has a thread queued, raises the reschedule interrupt on its own CPU and switches on its exit ([Yielding](#yielding)), so each such switch pays for a self-interrupt and for the IRQ stub's full register save, SIMD state included, as a preemption does. Switching from a call would need a synchronous save path symmetrical to the IRQ stub's.
- **The registry caps at 256 threads.** A full registry refuses the thread: `Thread.Start` throws, as on an OS that could not create the thread, and `KernelThread.TryStart` returns false (issue [#444](https://github.com/valentinbreiz/nativeaot-patcher/issues/444)). The cap itself stays.
- **No stack protection.** No guard page, and the saved context sits in the overflow path of the thread's own frames.
- **No priority inheritance.** `Mutex` wakes FIFO and hands off directly, which is fair but [inverts priorities](sched-concepts/priority-inversion.md): a low-tickets holder is not boosted while a high-tickets thread waits. The `SetPriority` hook is the raw material for an inheritance protocol; no policy implements one.
- **Parked threads pin their referents.** The conservative scan of parked stacks is the GC-side cost of preemption at arbitrary instructions; return-address hijacking ([#385](https://github.com/valentinbreiz/nativeaot-patcher/issues/385)) is the exit.
- **The tick is nominal.** `OnTimerInterrupt` receives the configured interval, not a measurement ([the tick and the quantum](sched-concepts/scheduler-tick.md)), so time accounting drifts by whatever the hardware does between ticks.

---

## Tests

Three kernel test suites cover this article. [`Cosmos.Kernel.Tests.Threading`](https://github.com/CosmosOS/Cosmos/blob/gen3/tests/Kernels/Cosmos.Kernel.Tests.Threading/Kernel.cs) runs 104 tests on the `bare` cell and again on `bare+smp4`, a four-CPU machine (`make test KERNEL=Threading`). On four CPUs `Main` and its workers take the compute CPUs, so the locks, the thread statics, the exceptions and the thread pool below run on several CPUs at once. Two groups of cells place `Main` first. The cells whose reasoning needs one CPU keep `Main` and their workers on the CPU `Main` runs on (`OneCpuScope`): the policy cells that compare shares and read a run queue, the kill of a queued thread, the mutex hand-off probe, the cells that read one CPU's ticket total and the cell that counts the idle thread's ticks. The cells that read block 0 as the running CPU's, or pin a thread to an application processor from CPU 0, move `Main` to CPU 0. The suite covers:

- thread lifecycle and concurrency (`Thread_Start_ExecutesDelegate`, `Thread_Multiple_CanRunConcurrently`), and thread ids handed out from two creating threads at once (`Thread_Ids_UniqueAcrossConcurrentStarts`),
- exception dispatch on several threads at once (`Thread_Throw_TwoThreadsUnhandled_BothJoin`, `Thread_Throw_ConcurrentCatchRethrow_OwnExceptions`),
- the per-CPU block: its layout against the native table, the boot CPU's index, the boot stacks, none of which is `Main`'s, the application processors online with blocks, idle threads and ticks of their own on the `smp4` cell, the ExInfo chain head following the current thread and emptying after a catch and a rethrow, and `Thread.GetCurrentProcessorId` (`PerCpuBlock_*`, `Thread_GetCurrentProcessorId_IsRunningCpu`),
- the idle thread as a fallback: `Main`, alone runnable on its CPU, spins through twenty ticks and none is charged to the idle thread (`IdleThread_SoleRunnableThread_KeepsItsCpu`),
- the mechanism across CPUs on the `smp4` cell: a parked thread pinned to an application processor runs there on a wake sent from CPU 0, through an interrupt event and through a mutex hand-off, and a policy swap in each direction while a spinner runs on every other CPU (`InterruptEvent_WakesThreadOnOtherCpu`, `Mutex_CrossCpuHandoff`, `SetScheduler_SwapsWhileOtherCpusRun`),
- the reference form of `Interlocked.CompareExchange` (the runtime's `RhpCheckedLockCmpXchg`, assembly since it has to be atomic against a tick) raced from two threads (`Interlocked_ReferenceExchange_TwoThreads`),
- stack sizing, the #433 floor and the refusal of a thread whose stack cannot be allocated (`Thread_MaxStackSize_IsHonored`, `Thread_MaxStackSize_TinyRequestIsFloored`, `Thread_MaxStackSize_Unallocatable_StartThrows`, `Thread_EnsureSufficientExecutionStack_Passes`),
- thread statics (`Thread_ThreadStatics`),
- mutex contention, hand-off, and the main thread's parks, on a contended mutex and in CoreLib's waits, each leaving its CPU's ticket total as it found it (`Mutex_ThreeContenders_AllAcquire`, `Mutex_ReleaseHandsOffToParkedWaiter`, `Mutex_MainThreadContention_ParksAndKeepsTicketAccounting`, `ConditionVariable_MainThreadWait_KeepsTicketAccounting`),
- the CPU a thread gets while the main thread joins it (`ConditionVariable_MainThreadJoin_LendsTheCpu`),
- a queued thread that runs during at least 15 of 20 `Thread.Yield` calls of the main thread (`Thread_Yield_RunsAReadyThreadAtOnce`),
- spinlocks, monitors and the `lock` statement (`SpinLock_*`, `Monitor_*`, `Lock_Statement_*`),
- interrupt events (`InterruptEvent_TwoWaiters_BothWake`),
- the BCL surface above it all: delegates, `Task`, `async`/`await`, `ThreadPool`.

[`Cosmos.Kernel.Tests.Smp`](https://github.com/CosmosOS/Cosmos/blob/gen3/tests/Kernels/Cosmos.Kernel.Tests.Smp/Kernel.cs) runs 41 tests on `bare` and `bare+smp4` (`make test KERNEL=Smp`): the `CpuSet` arithmetic, what `KernelCpus` reports, `Main` on a thread of its own and on a compute CPU when there is one (`Main_RunsOnComputeCpu`), the default set and `Environment.ProcessorCount` as the count of that set, the inheritance of a thread's set from its creator and from `Main`, the housekeeping rule for the kernel's own threads, `ThreadAffinity` and `KernelThreadInfo` over a thread and their refusals (an unstarted or exited thread, a masked caller, an empty set, an ideal CPU outside the set), `Main` moving to CPU 0 and back through its own set (`ThreadAffinity_Current_Set_FromMain_Moves`), and a reader parked on the primary console and woken by a key that lands in the keyboard's queue (`PrimaryConsole_ReaderOnThread_WakesOnKeyboardKey`). On four CPUs, where `Main` moves to CPU 0 for the cells that pin a worker to a CPU by its index, come the moves themselves, the spinners and the ping-pong allocating an object per round on the CPU they run on: a thread pinned to another CPU running there (`Affinity_PinnedThread_RunsOnThatCpu`), two pinned spinners running at once (`Affinity_TwoPinnedSpinners_RunAtOnce`), a running thread moved by a set change from a third CPU (`Affinity_ChangeWhileRunning_Migrates`), a thread returning from its own set change on the new CPU (`Affinity_SetCurrent_ReturnsOnNewCpu`), a two-hundred-round ping-pong between CPU 1 and CPU 2 with a stack-local checksum and an object allocated on each side, the cell the on-CPU marker exists for (`Affinity_PingPong_KeepsStackIntact`), and a parked thread moved and woken on its new CPU (`Affinity_ParkedThread_MovesAndWakesOnNewCpu`).

Two cells share the ring's structures between CPUs, the keyboard's queue and the tick source's registry. The last eight cover placement: three spinners started from `Main` end up one per compute CPU and none on CPU 0 (`Placement_ThreadsFromMain_SpreadOverComputeCpus`), a thread woken twenty times while the compute CPUs are idle wakes on the same one every time (`Placement_WokenThread_StaysOnItsCpuWhileIdle`), a thread pinned to CPU 2 comes back from ten sleeps, which only CPU 2's tick looks for (`Sleep_OnComputeCpu_WakesOnItsOwnTick`), an idle CPU pulls one of two spinners queued on CPU 0 with nothing asked of the scheduler (`Balance_IdleCpuPullsRunnable`), three spinners allowed on two CPUs stay where they were placed across 250 ticks, since a CPU that runs a thread pulls nothing (`Balance_BusyCpu_DoesNotPull`), four spinners of a fixed amount of work finish in under three times the time one takes, where one CPU would take four (`Parallel_FourSpinnersFinishInUnderThreeTimesOneSpinnersTime`), the thread pool's work items run on more than one compute CPU and never on CPU 0 (`ThreadPool_WorkersSpreadAcrossCpus`), and after all of that every one of the kernel's own threads still carries the housekeeping set on CPU 0, an alarm's callback included (`DriverKit_ThreadsStayOnHousekeepingCpu`).

[`Cosmos.Kernel.Tests.Timer`](https://github.com/CosmosOS/Cosmos/blob/gen3/tests/Kernels/Cosmos.Kernel.Tests.Timer/Kernel.cs) runs 27 tests on x64 and 21 on ARM64 (`make test KERNEL=Timer`), covering both deferred-work tiers (`TimerManager_Schedule_*`, `AlarmSystem_*`), the BCL `System.Threading.Timer` on top of them, `Stopwatch`, `DateTime`, and the per-architecture timer hardware (PIT and LAPIC on x64).

---

## Source files

| Area | Path |
|------|------|
| Policy interface | [`src/Cosmos.Kernel.Core/Scheduler/IScheduler.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/IScheduler.cs) |
| Mechanism | [`SchedulerManager.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SchedulerManager.cs), [`SchedulerExtensible.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SchedulerExtensible.cs), [`PerCpuState.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/PerCpuState.cs) |
| Thread control block | [`SchedulerThread.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SchedulerThread.cs), [`SchedulerThreadState.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SchedulerThreadState.cs) |
| Saved context | [`ThreadContext.X64.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/ThreadContext.X64.cs), [`ThreadContext.ARM64.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/ThreadContext.ARM64.cs) |
| Stride policy | [`Stride/StrideScheduler.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/Stride/StrideScheduler.cs), [`Stride/StrideThreadData.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/Stride/StrideThreadData.cs), [`Stride/StrideCpuData.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/Stride/StrideCpuData.cs) |
| Synchronization | [`SpinLock.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SpinLock.cs), [`Mutex.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/Mutex.cs), [`ConditionVariable.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/ConditionVariable.cs), [`Monitor.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/Monitor.cs), [`InterruptEvent.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/InterruptEvent.cs) |
| Alarms | [`AlarmSystem.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/AlarmSystem.cs) |
| Software timers | [`src/Cosmos.Kernel.System/Timers/SoftwareTimer.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Timers/SoftwareTimer.cs), [`src/Cosmos.Kernel.HAL/Timers/TimerEntry.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.HAL/Timers/TimerEntry.cs), [`src/Cosmos.Kernel.HAL/Timers/TickSource.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.HAL/Timers/TickSource.cs), [`src/Cosmos.Kernel.System/Timers/TimerManager.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.System/Timers/TimerManager.cs) |
| Boot wiring | [`src/Cosmos.Kernel/Internal/Runtime/CompilerHelpers/LibraryInitializer.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel/Internal/Runtime/CompilerHelpers/LibraryInitializer.cs), [`src/Cosmos.Kernel.Core/Scheduler/KernelMain.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/KernelMain.cs), [`src/Cosmos.Kernel.Core/Bridge/Export/MainNative.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Bridge/Export/MainNative.cs) |
| Thread creation seam | [`src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs), [`src/Cosmos.Kernel.Core/Bridge/Export/ThreadNative.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Bridge/Export/ThreadNative.cs) |
| Runtime exports | [`src/Cosmos.Kernel.Core/Runtime/Thread.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/Thread.cs), [`src/Cosmos.Kernel.Core/Runtime/BootStack.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/BootStack.cs) |
| Native staging imports | [`src/Cosmos.Kernel.Core/Bridge/Import/ContextSwitchNative.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Bridge/Import/ContextSwitchNative.cs) |
| Per-CPU block | [`src/Cosmos.Kernel.Core/CPU/PerCpuBlock.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/CPU/PerCpuBlock.cs), [`src/Cosmos.Kernel.Native.X64/CPU/CpuOps.s`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Native.X64/CPU/CpuOps.s), [`src/Cosmos.Kernel.Native.ARM64/CPU/CpuOps.s`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Native.ARM64/CPU/CpuOps.s) |
| x64 IRQ stub and exit paths | [`src/Cosmos.Kernel.Native.X64/CPU/Interrupts.s`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Native.X64/CPU/Interrupts.s) |
| ARM64 IRQ stub and exit paths | [`src/Cosmos.Kernel.Native.ARM64/CPU/Interrupts.s`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Native.ARM64/CPU/Interrupts.s), [`src/Cosmos.Kernel.Native.ARM64/CPU/ContextSwitch.s`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Native.ARM64/CPU/ContextSwitch.s) |
| Timer hardware | [`src/Cosmos.Kernel.Core.X64/Cpu/LocalApic.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core.X64/Cpu/LocalApic.cs), [`src/Cosmos.Kernel.HAL.X64/PIT.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.HAL.X64/PIT.cs), [`src/Cosmos.Kernel.HAL.ARM64/GenericTimer.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.HAL.ARM64/GenericTimer.cs) |
| GC mark integration | [`src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Mark.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Mark.cs) |

---

## References

The scheduler design draws on three primary sources:

1. *Stride Scheduling: Deterministic Proportional-Share Resource Management*, Waldspurger and Weihl (MIT/LCS/TM-528). [PDF](https://web.eecs.umich.edu/~mosharaf/Readings/Stride.pdf). The virtual-time fair-share algorithm in `StrideScheduler` (pass, stride, tickets, the sorted run queue) comes from this paper.
2. *Ekiben: a pluggable scheduler API.* [arXiv:2306.15076](https://arxiv.org/pdf/2306.15076). The shape of `IScheduler` (lifecycle hooks, `PickNext`, `OnTick`, per-CPU state slot, the policy/mechanism split) is modeled on Ekiben's `EkibenScheduler` trait. `IScheduler.cs` notes this inline.
3. *Multithreading in .NET at the CLR Level: What Really Happens Under the Hood*. [codetodeploy on Medium](https://medium.com/codetodeploy/multithreading-in-net-at-the-clr-level-what-really-happens-under-the-hood-5699528b6e55). Background on how the CLR models threads; used while wiring `RhYield`, thread-static storage, and the managed thread creation seam.
