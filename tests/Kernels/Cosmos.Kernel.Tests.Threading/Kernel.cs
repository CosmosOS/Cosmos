using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.Core.Scheduler.Stride;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Sessions;
using Cosmos.Kernel.System.Timers;
using Cosmos.TestRunner.Framework;
using Sys = Cosmos.Kernel.System;
using BootStack = Cosmos.Kernel.Core.Runtime.BootStack;
using Monitor = System.Threading.Monitor;
using SysThread = System.Threading.Thread;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.Threading;

public class Kernel : Sys.Kernel
{
    /// <summary>Total number of tests announced to the test runner for this suite.</summary>
    private const int ExpectedTestCount = 104;

    /// <summary>Size of one per-CPU block, as <c>PerCpuBlock</c> lays it out and the native stubs assume.</summary>
    private const int PerCpuBlockNativeSize = 128;
    /// <summary>Slot offsets the native stubs use (<c>CpuOps.s</c>, <c>Interrupts.s</c>, <c>ExceptionHandling.s</c>); the managed layout must agree with them.</summary>
    private const int PerCpuSelfOffset = 0x00;
    private const int PerCpuCpuIndexOffset = 0x08;
    private const int PerCpuHardwareIdOffset = 0x10;
    private const int PerCpuSwitchTargetSpOffset = 0x18;
    private const int PerCpuSwitchIsNewThreadOffset = 0x20;
    private const int PerCpuTempIsNewThreadOffset = 0x28;
    private const int PerCpuLastErrorCodeOffset = 0x30;
    private const int PerCpuCurrentExInfoHeadOffset = 0x38;
    private const int PerCpuBootStackTopOffset = 0x40;
    private const int PerCpuOnlineOffset = 0x48;
    private const int PerCpuStoppedOffset = 0x50;
    private const int PerCpuGicRedistributorBaseOffset = 0x58;
    private const int PerCpuSwitchPrevOnCpuOffset = 0x60;
    private const int PerCpuCollectorLockDepthOffset = 0x68;

    /// <summary>Lock/unlock increment iterations each worker thread performs in the lock and spinlock contention tests.</summary>
    private const int LockIterationsPerThread = 100;
    /// <summary>Expected final counter value after two workers each complete LockIterationsPerThread increments.</summary>
    private const int ExpectedTotalIncrements = 200;
    /// <summary>Increment iterations each worker performs in the multiple-threads test.</summary>
    private const int WorkerIterationCount = 5;
    /// <summary>Number of contender threads racing for the mutex in the three-contenders test.</summary>
    private const int ContenderCount = 3;

    /// <summary>Initial wait (ms) for a freshly started thread to be scheduled and run.</summary>
    private const int ThreadStartupWaitMs = 1000;
    /// <summary>Initial wait (ms) for both worker threads of the multiple-threads test to complete.</summary>
    private const int ThreadsCompletionWaitMs = 3000;
    /// <summary>Initial wait (ms) for the lock/spinlock contention workers to finish their iterations.</summary>
    private const int LockTestInitialWaitMs = 5000;
    /// <summary>Extra per-retry wait (ms) when a test result is not yet visible after the initial wait.</summary>
    private const int RetryWaitMs = 500;
    /// <summary>Maximum number of extra RetryWaitMs waits before giving up on a counter reaching its target.</summary>
    private const int MaxExtraWaitRetries = 10;
    /// <summary>Per-check delay (ms) while polling for the thread-execution flag.</summary>
    private const int ThreadPollWaitMs = 200;
    /// <summary>Maximum number of ThreadPollWaitMs checks for the thread-execution flag.</summary>
    private const int ThreadExecPollRetries = 5;

    /// <summary>Poll interval while waiting for the kill victim to report itself started.</summary>
    private const int KillVictimPollWaitMs = 50;

    /// <summary>Polls before giving up on the kill victim starting.</summary>
    private const int KillVictimPollRetries = 100;

    /// <summary>How long a Join on a killed thread may take before the test calls it a hang.</summary>
    private const int KillJoinTimeoutMs = 2000;

    /// <summary>Rounds of two threads throwing unhandled exceptions in the per-thread dispatch test (the scenario of valentinbreiz/nativeaot-patcher#440).</summary>
    private const int UncaughtThrowRounds = 5;

    /// <summary>Threads throwing, catching and rethrowing at once in the concurrent catch test.</summary>
    private const int ThrowWorkerCount = 4;

    /// <summary>Throws each worker of the concurrent catch test makes.</summary>
    private const int ThrowsPerWorker = 300;

    /// <summary>How long a Join on a throwing thread may take before the test calls it a hang.</summary>
    private const int ThrowJoinTimeoutMs = 30_000;

    /// <summary>Scheduler ticks the reference compare-exchange race runs for: a tick has to land inside an exchange for the race to exist, so the cell counts ticks, not claims.</summary>
    private const uint ExchangeRunTicks = 300;

    /// <summary>Workers racing on the reference compare-exchange.</summary>
    private const int ExchangeWorkerCount = 2;

    /// <summary>Threads started in a burst by each worker of the thread-id uniqueness test.</summary>
    private const int IdBurstThreadsPerWorker = 24;

    /// <summary>Workers starting threads in the thread-id uniqueness test.</summary>
    private const int IdBurstWorkerCount = 2;

    /// <summary>A CPU id past any plausible registered count, used to hand the interrupt path state it cannot use.</summary>
    private const uint UnregisteredCpuId = 4096;

    /// <summary>CPUs the smp4 cell's machine has: what the bootloader lists and the kernel starts there.</summary>
    private const uint Smp4CpuCount = 4;
    /// <summary>Ticks of CPU 0 the application processor tick cell waits across, at the 10 ms quantum: 300 ms, thirty of each CPU's own ticks.</summary>
    private const uint ApTickWindowTicks = 30;
    /// <summary>Polls of FlagPollIntervalMs the application processor tick cell makes for CPU 0's window to pass before it calls the clock stalled.</summary>
    private const int ApTickWindowPolls = 40;
    /// <summary>The CPU the cross-CPU cells move their worker to: the first application processor.</summary>
    private const uint CrossCpuTarget = 1;
    /// <summary>Window (ms) the policy-swap cell samples each spinner's counter across, on either side of a swap.</summary>
    private const int SwapSampleWindowMs = 200;

    /// <summary>Turns each side of the Thread.Yield ping-pong takes.</summary>
    private const int PingPongRounds = 20;
    /// <summary>Scheduler ticks one side of the ping-pong waits for its turn before it calls the exchange stalled.</summary>
    private const uint PingPongTurnTicks = 100;
    /// <summary>Calls to Thread.Yield the main thread makes beside a spinning worker.</summary>
    private const int YieldProbes = 20;

    /// <summary>Polling interval (ms) while waiting on scheduler-test flags (worker holding, parked, woke, ...).</summary>
    private const int FlagPollIntervalMs = 50;
    /// <summary>Maximum number of FlagPollIntervalMs polls while waiting on a scheduler-test flag.</summary>
    private const int FlagPollRetries = 100;
    /// <summary>Maximum number of FlagPollIntervalMs polls while waiting for all mutex contenders to acquire.</summary>
    private const int ContenderPollRetries = 200;
    /// <summary>Grace wait (ms) letting worker-thread exit paths finish inside the current test cell.</summary>
    private const int ExitGraceWaitMs = 200;
    /// <summary>Hold time (ms) the contention worker keeps the mutex the main thread is parked on, spanning several scheduler ticks.</summary>
    private const int MainMutexHoldMs = 300;
    /// <summary>Rounds of Thread.Sleep the main thread makes in the condition-variable ticket test.</summary>
    private const int MainSleepRounds = 3;
    /// <summary>Length (ms) of each Thread.Sleep the main thread makes in the condition-variable ticket test.</summary>
    private const int MainSleepMs = 50;
    /// <summary>Scheduler ticks the main thread runs for after its waits in the condition-variable ticket test, so that Stride's clock has run time to count.</summary>
    private const uint MainSpinTicks = 3;
    /// <summary>Ticks of its own CPU the main thread spins through, alone runnable there, in the sole-runnable cell.</summary>
    private const uint SoleRunnableTicks = 20;
    /// <summary>Sleep (ms) of the worker whose wake Stride must classify interactive: far longer than the few ticks it can have run.</summary>
    private const int WakeClassifySleepMs = 200;
    /// <summary>Quanta of run charged through OnTick to the synthetic Stride thread before its second park, so that park, microseconds long, reads as a short one.</summary>
    private const int WakeClassifyRunQuanta = 100;
    /// <summary>Hold time (ms) each contender keeps the mutex so the others pile up in _waitingThreads.</summary>
    private const int MutexContenderHoldMs = 100;
    /// <summary>Wait (ms) giving the hand-off contender a few quanta to park in _waitingThreads.</summary>
    private const int ContenderParkWaitMs = 150;

    /// <summary>Polling interval (ms) while waiting for a ThreadPool/Task/async result to complete.</summary>
    private const int TaskPollIntervalMs = 100;
    /// <summary>Maximum number of TaskPollIntervalMs polls for a ThreadPool/Task/async result.</summary>
    private const int TaskPollRetries = 30;
    /// <summary>Wait (ms) for the second thread of the thread-statics test to finish.</summary>
    private const int ThreadStaticsWaitMs = 100;
    /// <summary>Delay (ms) between increments in each multiple-threads worker iteration.</summary>
    private const int WorkerStepDelayMs = 50;

    /// <summary>Duration (ms) of each CPU-share measurement window in the scheduling-policy tests.</summary>
    private const int PolicyMeasureMs = 1500;
    /// <summary>Interval (ms) between the spinner-progress samples of the quantum-preemption test.</summary>
    private const int PreemptSampleIntervalMs = 100;
    /// <summary>Iteration mask deciding how often a measured spinner re-checks its stop flag.</summary>
    private const ulong SpinStopCheckMask = 0xFFF;
    /// <summary>Stride tickets given to the favored spinner of the proportional-share tests.</summary>
    private const long HighTickets = 400;
    /// <summary>Stride tickets given to the other spinner (the Stride default).</summary>
    private const long LowTickets = 100;
    // The two policies are separated by one ratio, applied from both sides:
    // the 4x-ticket spinner must clear it under Stride, and neither spinner may
    // reach it under Round-Robin. 3/2 sits in the gap with margin on both
    // arches: measured A/B was 1.92 (arm64 TCG) to 2.20 (x64) under Stride,
    // and 0.88 to 1.13 under Round-Robin whatever priority was requested.
    // Stride's ideal is 4x; the OnThreadYield pass floor erodes it to ~2x.
    /// <summary>Numerator of the share ratio separating the two policies.</summary>
    private const ulong PolicySkewNumerator = 3;
    /// <summary>Denominator of the share ratio separating the two policies.</summary>
    private const ulong PolicySkewDenominator = 2;
    /// <summary>Number of probe threads in the Round-Robin FIFO-order test.</summary>
    private const int FifoWorkerCount = 3;
    /// <summary>Run-queue index far beyond any population this suite creates; must read as null.</summary>
    private const int OutOfRangeQueueIndex = 200;

    /// <summary>Barge-probe result: the releaser's TryAcquire outcome has not been recorded yet.</summary>
    private const int BargeResultPending = -1;
    /// <summary>Barge-probe result: the releaser's immediate TryAcquire failed (ownership was handed off).</summary>
    private const int BargeResultNoBarge = 0;
    /// <summary>Barge-probe result: the releaser's immediate TryAcquire re-took the mutex (barged in).</summary>
    private const int BargeResultBarged = 1;

    // Shared state for thread tests
    private static volatile bool s_threadExecuted;
    private static volatile int s_sharedCounter;
    private static volatile int s_thread1Counter;
    private static volatile int s_thread2Counter;
    private static int s_throwWorkersDone;
    private static int s_throwFinallyRuns;
    private static int s_throwMismatches;
    private static Cosmos.Kernel.Core.Scheduler.SpinLock s_testLock;

    // Shared state for the reference compare-exchange race
    private static object? s_exchangeSlot;
    private static int s_exchangeDoubleWins;
    private static int s_exchangeWins;
    private static int s_exchangeWorkersDone;

    // Shared state for the thread-id uniqueness test
    private static readonly uint[] s_burstThreadIds = new uint[IdBurstWorkerCount * IdBurstThreadsPerWorker];
    private static int s_burstThreadsStarted;
    private static int s_burstWorkersDone;

    // Shared state for Monitor/lock tests
    private static readonly object s_lockObj = new object();
    private static volatile int s_lockCounter;

    // Custom delegate types for delegate tests
    private delegate void VoidDelegate();
    private delegate int BinaryIntDelegate(int a, int b);

    protected override void BeforeRun()
    {
        Serial.WriteString("[Threading] BeforeRun() reached!\n");
        Serial.WriteString("[Threading] Starting tests...\n");

        TR.Start("Threading Tests", expectedTests: ExpectedTestCount);

        // The smp4 cell boots the machine with four CPUs; the application
        // processor cells read the blocks of the three the kernel started.
        bool smp = TR.ProfileContains("smp4");
        const string OneCpuCell = "one CPU on this cell";

        // SpinLock tests
        TR.Run("SpinLock_InitialState_IsUnlocked", TestSpinLockInitialState);
        TR.Run("SpinLock_Acquire_SetsLockedState", TestSpinLockAcquire);
        TR.Run("SpinLock_Release_ClearsLockedState", TestSpinLockRelease);
        TR.Run("SpinLock_TryAcquire_SucceedsOnUnlocked", TestSpinLockTryAcquireSuccess);
        TR.Run("SpinLock_TryAcquire_FailsOnLocked", TestSpinLockTryAcquireFail);

        // Monitor/lock tests
        TR.Run("Monitor_Enter_Exit_BasicLocking", TestMonitorEnterExitBasic);
        TR.Run("Monitor_Enter_Reentrant_SameThread", TestMonitorReentrant);
        TR.Run("Monitor_Enter_RefBool_SetsLockTaken", TestMonitorEnterRefBool);
        TR.Run("Monitor_TryEnter_Succeeds", TestMonitorTryEnter);
        TR.Run("Lock_Statement_BasicExecution", TestLockStatementBasic);
        TR.Run("Lock_Statement_ProtectsSharedData", TestLockProtectsSharedData);
        TR.Run("Lock_Statement_Reentrant", TestLockReentrant);
        TR.Run("Monitor_Exit_WithoutEnter_DoesNotCrash", TestMonitorExitWithoutEnter);

        // Thread tests
        TR.Run("Thread_Start_ExecutesDelegate", TestThreadExecution);
        TR.Run("Thread_Multiple_CanRunConcurrently", TestMultipleThreads);
        TR.Run("Thread_Throw_TwoThreadsUnhandled_BothJoin", TestUnhandledThrowsOnTwoThreads);
        TR.Run("Thread_Throw_ConcurrentCatchRethrow_OwnExceptions", TestConcurrentCatchAndRethrow);
        TR.Run("Interlocked_ReferenceExchange_TwoThreads", TestInterlockedReferenceExchangeTwoThreads);
        TR.Run("Thread_Ids_UniqueAcrossConcurrentStarts", TestThreadIdsUniqueAcrossConcurrentStarts);
        TR.Run("SpinLock_ProtectsSharedData_AcrossThreads", TestSpinLockWithThreads);
        TR.Run("Thread_ThreadStatics", TestThreadStatics);
        TR.Run("Thread_EnsureSufficientExecutionStack_Passes", TestEnsureSufficientStackInThread);
        TR.Run("Thread_RecordToString_Works", TestRecordToStringInThread);
        TR.Run("MainThread_RecordToString_Works", TestRecordToStringOnMainThread);
        TR.Run("Thread_MaxStackSize_IsHonored", TestThreadMaxStackSizeHonored);
        TR.Run("Thread_MaxStackSize_TinyRequestIsFloored", TestThreadTinyStackSizeFloored);
        TR.Run("Thread_MaxStackSize_Unallocatable_StartThrows", TestThreadUnallocatableStackIsRefused);
        TR.Run("Thread_Kill_Queued_StopsManagedSide", TestKillQueuedThreadStopsManagedSide);
        TR.Run("ScheduleFromInterrupt_UnregisteredCpu_IsNoOp", TestScheduleFromInterruptIgnoresUnregisteredCpu);

        // The per-CPU block (CosmosOS/Cosmos#3338, SMP phase 1): the running CPU finds its
        // identity, its boot stack and the running thread's exception chain through it
        TR.Run("PerCpuBlock_Layout_MatchesNativeTable", TestPerCpuBlockLayoutMatchesNative);
        // Main runs on a thread of its own, on the compute CPUs (CosmosOS/Cosmos#3344, SMP
        // phase 5b). The cells down to the policy swap read block 0 as the running CPU's,
        // find every application processor on its idle thread and pin a thread to one of
        // them from CPU 0, so Main moves to CPU 0 for them. On one CPU it is there already.
        Sys.Threading.CpuSet mainSet = Sys.Threading.ThreadAffinity.Current;
        Sys.Threading.ThreadAffinity.Current = Sys.Threading.KernelCpus.Housekeeping;
        TR.Run("PerCpuBlock_BootCpu_IsIndexZeroAndOnline", TestPerCpuBlockBootCpuIsIndexZero);
        TR.RunIf(smp, "PerCpuBlock_ApplicationProcessors_OnlineWithOwnBlocks", TestPerCpuBlockApplicationProcessorsOnline, OneCpuCell);
        TR.RunIf(smp, "PerCpuBlock_ApplicationProcessors_TickOnTheirOwn", TestPerCpuBlockApplicationProcessorsTick, OneCpuCell);
        // The mechanism across CPUs (CosmosOS/Cosmos#3340, SMP phase 3a): a thread moved to an
        // application processor runs there on a wake sent from CPU 0, and a policy swap stops
        // the other CPUs while they run threads
        TR.RunIf(smp, "InterruptEvent_WakesThreadOnOtherCpu", TestInterruptEventWakesThreadOnOtherCpu, OneCpuCell);
        TR.RunIf(smp, "Mutex_CrossCpuHandoff", TestMutexCrossCpuHandoff, OneCpuCell);
        TR.RunIf(smp, "SetScheduler_SwapsWhileOtherCpusRun", TestSetSchedulerSwapsWhileOtherCpusRun, OneCpuCell);
        Sys.Threading.ThreadAffinity.Current = mainSet;
        // Main on a thread of its own (CosmosOS/Cosmos#3344, SMP phase 5b): its stack is not
        // the boot stack, it parks on a contended mutex and in CoreLib's waits, and the
        // tickets it takes out of its CPU's total come back with the wake
        TR.Run("PerCpuBlock_BootStackTop_IsNotMainThreadStack", TestPerCpuBlockBootStackTopIsNotMainStack);
        TR.Run("PerCpuBlock_ExInfoHead_FollowsCurrentThread", TestPerCpuBlockExInfoHeadFollowsCurrentThread);
        TR.Run("PerCpuBlock_ExInfoChain_EmptyAfterCatchAndRethrow", TestPerCpuBlockExInfoChainEmptyAfterCatch);
        TR.Run("Thread_GetCurrentProcessorId_IsRunningCpu", TestThreadGetCurrentProcessorIdIsRunningCpu);
        TR.Run("IdleThread_SoleRunnableThread_KeepsItsCpu", TestSoleRunnableThreadKeepsItsCpu);
        TR.Run("Mutex_MainThreadContention_ParksAndKeepsTicketAccounting", TestMutexMainThreadContention);
        TR.Run("ConditionVariable_MainThreadWait_KeepsTicketAccounting", TestConditionVariableMainThreadWait);
        TR.Run("ConditionVariable_MainThreadJoin_LendsTheCpu", TestMainThreadJoinLendsTheCpu);
        TR.Run("InterruptEvent_TwoWaiters_BothWake", TestInterruptEventTwoWaiters);
        TR.Run("Mutex_ThreeContenders_AllAcquire", TestMutexThreeContenders);
        TR.Run("Mutex_ReleaseHandsOffToParkedWaiter", TestMutexReleaseHandsOff);
        TR.Run("Thread_Yield_PingPong_BothWaitersFinish", TestThreadYieldPingPong);
        TR.Run("Thread_Yield_InterruptsMasked_ReturnsFalse", TestThreadYieldInterruptsMasked);
        TR.Run("Thread_Yield_RunsAReadyThreadAtOnce", TestThreadYieldRunsAReadyThreadAtOnce);

        // ThreadPool / Task / async-await tests (validate fix for #245, #246)
        TR.Run("ThreadPool_QueueUserWorkItem_ExecutesCallback", TestThreadPoolQueueUserWorkItem);
        TR.Run("Task_FromResult_IsCompleted", TestTaskFromResult);
        TR.Run("Task_Run_ExecutesAction", TestTaskRunExecutesAction);
        TR.Run("Task_Run_ReturnsResult", TestTaskRunReturnsResult);
        TR.Run("Async_Method_ReturnsValueViaCompletedTask", TestAsyncCompletedTask);
        TR.Run("Async_Await_TaskRun_ReturnsValue", TestAsyncAwaitsTaskRun);
        TR.Run("Async_Chain_PropagatesValue", TestAsyncChain);

        // Delegate tests
        TR.Run("Delegate_Action_BasicInvoke", TestDelegateActionBasicInvoke);
        TR.Run("Delegate_Func_ReturnsValue", TestDelegateFuncReturnsValue);
        TR.Run("Delegate_ActionT_WithParameter", TestDelegateActionWithParameter);
        TR.Run("Delegate_FuncT_Transform", TestDelegateFuncTransform);
        TR.Run("Delegate_CustomType_VoidNoParam", TestDelegateCustomVoid);
        TR.Run("Delegate_CustomType_WithReturn", TestDelegateCustomWithReturn);
        TR.Run("Delegate_StaticMethod", TestDelegateStaticMethod);
        TR.Run("Delegate_InstanceMethod", TestDelegateInstanceMethod);
        TR.Run("Delegate_Multicast_BothCalled", TestDelegateMulticastBothCalled);
        TR.Run("Delegate_Multicast_InvocationOrder", TestDelegateMulticastOrder);
        TR.Run("Delegate_Multicast_Remove", TestDelegateMulticastRemove);
        TR.Run("Delegate_Multicast_GetInvocationList", TestDelegateMulticastGetInvocationList);
        TR.Run("Delegate_Closure_CapturesLocal", TestDelegateClosureCapturesLocal);
        TR.Run("Delegate_Closure_MutableCapture", TestDelegateClosureMutableCapture);
        TR.Run("Delegate_Closure_SharedCapture", TestDelegateClosureSharedCapture);
        TR.Run("Delegate_Null_SafeInvoke", TestDelegateNullSafeInvoke);
        TR.Run("Delegate_Equality_SameMethod", TestDelegateEqualitySameMethod);
        TR.Run("Delegate_Equality_DifferentMethod", TestDelegateEqualityDifferentMethod);
        TR.Run("Delegate_AsParameter", TestDelegateAsParameter);
        TR.Run("Delegate_AsReturnValue", TestDelegateAsReturnValue);
        TR.Run("Delegate_Generic_ValueType", TestDelegateGenericValueType);
        TR.Run("Delegate_Predicate", TestDelegatePredicate);
        TR.Run("Delegate_Comparison", TestDelegateComparison);
        TR.Run("Delegate_Chaining_Pipeline", TestDelegateChaining);
        TR.Run("Delegate_EventPattern_Multicast", TestDelegateEventPattern);

        // Scheduling-policy tests: the default Stride behavior, a live switch
        // to the user-style Round-Robin policy (RoundRobinScheduler.cs), the
        // Round-Robin semantics, and the switch back. Kept last: they replace
        // the installed policy, so nothing else should run between the swaps.
        // They compare the shares of threads that compete for one CPU and
        // read that CPU's run queue, so Main and its workers stay on one CPU
        // for them: under the default set each would take a compute CPU of
        // its own (SMP phase 5, CosmosOS/Cosmos#3343) and no queue would
        // ever hold two of them.
        using (OneCpuScope.Enter())
        {
            TR.Run("RoundRobin_Hooks_ReadyTail_PickHead", TestRoundRobinHooksFifoOrder);
            TR.Run("RoundRobin_Hooks_DoubleReady_QueuesOnce", TestRoundRobinHooksReadyIsIdempotent);
            TR.Run("RoundRobin_Hooks_QuantumAccounting", TestRoundRobinHooksQuantumAccounting);
            TR.Run("RoundRobin_Hooks_BlockYieldExit", TestRoundRobinHooksBlockAndYield);
            TR.Run("Scheduler_BootPolicy_IsStride", TestBootPolicyIsStride);
            TR.Run("Stride_ProportionalShare_FollowsTickets", TestStrideProportionalShare);
            TR.Run("Stride_Hooks_WakePlacement_BoostThenCap", TestStrideHooksWakePlacement);
            TR.Run("Stride_Hooks_InheritedParkedThread_FirstWakeJudged", TestStrideHooksInheritedParkedFirstWake);
            TR.Run("Stride_SleepWake_ClassifiesInteractive", TestStrideSleepWakeClassifiesInteractive);
            TR.Run("SetScheduler_InstallsRoundRobinPolicy", TestSetSchedulerInstallsRoundRobin);
            TR.Run("RoundRobin_ThreadRuns_UnderNewPolicy", TestThreadRunsUnderRoundRobin);
            TR.Run("RoundRobin_DispatchesEveryThread", TestRoundRobinDispatchesEveryThread);
            TR.Run("RoundRobin_QuantumExpiry_PreemptsSpinner", TestRoundRobinQuantumPreemption);
            TR.Run("RoundRobin_EqualPriorities_ShareEvenly", TestRoundRobinEqualShare);
            TR.Run("RoundRobin_SetPriority_DoesNotSkewShares", TestRoundRobinIgnoresPriority);
            TR.Run("RoundRobin_RunQueue_ExposesReadyThreads", TestRoundRobinRunQueueDiagnostics);
            TR.Run("RoundRobin_BlockedThread_LeavesRunQueue", TestRoundRobinBlockedLeavesQueue);
            TR.Run("SetScheduler_RestoresStrideDefault", TestSetSchedulerRestoresStride);
            TR.Run("SetScheduler_RehomesLiveThreads", TestSetSchedulerRehomesLiveThreads);
        }

        // Console.Read on a session thread (CosmosOS/Cosmos#3276): the reader
        // blocks for a line and hands it out character by character
        TR.Run("ConsoleRead_WaitsForLine_ThenReturnsItsCharacters", TestConsoleReadWaitsForLine);
        TR.Run("ConsoleRead_ReadLine_TakesTheRestOfTheLine", TestConsoleReadLineTakesRest);
        TR.Run("ConsoleRead_ClosedSession_ReturnsEndOfStream", TestConsoleReadClosedSession);

        // Finish test suite
        TR.Finish();

        Serial.WriteString("\n[Tests Complete - System Halting]\n");
    }

    protected override void Run()
    {
        // All tests ran in BeforeRun; stop the main loop after one iteration
        Stop();
    }

    protected override void AfterRun()
    {
        // Flush coverage data and signal QEMU to terminate
        TR.Complete();
        Cosmos.Kernel.System.Power.Halt();
    }

    // ==================== Monitor/Lock Tests ====================

    private static void TestMonitorEnterExitBasic()
    {
        object obj = new object();
        Monitor.Enter(obj);
        bool isEntered = Monitor.IsEntered(obj);
        Monitor.Exit(obj);
        Assert.True(isEntered, "Monitor.IsEntered should return true while lock is held");
    }

    private static void TestMonitorReentrant()
    {
        object obj = new object();
        Monitor.Enter(obj);
        Monitor.Enter(obj);
        Monitor.Enter(obj);
        // If we got here without deadlock, reentrant acquisition works
        Monitor.Exit(obj);
        Monitor.Exit(obj);
        Monitor.Exit(obj);
        Assert.True(true, "Reentrant Monitor.Enter should not deadlock");
    }

    private static void TestMonitorEnterRefBool()
    {
        object obj = new object();
        bool lockTaken = false;
        Monitor.Enter(obj, ref lockTaken);
        Assert.True(lockTaken, "lockTaken should be true after Monitor.Enter");
        Monitor.Exit(obj);
    }

    private static void TestMonitorTryEnter()
    {
        object obj = new object();
        bool result = Monitor.TryEnter(obj);
        Assert.True(result, "TryEnter should succeed on uncontested object");
        if (result)
        {
            Monitor.Exit(obj);
        }
    }

    private static void TestLockStatementBasic()
    {
        object obj = new object();
        bool bodyExecuted = false;
        lock (obj)
        {
            bodyExecuted = true;
        }
        Assert.True(bodyExecuted, "lock statement body should execute");
    }

    private static void TestLockProtectsSharedData()
    {
        Serial.WriteString("[Test] Testing lock with threads...\n");
        s_lockCounter = 0;

        SysThread thread1 = new SysThread(() =>
        {
            for (int i = 0; i < LockIterationsPerThread; i++)
            {
                lock (s_lockObj)
                {
                    s_lockCounter++;
                }
            }
        });

        SysThread thread2 = new SysThread(() =>
        {
            for (int i = 0; i < LockIterationsPerThread; i++)
            {
                lock (s_lockObj)
                {
                    s_lockCounter++;
                }
            }
        });

        thread1.Start();
        thread2.Start();

        TimerManager.Wait(LockTestInitialWaitMs);

        for (int i = 0; i < MaxExtraWaitRetries && s_lockCounter < ExpectedTotalIncrements; i++)
        {
            TimerManager.Wait(RetryWaitMs);
        }

        Serial.WriteString("[Test] Lock counter: ");
        Serial.WriteNumber((uint)s_lockCounter);
        Serial.WriteString("\n");

        Assert.Equal(ExpectedTotalIncrements, s_lockCounter);
    }

    private static void TestLockReentrant()
    {
        object obj = new object();
        lock (obj)
        {
            lock (obj)
            {
                // Nested lock on same object should not deadlock
            }
        }
        Assert.True(true, "Nested lock on same object should not deadlock");
    }

    private static void TestMonitorExitWithoutEnter()
    {
        object obj = new object();
        try
        {
            Monitor.Exit(obj); // Should not crash        
            Assert.Fail("Monitor.Exit should throw if owning thread doesn't own the lock");
        }
        catch(SynchronizationLockException)
        {
            Assert.True(true, "Monitor.Exit without prior Enter should not crash");
        }
    }

    // ==================== SpinLock Tests ====================

    private static void TestSpinLockInitialState()
    {
        var spinLock = new Cosmos.Kernel.Core.Scheduler.SpinLock();
        Assert.False(spinLock.IsLocked, "New spinlock should be unlocked");
    }

    private static void TestSpinLockAcquire()
    {
        var spinLock = new Cosmos.Kernel.Core.Scheduler.SpinLock();
        spinLock.Acquire();
        Assert.True(spinLock.IsLocked, "Spinlock should be locked after Acquire");
        spinLock.Release();
    }

    private static void TestSpinLockRelease()
    {
        var spinLock = new Cosmos.Kernel.Core.Scheduler.SpinLock();
        spinLock.Acquire();
        spinLock.Release();
        Assert.False(spinLock.IsLocked, "Spinlock should be unlocked after Release");
    }

    private static void TestSpinLockTryAcquireSuccess()
    {
        var spinLock = new Cosmos.Kernel.Core.Scheduler.SpinLock();
        bool acquired = spinLock.TryAcquire();
        Assert.True(acquired, "TryAcquire should succeed on unlocked spinlock");
        Assert.True(spinLock.IsLocked, "Spinlock should be locked after TryAcquire succeeds");
        spinLock.Release();
    }

    private static void TestSpinLockTryAcquireFail()
    {
        var spinLock = new Cosmos.Kernel.Core.Scheduler.SpinLock();
        spinLock.Acquire();
        // Try to acquire from same context - should fail
        bool acquired = spinLock.TryAcquire();
        Assert.False(acquired, "TryAcquire should fail on already locked spinlock");
        spinLock.Release();
    }

    // ==================== Thread Tests ====================

    private static void TestThreadExecution()
    {
        Serial.WriteString("[Test] Testing thread execution...\n");
        s_threadExecuted = false;

        var thread = new global::System.Threading.Thread(ThreadExecutionWorker);

        Serial.WriteString("[Test] Starting thread...\n");
        thread.Start();

        // Wait longer for thread to execute (give scheduler more time)
        Serial.WriteString("[Test] Waiting for thread execution...\n");
        TimerManager.Wait(ThreadStartupWaitMs);

        // Check multiple times with delays
        for (int i = 0; i < ThreadExecPollRetries && !s_threadExecuted; i++)
        {
            TimerManager.Wait(ThreadPollWaitMs);
        }

        Assert.True(s_threadExecuted, "Thread delegate should have executed");
        Serial.WriteString("[Test] Thread execution test complete\n");
    }

    private static void ThreadExecutionWorker()
    {
        Serial.WriteString("[Thread] Delegate executing!\n");
        s_threadExecuted = true;
        Serial.WriteString("[Thread] Delegate completed!\n");
    }

    // ===== EnsureSufficientExecutionStack in spawned threads (#433) =====
    // The generated ToString/PrintMembers of a record calls
    // RuntimeHelpers.EnsureSufficientExecutionStack, which sizes the thread's
    // stack via RhGetCurrentThreadStackBounds. Bounds narrower than CoreLib's
    // 128KB MinExecutionStackSize (or bounds fabricated from the current SP)
    // make every call throw InsufficientExecutionStackException.

    /// <summary>Record whose generated ToString exercises EnsureSufficientExecutionStack (#433).</summary>
    private record StackProbeRecord(int Answer, string Label);

    private static volatile bool s_stackProbeDone;
    private static volatile bool s_stackProbeSufficient;
    private static string? s_stackProbeError;
    private static string? s_stackProbeToString;

    private static void TestEnsureSufficientStackInThread()
    {
        s_stackProbeDone = false;
        s_stackProbeSufficient = false;
        s_stackProbeError = null;

        var thread = new SysThread(EnsureSufficientStackWorker);
        thread.Start();

        for (int i = 0; i < TaskPollRetries && !s_stackProbeDone; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(s_stackProbeDone, "EnsureSufficientExecutionStack worker should finish");
        Assert.True(s_stackProbeError is null, "EnsureSufficientExecutionStack should not throw in a spawned thread");
        Assert.True(s_stackProbeSufficient, "TryEnsureSufficientExecutionStack should report sufficient stack in a spawned thread");
    }

    private static void EnsureSufficientStackWorker()
    {
        s_stackProbeSufficient = RuntimeHelpers.TryEnsureSufficientExecutionStack();
        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
        }
        catch (InsufficientExecutionStackException e)
        {
            s_stackProbeError = e.Message;
            Serial.WriteString("[StackProbe] EnsureSufficientExecutionStack threw: ");
            Serial.WriteString(e.Message);
            Serial.WriteString("\n");
        }
        s_stackProbeDone = true;
    }

    private static void TestRecordToStringInThread()
    {
        s_stackProbeDone = false;
        s_stackProbeToString = null;
        s_stackProbeError = null;

        var thread = new SysThread(RecordToStringWorker);
        thread.Start();

        for (int i = 0; i < TaskPollRetries && !s_stackProbeDone; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(s_stackProbeDone, "record ToString worker should finish");
        Assert.True(s_stackProbeError is null, "record ToString should not throw in a spawned thread");
        Assert.True(s_stackProbeToString is not null && s_stackProbeToString.Contains("42"),
            "record ToString should contain the property value");
    }

    private static void RecordToStringWorker()
    {
        try
        {
            s_stackProbeToString = new StackProbeRecord(42, "yuki").ToString();
            Serial.WriteString("[StackProbe] record ToString: ");
            Serial.WriteString(s_stackProbeToString);
            Serial.WriteString("\n");
        }
        catch (InsufficientExecutionStackException e)
        {
            s_stackProbeError = e.Message;
            Serial.WriteString("[StackProbe] record ToString threw: ");
            Serial.WriteString(e.Message);
            Serial.WriteString("\n");
        }
        s_stackProbeDone = true;
    }

    private static void TestRecordToStringOnMainThread()
    {
        // Main runs on a thread of its own, on the 1 MiB stack the kernel
        // allocated for it (SMP phase 5b), so RhGetCurrentThreadStackBounds
        // answers from that thread's StackBase and StackSize as it does for
        // any thread. Its boot-stack branch (Limine stack-size request +
        // captured top) is left to boot code and to a kernel without the
        // scheduler.
        try
        {
            string s = new StackProbeRecord(7, "root").ToString();
            Assert.True(s.Contains("7"), "record ToString on the main thread should contain the property value");
        }
        catch (InsufficientExecutionStackException)
        {
            Assert.Fail("record ToString should not throw InsufficientExecutionStackException on the main thread");
        }
    }

    // ===== Thread constructor maxStackSize (#435) =====
    // Upstream Thread.CreateThread resolves the constructor's maxStackSize
    // (<= 0 means RhGetDefaultStackSize) and passes it to the exported
    // SystemNative_CreateThread, which page-aligns it and floors it at 64KB.
    // The worker reads its own scheduler thread's StackSize to observe what
    // was actually allocated.

    /// <summary>Requested stack size for the honored-request test (512KB, above the default).</summary>
    private const int LargeRequestedStackSize = 512 * 1024;
    /// <summary>Requested stack size for the floored-request test (16KB, below the 64KB floor).</summary>
    private const int TinyRequestedStackSize = 16 * 1024;
    /// <summary>Smallest stack SystemNative_CreateThread allocates for a managed thread.</summary>
    private const int MinThreadStackSize = 64 * 1024;

    private static volatile bool s_stackSizeProbeDone;
    private static ulong s_observedStackSize;
    private static volatile bool s_observedStackSufficient;

    private static void StackSizeProbeWorker()
    {
        s_observedStackSize = SchedulerManager.CurrentThread!.StackSize;
        s_observedStackSufficient = RuntimeHelpers.TryEnsureSufficientExecutionStack();
        s_stackSizeProbeDone = true;
    }

    private static void RunStackSizeProbe(int requestedStackSize)
    {
        s_stackSizeProbeDone = false;
        s_observedStackSize = 0;
        s_observedStackSufficient = false;

        var thread = new SysThread(StackSizeProbeWorker, requestedStackSize);
        thread.Start();

        for (int i = 0; i < TaskPollRetries && !s_stackSizeProbeDone; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }
    }

    private static void TestThreadMaxStackSizeHonored()
    {
        RunStackSizeProbe(LargeRequestedStackSize);

        Assert.True(s_stackSizeProbeDone, "stack-size probe worker should finish");
        Assert.True(s_observedStackSize == LargeRequestedStackSize,
            "scheduler thread should get the requested 512KB stack");
        Assert.True(s_observedStackSufficient,
            "a 512KB stack should pass TryEnsureSufficientExecutionStack");
    }

    private static void TestThreadTinyStackSizeFloored()
    {
        RunStackSizeProbe(TinyRequestedStackSize);

        Assert.True(s_stackSizeProbeDone, "floored stack-size probe worker should finish");
        Assert.True(s_observedStackSize == MinThreadStackSize,
            "a 16KB request should be floored to the 64KB minimum");
        Assert.False(s_observedStackSufficient,
            "a 64KB stack sits below CoreLib's 128KB reserve, so TryEnsureSufficientExecutionStack reports false (upstream-faithful)");
    }

    /// <summary>Requested stack size no machine the suite runs on can give: 2 GiB once page-aligned.</summary>
    private const int UnallocatableStackSize = int.MaxValue;

    private static volatile bool s_refusedWorkerRan;

    private static void RefusedStackWorker()
    {
        s_refusedWorkerRan = true;
    }

    // A thread whose stack cannot be allocated is refused: SystemNative_CreateThread reports
    // CoreLib's failure and Thread.Start throws, as on an OS that could not create the thread.
    // InitializeStack used to write the thread's initial context without looking at what the
    // allocation returned, at address 0, and the kernel died of a page fault. The request is
    // 2 GiB once page-aligned, more than the memory of any machine the suite runs on: the
    // allocation fails, the collection it then asks for frees nothing that large, and the
    // second attempt fails too. The scheduler comes out of it whole: a thread started right
    // after runs.
    private static void TestThreadUnallocatableStackIsRefused()
    {
        s_refusedWorkerRan = false;
        SysThread refused = new(RefusedStackWorker, UnallocatableStackSize);

        bool threw = false;
        try
        {
            refused.Start();
        }
        catch (OutOfMemoryException)
        {
            threw = true;
        }

        Assert.True(threw, "Thread.Start throws OutOfMemoryException for a stack that cannot be allocated");
        Assert.True(!s_refusedWorkerRan, "the refused thread never ran");
        Assert.True(!refused.IsAlive, "and is not alive");

        RunStackSizeProbe(LargeRequestedStackSize);
        Assert.True(s_stackSizeProbeDone, "a thread started after the refusal runs");
        Assert.True(s_observedStackSize == LargeRequestedStackSize, "on the stack it asked for");
    }

    // ===== The idle thread is a fallback, not a thread that takes turns =====
    // An idle thread is no policy's (SMP phase 5b, CosmosOS/Cosmos#3344): it carries no
    // record, holds no tickets and waits in no run queue, and the mechanism runs it only
    // when its CPU has nothing else. Main spins through twenty ticks of its CPU, alone
    // runnable there: every one of them ends its quantum with nothing queued behind it, and
    // none hands the CPU to the idle thread, whose run time the mechanism charges tick by
    // tick. While the idle threads waited in the run queues with tickets of their own, a
    // thread alone on an application processor ran one tick in two.
    private static void TestSoleRunnableThreadKeepsItsCpu()
    {
        using OneCpuScope oneCpu = OneCpuScope.Enter();

        PerCpuState state = SchedulerManager.GetCpuState(SchedulerManager.GetCurrentCpuId())!;
        SchedulerThread? idle = state.IdleThread;
        Assert.True(idle is not null && idle.IsIdle, "the CPU has an idle thread");
        Assert.True(idle!.SchedulerData is null, "which carries no policy record");
        Assert.True(!RunQueueHolds(idle), "and waits in no run queue");

        ulong idleBefore = idle.TotalRuntime;
        uint start = state.TickCount;
        while (state.TickCount - start < SoleRunnableTicks)
        {
        }

        ulong idleRan = idle.TotalRuntime - idleBefore;
        Serial.WriteString("[SoleRunnable] idle thread ran ");
        Serial.WriteNumber(idleRan);
        Serial.WriteString(" ns across ");
        Serial.WriteNumber(SoleRunnableTicks);
        Serial.WriteString(" ticks of a spinning main thread\n");
        Assert.True(idleRan == 0, "a thread alone runnable on its CPU keeps it: no tick went to the idle thread");
    }

    // ===== Mutex contention from Main (scheduler Mutex, not System.Threading) =====
    // Main runs on a thread of its own (SMP phase 5b, CosmosOS/Cosmos#3344), so
    // a contended Acquire parks it like any other thread: it leaves its CPU
    // with its tickets, and the release that hands it the mutex brings both
    // back. While Main ran on CPU 0's idle thread it could not park, the idle
    // thread being what the scheduler falls back on, and Acquire carried a spin
    // path for it; before that path, every pass of the retry loop took out
    // tickets no wake had put back, and TotalTickets drifted and underflowed.
    private static Cosmos.Kernel.Core.Scheduler.Mutex? s_mainMutex;
    private static SchedulerThread? s_mutexMainThread;
    private static volatile bool s_mutexWorkerHolding;
    private static volatile bool s_mutexMainContending;
    private static volatile bool s_mutexMainParked;
    private static volatile bool s_mutexTestDone;
    private static volatile bool s_mutexWorkerExited;

    private static void TestMutexMainThreadContention()
    {
        // Main and the worker on one CPU: the total read below is that CPU's,
        // and it has to count the same two threads at both reads.
        using OneCpuScope oneCpu = OneCpuScope.Enter();

        uint cpuId = SchedulerManager.GetCurrentCpuId();
        Cosmos.Kernel.Core.Scheduler.Stride.StrideCpuData? cpuData =
            SchedulerManager.GetCpuState(cpuId)?.SchedulerData
                as Cosmos.Kernel.Core.Scheduler.Stride.StrideCpuData;
        Assert.True(cpuData is not null, "stride per-CPU data should exist");

        s_mainMutex = new Cosmos.Kernel.Core.Scheduler.Mutex();
        s_mutexMainThread = SchedulerManager.CurrentThread;
        s_mutexWorkerHolding = false;
        s_mutexMainContending = false;
        s_mutexMainParked = false;
        s_mutexTestDone = false;
        s_mutexWorkerExited = false;

        var worker = new SysThread(MutexHolderWorker);
        worker.Start();

        for (int i = 0; i < FlagPollRetries && !s_mutexWorkerHolding; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        Assert.True(s_mutexWorkerHolding, "worker should hold the mutex");

        // Both reads happen with Main running and the worker runnable (it
        // spins on a flag before its hold and after it), so any delta comes
        // from Main's own park and wake inside Acquire.
        ulong before = cpuData!.TotalTickets;

        s_mutexMainContending = true;
        s_mainMutex.Acquire();
        s_mainMutex.Release();

        ulong after = cpuData.TotalTickets;
        s_mutexTestDone = true;

        // Keep the cell hermetic: wait for the worker to leave its spin and
        // give its exit path time to finish inside THIS cell, so the
        // scheduler bookkeeping of the exit can't interleave with the next
        // cell's thread creation.
        for (int i = 0; i < FlagPollRetries && !s_mutexWorkerExited; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.True(s_mutexMainParked, "the main thread parks on a contended mutex: the holder saw it Blocked");
        Assert.True(before == after, "the main thread's park and wake must leave TotalTickets as they found it");
    }

    private static void MutexHolderWorker()
    {
        s_mainMutex!.Acquire();
        s_mutexWorkerHolding = true;
        while (!s_mutexMainContending)
        {
            // spin until the main thread is about to contend
        }
        // Hold across several scheduler ticks. Main reaches Acquire and parks
        // behind this thread, which waits parked too: the CPU they share runs
        // its idle thread until the timer wakes this one.
        TimerManager.Wait(MainMutexHoldMs);
        s_mutexMainParked = s_mutexMainThread!.State == SchedulerThreadState.Blocked;
        s_mainMutex.Release();
        while (!s_mutexTestDone)
        {
            // stay runnable until the main thread has sampled TotalTickets
        }
        s_mutexWorkerExited = true;
    }

    // ===== ConditionVariable waits from Main (CoreLib waits from the main thread) =====
    // CoreLib's own waits, Thread.Sleep and Thread.Join among them, reach the
    // kernel's ConditionVariable through LowLevelMonitor. Main parks there like
    // any other thread since it has a thread of its own (SMP phase 5b): each
    // wait takes its tickets out of the Stride total and each wake returns
    // them. While Main ran on CPU 0's idle thread, parking it took the tickets
    // out without the wake that would return them (the idle fallback put it
    // back on the CPU as Running), so the total wrapped under zero, Stride1 /
    // TotalTickets became 0 and GlobalPass stopped; every thread created
    // afterwards then started at a frozen GlobalPass and kept the main thread
    // off the CPU (Stride_ProportionalShare_FollowsTickets hung). Unlike that
    // hang, the drift is deterministic, and the Mutex cell above does not see
    // it: it compares before/after inside its own window.
    private static void TestConditionVariableMainThreadWait()
    {
        // On one CPU for the cell, so that every read below is the same CPU's.
        using OneCpuScope oneCpu = OneCpuScope.Enter();

        uint cpuId = SchedulerManager.GetCurrentCpuId();
        Cosmos.Kernel.Core.Scheduler.Stride.StrideCpuData? cpuData =
            SchedulerManager.GetCpuState(cpuId)?.SchedulerData
                as Cosmos.Kernel.Core.Scheduler.Stride.StrideCpuData;
        Assert.True(cpuData is not null, "stride per-CPU data should exist");

        ulong ticketsBefore = cpuData!.TotalTickets;
        ulong passBefore = cpuData.GlobalPass;

        // Thread.Sleep: LowLevelMonitor.TimedWait -> ConditionVariable.WaitTimeout.
        for (int i = 0; i < MainSleepRounds; i++)
        {
            SysThread.Sleep(MainSleepMs);
        }

        ulong ticketsAfterSleep = cpuData.TotalTickets;

        // Thread.Join: LowLevelMonitor.Wait -> ConditionVariable.Wait. The grace
        // wait lets the worker's exit finish inside this cell, since its
        // OnThreadExit takes the worker's own tickets back out of the total.
        SysThread worker = new(static () => { });
        worker.Start();
        worker.Join();
        TimerManager.Wait(ExitGraceWaitMs);

        ulong ticketsAfterJoin = cpuData.TotalTickets;

        // Stride's clock stands still while the CPU has nothing to run, which
        // is most of this cell, and moves with the thread that runs: a few
        // ticks of Main running are what the last read measures.
        uint spinStart = SchedulerManager.TickCount;
        while (SchedulerManager.TickCount - spinStart < MainSpinTicks)
        {
        }

        ulong passAfterJoin = cpuData.GlobalPass;

        Serial.WriteString("[MainWait] TotalTickets before=");
        Serial.WriteNumber((long)ticketsBefore);
        Serial.WriteString(" afterSleep=");
        Serial.WriteNumber((long)ticketsAfterSleep);
        Serial.WriteString(" afterJoin=");
        Serial.WriteNumber((long)ticketsAfterJoin);
        Serial.WriteString(" GlobalPass before=");
        Serial.WriteNumber((long)passBefore);
        Serial.WriteString(" afterJoin=");
        Serial.WriteNumber((long)passAfterJoin);
        Serial.WriteString("\n");

        Assert.True(ticketsBefore == ticketsAfterSleep, "Thread.Sleep from the main thread must not drift TotalTickets");
        Assert.True(ticketsBefore == ticketsAfterJoin, "Thread.Join from the main thread must not drift TotalTickets");
        Assert.True(passAfterJoin > passBefore, "GlobalPass must advance again once the main thread runs after its waits");
    }

    // ===== A main-thread wait leaves the CPU to the thread it waits for =====
    // While the main thread was the scheduler's idle thread, a wait never
    // parked it: it stayed on the run queue, and each turn the policy gave it
    // was spent halting until the next tick, out of the time of the thread it
    // waited for. A worker the main thread joined got about half the CPU; a
    // PegasiOS page that loads on a thread of its own took 65 s instead of 46.
    // The main thread parks in the join now (SMP phase 5b). The worker spins
    // on the main thread's CPU as long as the main thread did alone, and must
    // count nearly as many turns of its loop.
    private const int LendWindowMs = 400;
    private static long s_lendSpins;

    private static void TestMainThreadJoinLendsTheCpu()
    {
        using OneCpuScope oneCpu = OneCpuScope.Enter();

        long alone = SpinFor(LendWindowMs);

        SysThread worker = new(static () => s_lendSpins = SpinFor(LendWindowMs));
        worker.Start();
        worker.Join();
        long beside = s_lendSpins;

        Serial.WriteString("[MainLend] spins alone=");
        Serial.WriteNumber(alone);
        Serial.WriteString(" while joined=");
        Serial.WriteNumber(beside);
        Serial.WriteString("\n");

        Assert.True(beside * 4 >= alone * 3, "a thread the main thread joins must get the CPU the main thread waits on");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long SpinFor(int milliseconds)
    {
        long end = global::System.Diagnostics.Stopwatch.GetTimestamp()
            + (milliseconds * global::System.Diagnostics.Stopwatch.Frequency / 1000);
        long spins = 0;
        while (global::System.Diagnostics.Stopwatch.GetTimestamp() < end)
        {
            spins++;
        }

        return spins;
    }

    // ===== Multi-waiter paths (List<Thread> scans on non-empty lists) =====
    // The single-waiter driver flow keeps _waiters/_waitingThreads empty at
    // the Contains call, so the list-scan path (EqualityComparer<Thread>)
    // is otherwise never exercised: the second parked waiter/contender here
    // is what actually walks a non-empty list.
    private static Cosmos.Kernel.Core.Scheduler.InterruptEvent? s_twoWaiterEvent;
    private static volatile bool s_waiterAParked, s_waiterBParked;
    private static volatile bool s_waiterAWoke, s_waiterBWoke;

    private static void TestInterruptEventTwoWaiters()
    {
        s_twoWaiterEvent = new Cosmos.Kernel.Core.Scheduler.InterruptEvent();
        s_waiterAParked = s_waiterBParked = false;
        s_waiterAWoke = s_waiterBWoke = false;

        var w1 = new global::System.Threading.Thread(TwoWaiterWorkerA);
        var w2 = new global::System.Threading.Thread(TwoWaiterWorkerB);
        w1.Start();
        w2.Start();

        // Let both workers reach Wait() and park; the second one walks the
        // one-element waiter list on its way in.
        for (int i = 0; i < FlagPollRetries && !(s_waiterAParked && s_waiterBParked); i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(FlagPollIntervalMs);

        s_twoWaiterEvent.Signal();
        s_twoWaiterEvent.Signal();

        for (int i = 0; i < FlagPollRetries && !(s_waiterAWoke && s_waiterBWoke); i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);
        Assert.True(s_waiterAWoke && s_waiterBWoke, "both parked waiters must be woken by two signals");
    }

    private static void TwoWaiterWorkerA()
    {
        s_waiterAParked = true;
        s_twoWaiterEvent!.Wait();
        s_waiterAWoke = true;
    }

    private static void TwoWaiterWorkerB()
    {
        s_waiterBParked = true;
        s_twoWaiterEvent!.Wait();
        s_waiterBWoke = true;
    }

    private static Cosmos.Kernel.Core.Scheduler.Mutex? s_contendedMutex;
    private static volatile int s_contenderAcquisitions;

    private static void TestMutexThreeContenders()
    {
        s_contendedMutex = new Cosmos.Kernel.Core.Scheduler.Mutex();
        s_contenderAcquisitions = 0;

        var c1 = new global::System.Threading.Thread(MutexContenderWorker);
        var c2 = new global::System.Threading.Thread(MutexContenderWorker);
        var c3 = new global::System.Threading.Thread(MutexContenderWorker);
        c1.Start();
        c2.Start();
        c3.Start();

        // The holder keeps the mutex across several ticks, so the two other
        // contenders both queue up, and the last one scans a non-empty
        // _waitingThreads list.
        for (int i = 0; i < ContenderPollRetries && s_contenderAcquisitions < ContenderCount; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);
        Assert.Equal(ContenderCount, s_contenderAcquisitions, "all three contenders must acquire the mutex in turn");
    }

    private static void MutexContenderWorker()
    {
        s_contendedMutex!.Acquire();
        // Hold across a few ticks so the other contenders pile up in
        // _waitingThreads; the increment is protected by the mutex itself.
        TimerManager.Wait(MutexContenderHoldMs);
        s_contenderAcquisitions++;
        s_contendedMutex.Release();
    }

    // ===== Release hand-off (anti-barging) =====
    // Release used to clear ownership and merely ready the parked waiter;
    // until that waiter's retry ran, ANY thread could re-take the mutex and
    // send the waiter to the back of the queue again, repeatably, so a
    // waiter on a contended mutex could starve. The releaser's TryAcquire
    // right after Release is the probe: with ownership handed off in Release
    // it must fail. It is deterministic because both calls run with
    // interrupts masked, not because they are back to back: Release readies
    // the waiter, the next interrupt exit switches to it, and the waiter
    // could take the mutex, release it and exit before the TryAcquire, which
    // would then find the mutex free and report a barge that never happened
    // (#3385). A mask holds back only the threads of its own CPU, so holder
    // and contender share one, Main's: on a CPU of its own the contender is
    // resumed by the wake's interrupt while the holder is still inside its
    // scope.
    private static Cosmos.Kernel.Core.Scheduler.Mutex? s_handoffMutex;
    private static volatile bool s_handoffWorkerHolding;
    private static volatile bool s_handoffReleaseRequested;
    private static volatile bool s_handoffContenderAcquired;
    private static volatile int s_handoffBargeResult; // -1 pending, 0 no barge, 1 barged

    private static void TestMutexReleaseHandsOff()
    {
        s_handoffMutex = new Cosmos.Kernel.Core.Scheduler.Mutex();
        s_handoffWorkerHolding = false;
        s_handoffReleaseRequested = false;
        s_handoffContenderAcquired = false;
        s_handoffBargeResult = BargeResultPending;

        using OneCpuScope oneCpu = OneCpuScope.Enter();
        SysThread holder = new(HandoffHolderWorker);
        holder.Start();
        for (int i = 0; i < FlagPollRetries && !s_handoffWorkerHolding; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        Assert.True(s_handoffWorkerHolding, "holder should own the mutex");

        SysThread contender = new(HandoffContenderWorker);
        contender.Start();
        // Give the contender a few quanta to park in _waitingThreads.
        TimerManager.Wait(ContenderParkWaitMs);

        s_handoffReleaseRequested = true;
        for (int i = 0; i < FlagPollRetries && s_handoffBargeResult == BargeResultPending; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        for (int i = 0; i < FlagPollRetries && !s_handoffContenderAcquired; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }

        // Exit grace: both worker threads finished their work above; give
        // their exit paths time to complete inside this cell (see the
        // main-thread contention cell for the rationale).
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.Equal(BargeResultNoBarge, s_handoffBargeResult,
            "Release must hand the mutex to the parked waiter; the releaser's immediate TryAcquire barged in");
        Assert.True(s_handoffContenderAcquired, "the parked waiter must end up owning the mutex");
    }

    private static void HandoffHolderWorker()
    {
        s_handoffMutex!.Acquire();
        s_handoffWorkerHolding = true;
        while (!s_handoffReleaseRequested)
        {
            // spin: stay runnable so the contender has to park behind us
        }
        // The switch Release asks for happens when the scope ends.
        bool barged;
        using (InternalCpu.DisableInterruptsScope())
        {
            s_handoffMutex.Release();
            barged = s_handoffMutex.TryAcquire();
        }

        s_handoffBargeResult = barged ? BargeResultBarged : BargeResultNoBarge;
        if (barged)
        {
            s_handoffMutex.Release();
        }
    }

    private static void HandoffContenderWorker()
    {
        s_handoffMutex!.Acquire();
        s_handoffContenderAcquired = true;
        s_handoffMutex.Release();
    }

    // ===== Thread.Yield =====
    // Thread.Yield reaches RhYield unplugged. Each of two threads waits for
    // the other on Thread.Yield alone, so a yield that never lets the other
    // run, or a run queue that strands it behind a stale entry, stalls the
    // exchange instead of finishing it.
    private static volatile int s_pingPongTurn;
    private static volatile bool s_pingPongStop;

    private static void TestThreadYieldPingPong()
    {
        s_pingPongTurn = 0;
        s_pingPongStop = false;

        SysThread worker = new(PingPongWorker);
        worker.Start();

        int rounds = 0;
        for (; rounds < PingPongRounds; rounds++)
        {
            int handedTurn = (2 * rounds) + 1;
            s_pingPongTurn = handedTurn;
            if (!YieldUntilTurn(handedTurn + 1))
            {
                break;
            }
        }

        s_pingPongStop = true;
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.Equal(PingPongRounds, rounds, "two threads waiting on each other through Thread.Yield must finish every round");
    }

    private static void PingPongWorker()
    {
        for (int turn = 1; turn < 2 * PingPongRounds; turn += 2)
        {
            if (!YieldUntilTurn(turn))
            {
                return;
            }

            s_pingPongTurn = turn + 1;
        }
    }

    /// <summary>
    /// Yields until the ping-pong turn reads <paramref name="turn"/>, for at
    /// most <see cref="PingPongTurnTicks"/> scheduler ticks: the policy
    /// decides when the other side runs, so only the tick count measures how
    /// long it had.
    /// </summary>
    private static bool YieldUntilTurn(int turn)
    {
        uint since = SchedulerManager.TickCount;
        while (s_pingPongTurn != turn && !s_pingPongStop && SchedulerManager.TickCount - since < PingPongTurnTicks)
        {
            SysThread.Yield();
        }

        return s_pingPongTurn == turn;
    }

    /// <summary>
    /// With interrupts masked the reschedule interrupt cannot be taken, so a
    /// yield must return at once, reporting that no other thread ran.
    /// </summary>
    private static void TestThreadYieldInterruptsMasked()
    {
        bool switched;
        using (InternalCpu.DisableInterruptsScope())
        {
            switched = SysThread.Yield();
        }

        Assert.False(switched, "Thread.Yield with interrupts masked must return without switching");
    }

    // ===== Thread.Yield runs a ready thread at once =====
    // A yield used to set the reschedule request and return, and the thread
    // that was ready ran at the next interrupt exit, the tick at the latest:
    // a spin-then-block loop of CoreLib kept the CPU from the thread it waited
    // for. The yield now raises the reschedule interrupt, so the ready thread
    // runs before it returns. The worker shares the main thread's CPU, queued
    // behind it, so each of the main thread's yields must see the worker's
    // counter move.
    private static volatile int s_yieldSpins;
    private static volatile bool s_yieldStop;

    private static void TestThreadYieldRunsAReadyThreadAtOnce()
    {
        using OneCpuScope oneCpu = OneCpuScope.Enter();

        s_yieldSpins = 0;
        s_yieldStop = false;

        SysThread worker = new(YieldSpinner);
        worker.Start();

        uint since = SchedulerManager.TickCount;
        while (s_yieldSpins == 0 && SchedulerManager.TickCount - since < PingPongTurnTicks)
        {
            SysThread.Yield();
        }

        int ran = 0;
        for (int i = 0; i < YieldProbes; i++)
        {
            int before = s_yieldSpins;
            SysThread.Yield();
            if (s_yieldSpins != before)
            {
                ran++;
            }
        }

        s_yieldStop = true;
        worker.Join();

        Serial.WriteString("[YieldAtOnce] worker ran during ");
        Serial.WriteNumber((long)ran);
        Serial.WriteString(" of ");
        Serial.WriteNumber((long)YieldProbes);
        Serial.WriteString(" yields\n");

        Assert.True(ran * 4 >= YieldProbes * 3, "a thread that is ready must run before Thread.Yield returns");
    }

    private static void YieldSpinner()
    {
        // Spin until the main thread has made its yields: it sets the flag
        // before it joins, whatever the yields gave.
        while (!s_yieldStop)
        {
            s_yieldSpins++;
        }
    }

    private static void TestMultipleThreads()
    {
        Serial.WriteString("[Test] Testing multiple threads...\n");
        s_thread1Counter = 0;
        s_thread2Counter = 0;

        var thread1 = new global::System.Threading.Thread(Thread1Worker);
        var thread2 = new global::System.Threading.Thread(Thread2Worker);

        thread1.Start();
        thread2.Start();

        // Wait much longer for both threads to complete (they each do 5 iterations with 50ms waits = 250ms minimum)
        // But scheduler overhead means we need more time
        TimerManager.Wait(ThreadsCompletionWaitMs);

        // Additional waiting if not complete
        for (int i = 0; i < MaxExtraWaitRetries && (s_thread1Counter < WorkerIterationCount || s_thread2Counter < WorkerIterationCount); i++)
        {
            TimerManager.Wait(RetryWaitMs);
        }

        Serial.WriteString("[Test] Thread1 counter: ");
        Serial.WriteNumber((uint)s_thread1Counter);
        Serial.WriteString(", Thread2 counter: ");
        Serial.WriteNumber((uint)s_thread2Counter);
        Serial.WriteString("\n");

        Assert.Equal(WorkerIterationCount, s_thread1Counter);
        Assert.Equal(WorkerIterationCount, s_thread2Counter);
    }

    private static void TestUnhandledThrowsOnTwoThreads()
    {
        // The scenario of valentinbreiz/nativeaot-patcher#440: each thread's throw is dispatched on
        // its own stack, so a thread preempted inside its dispatch must not make the other thread's
        // throw a "recursive" one, which halted that thread and left its Join waiting forever.
        for (int round = 0; round < UncaughtThrowRounds; round++)
        {
            SysThread first = new(ThrowUnhandled);
            SysThread second = new(ThrowUnhandled);

            first.Start();
            second.Start();

            Assert.True(first.Join(ThrowJoinTimeoutMs), "A thread whose exception is unhandled must exit and be joinable");
            Assert.True(second.Join(ThrowJoinTimeoutMs), "The second throwing thread must exit as well");
        }
    }

    private static void ThrowUnhandled()
    {
        throw new InvalidOperationException("Unhandled on purpose");
    }

    private static void TestConcurrentCatchAndRethrow()
    {
        // Several threads throw, run a finally, catch and rethrow at once: the ExInfo chain, the
        // dispatch guard and the records of the running funclets are each thread's own, so a `throw;`
        // rethrows the thread's own exception and no throw lands as "recursive".
        s_throwWorkersDone = 0;
        s_throwFinallyRuns = 0;
        s_throwMismatches = 0;

        SysThread[] workers = new SysThread[ThrowWorkerCount];
        for (int i = 0; i < ThrowWorkerCount; i++)
        {
            int id = i;
            workers[i] = new SysThread(() => ThrowCatchRethrowWorker(id));
        }

        for (int i = 0; i < ThrowWorkerCount; i++)
        {
            workers[i].Start();
        }

        for (int i = 0; i < ThrowWorkerCount; i++)
        {
            Assert.True(workers[i].Join(ThrowJoinTimeoutMs), "Every throwing worker must finish");
        }

        Assert.Equal(ThrowWorkerCount, s_throwWorkersDone);
        Assert.Equal(ThrowWorkerCount * ThrowsPerWorker, s_throwFinallyRuns);
        Assert.Equal(0, s_throwMismatches);
    }

    private static void ThrowCatchRethrowWorker(int id)
    {
        for (int i = 0; i < ThrowsPerWorker; i++)
        {
            string expected = $"worker {id} throw {i}";
            InvalidOperationException? thrown = null;
            try
            {
                try
                {
                    try
                    {
                        throw new InvalidOperationException(expected);
                    }
                    finally
                    {
                        Interlocked.Increment(ref s_throwFinallyRuns);
                    }
                }
                catch (InvalidOperationException caught)
                {
                    thrown = caught;
                    throw;
                }
            }
            catch (InvalidOperationException rethrown)
            {
                if (!ReferenceEquals(thrown, rethrown) || rethrown.Message != expected)
                {
                    Interlocked.Increment(ref s_throwMismatches);
                }
            }
        }

        Interlocked.Increment(ref s_throwWorkersDone);
    }

    private static void TestInterlockedReferenceExchangeTwoThreads()
    {
        // Interlocked.CompareExchange on a reference is RhpCheckedLockCmpXchg, and the two
        // workers claim one slot with it: a claim is from null to the worker's own token, the
        // release is a plain store of null, and a worker that wins while the other holds the slot
        // has seen two "successful" exchanges for one slot. The C# read-then-write stub this
        // replaces lost that race whenever the tick landed between its read and its write.
        s_exchangeSlot = null;
        s_exchangeDoubleWins = 0;
        s_exchangeWins = 0;
        s_exchangeWorkersDone = 0;

        SysThread[] workers = new SysThread[ExchangeWorkerCount];
        for (int i = 0; i < ExchangeWorkerCount; i++)
        {
            workers[i] = new SysThread(ExchangeClaimWorker);
        }

        for (int i = 0; i < ExchangeWorkerCount; i++)
        {
            workers[i].Start();
        }

        for (int i = 0; i < ExchangeWorkerCount; i++)
        {
            Assert.True(workers[i].Join(ThrowJoinTimeoutMs), "Every exchange worker must finish");
        }

        Serial.WriteString("[Test] exchange wins: ");
        Serial.WriteNumber((uint)s_exchangeWins);
        Serial.WriteString(", double wins: ");
        Serial.WriteNumber((uint)s_exchangeDoubleWins);
        Serial.WriteString("\n");

        Assert.Equal(ExchangeWorkerCount, s_exchangeWorkersDone);
        Assert.True(s_exchangeWins > ExchangeWorkerCount, "Both workers must claim the slot many times over the run");
        Assert.Equal(0, s_exchangeDoubleWins);
    }

    private static void ExchangeClaimWorker()
    {
        // A fresh object: a null or a frozen literal would let ILC inline the exchange without the stub.
        object token = new object();
        int claims = 0;
        // Runs for ExchangeRunTicks scheduler ticks: the race needs a tick to land between the read
        // and the write of a broken exchange, so the run is sized in ticks (3 s at 100 Hz), and the
        // loop body is kept short so that window is a large share of it.
        uint start = SchedulerManager.TickCount;
        while (SchedulerManager.TickCount - start < ExchangeRunTicks)
        {
            if (Interlocked.CompareExchange(ref s_exchangeSlot, token, null) is not null)
            {
                continue;
            }

            claims++;
            // The slot is ours: it must still hold our token, and nobody else may have claimed it.
            if (!ReferenceEquals(Volatile.Read(ref s_exchangeSlot), token))
            {
                Interlocked.Increment(ref s_exchangeDoubleWins);
            }

            Volatile.Write(ref s_exchangeSlot, null);
        }

        Interlocked.Add(ref s_exchangeWins, claims);
        Interlocked.Increment(ref s_exchangeWorkersDone);
    }

    private static void TestThreadIdsUniqueAcrossConcurrentStarts()
    {
        // AllocateThreadId was a bare increment: two threads creating threads across a tick
        // could read the same id. Two workers each start a burst of threads that record the id
        // the scheduler gave them; every recorded id must be distinct.
        for (int i = 0; i < s_burstThreadIds.Length; i++)
        {
            s_burstThreadIds[i] = 0;
        }

        s_burstThreadsStarted = 0;
        s_burstWorkersDone = 0;

        SysThread[] workers = new SysThread[IdBurstWorkerCount];
        for (int i = 0; i < IdBurstWorkerCount; i++)
        {
            workers[i] = new SysThread(IdBurstWorker);
        }

        for (int i = 0; i < IdBurstWorkerCount; i++)
        {
            workers[i].Start();
        }

        for (int i = 0; i < IdBurstWorkerCount; i++)
        {
            Assert.True(workers[i].Join(ThrowJoinTimeoutMs), "Every id-burst worker must finish");
        }

        Assert.Equal(IdBurstWorkerCount, s_burstWorkersDone);
        Assert.Equal(s_burstThreadIds.Length, s_burstThreadsStarted);

        int duplicates = 0;
        for (int i = 0; i < s_burstThreadIds.Length; i++)
        {
            Assert.True(s_burstThreadIds[i] != 0, "Every burst thread must record its id");
            for (int j = i + 1; j < s_burstThreadIds.Length; j++)
            {
                if (s_burstThreadIds[i] == s_burstThreadIds[j])
                {
                    duplicates++;
                }
            }
        }

        Assert.Equal(0, duplicates);
    }

    private static void IdBurstWorker()
    {
        SysThread[] burst = new SysThread[IdBurstThreadsPerWorker];
        for (int i = 0; i < IdBurstThreadsPerWorker; i++)
        {
            burst[i] = new SysThread(RecordOwnThreadId);
        }

        for (int i = 0; i < IdBurstThreadsPerWorker; i++)
        {
            burst[i].Start();
        }

        for (int i = 0; i < IdBurstThreadsPerWorker; i++)
        {
            burst[i].Join();
        }

        Interlocked.Increment(ref s_burstWorkersDone);
    }

    private static void RecordOwnThreadId()
    {
        if (SchedulerDiagnostics.TryGetCurrentThread(SchedulerManager.GetCurrentCpuId(), out KernelThreadInfo info))
        {
            int slot = Interlocked.Increment(ref s_burstThreadsStarted) - 1;
            if (slot < s_burstThreadIds.Length)
            {
                s_burstThreadIds[slot] = info.Id;
            }
        }
    }

    private static void Thread1Worker()
    {
        Serial.WriteString("[Thread1] Started\n");
        for (int i = 0; i < WorkerIterationCount; i++)
        {
            s_thread1Counter++;
            TimerManager.Wait(WorkerStepDelayMs);
        }
        Serial.WriteString("[Thread1] Completed\n");
    }

    private static void Thread2Worker()
    {
        Serial.WriteString("[Thread2] Started\n");
        for (int i = 0; i < WorkerIterationCount; i++)
        {
            s_thread2Counter++;
            TimerManager.Wait(WorkerStepDelayMs);
        }
        Serial.WriteString("[Thread2] Completed\n");
    }

    private static void TestSpinLockWithThreads()
    {
        Serial.WriteString("[Test] Testing spinlock with threads...\n");
        s_sharedCounter = 0;
        s_testLock = new Cosmos.Kernel.Core.Scheduler.SpinLock();

        var thread1 = new global::System.Threading.Thread(SpinLockThread1Worker);
        var thread2 = new global::System.Threading.Thread(SpinLockThread2Worker);

        thread1.Start();
        thread2.Start();

        // Wait much longer for threads to complete (100 lock/unlock iterations each)
        TimerManager.Wait(LockTestInitialWaitMs);

        // Additional waiting if not complete
        for (int i = 0; i < MaxExtraWaitRetries && s_sharedCounter < ExpectedTotalIncrements; i++)
        {
            TimerManager.Wait(RetryWaitMs);
        }

        Serial.WriteString("[Test] Final counter: ");
        Serial.WriteNumber((uint)s_sharedCounter);
        Serial.WriteString("\n");

        // With proper locking, counter should be exactly 200
        Assert.Equal(ExpectedTotalIncrements, s_sharedCounter);
    }

    private static void SpinLockThread1Worker()
    {
        Serial.WriteString("[Thread1] Starting increments\n");
        for (int i = 0; i < LockIterationsPerThread; i++)
        {
            s_testLock.Acquire();
            s_sharedCounter++;
            s_testLock.Release();
        }
        Serial.WriteString("[Thread1] Done\n");
    }

    private static void SpinLockThread2Worker()
    {
        Serial.WriteString("[Thread2] Starting increments\n");
        for (int i = 0; i < LockIterationsPerThread; i++)
        {
            s_testLock.Acquire();
            s_sharedCounter++;
            s_testLock.Release();
        }
        Serial.WriteString("[Thread2] Done\n");
    }

    [ThreadStatic]
    private static int s_staticValue;
    private static volatile bool s_killVictimStarted;
    private static volatile bool s_killVictimRelease;
    private static uint s_killVictimId;

    private static void KillVictimWorker()
    {
        if (SchedulerDiagnostics.TryGetCurrentThread(SchedulerManager.GetCurrentCpuId(), out KernelThreadInfo info))
        {
            s_killVictimId = info.Id;
        }
        s_killVictimStarted = true;

        // Spin until released: the tick preempts the thread, so it sits in
        // the run queue while the main thread kills it.
        while (!s_killVictimRelease)
        {
        }
    }

    private static void TestKillQueuedThreadStopsManagedSide()
    {
        s_killVictimStarted = false;
        s_killVictimRelease = false;
        s_killVictimId = 0;

        // The victim shares the CPU Main runs on, so that it is queued while
        // Main kills it: on a compute CPU of its own it would be running, and
        // a running thread is only marked.
        using OneCpuScope oneCpu = OneCpuScope.Enter();
        SysThread victim = new(KillVictimWorker);
        victim.Start();
        for (int i = 0; i < KillVictimPollRetries && !s_killVictimStarted; i++)
        {
            TimerManager.Wait(KillVictimPollWaitMs);
        }
        Assert.True(s_killVictimStarted, "the victim must have started before it is killed");

        ThreadKillResult result = SchedulerDiagnostics.RequestKill(s_killVictimId);
        Assert.Equal((int)ThreadKillResult.Killed, (int)result, "a preempted thread sits in the run queue and is killed outright");

        // The managed thread stops with the kernel one: joiners are released
        // and the state reads Stopped, exactly as after a return from the
        // entry point. Before the reap reached the managed side, this Join
        // waited forever.
        Assert.True(victim.Join(KillJoinTimeoutMs), "Join must return once the killed thread's stop event is set");
        Assert.True((victim.ThreadState & ThreadState.Stopped) != 0, "the killed thread must read as Stopped");
        Assert.True(!victim.IsAlive, "the killed thread must not read as alive");
    }

    /// <summary>
    /// The interrupt-context scheduling entry point answers state it cannot
    /// use with a no-op. It runs on the interrupt stack with interrupts
    /// masked, where a throw has no handler to unwind to, so a CPU id past
    /// the registered count must return rather than raise.
    /// </summary>
    private static void TestScheduleFromInterruptIgnoresUnregisteredCpu()
    {
        bool threw = false;

        try
        {
            SchedulerManager.ScheduleFromInterrupt(UnregisteredCpuId, currentRsp: 0);
        }
        catch (Exception)
        {
            threw = true;
        }

        Assert.False(threw, "an unregistered CPU id must leave the interrupt path silently, not raise");
    }

    // ==================== Per-CPU block (SMP phase 1) ====================

    // The native stubs reach the block's slots by the offsets they assume (the context switch
    // staging in Interrupts.s, the ExInfo chain head in ExceptionHandling.s, the index and the
    // self pointer in CpuOps.s); the managed layout, the layout's home, must put every field at
    // the offset the stubs use.
    private static unsafe void TestPerCpuBlockLayoutMatchesNative()
    {
        PerCpuBlock block = default;
        byte* start = (byte*)&block;

        Assert.Equal(PerCpuBlockNativeSize, sizeof(PerCpuBlock), "the block is the size the stubs assume");
        Assert.Equal(PerCpuBlockNativeSize, PerCpuBlock.Size, "PerCpuBlock.Size is that size");
        Assert.Equal(PerCpuSelfOffset, (int)((byte*)&block.Self - start), "Self");
        Assert.Equal(PerCpuCpuIndexOffset, (int)((byte*)&block.CpuIndex - start), "CpuIndex");
        Assert.Equal(PerCpuHardwareIdOffset, (int)((byte*)&block.HardwareId - start), "HardwareId");
        Assert.Equal(PerCpuSwitchTargetSpOffset, (int)((byte*)&block.SwitchTargetSp - start), "SwitchTargetSp");
        Assert.Equal(PerCpuSwitchIsNewThreadOffset, (int)((byte*)&block.SwitchIsNewThread - start), "SwitchIsNewThread");
        Assert.Equal(PerCpuTempIsNewThreadOffset, (int)((byte*)&block.TempIsNewThread - start), "TempIsNewThread");
        Assert.Equal(PerCpuLastErrorCodeOffset, (int)((byte*)&block.LastErrorCode - start), "LastErrorCode");
        Assert.Equal(PerCpuCurrentExInfoHeadOffset, (int)((byte*)&block.CurrentExInfoHead - start), "CurrentExInfoHead");
        Assert.Equal(PerCpuBootStackTopOffset, (int)((byte*)&block.BootStackTop - start), "BootStackTop");
        Assert.Equal(PerCpuOnlineOffset, (int)((byte*)&block.Online - start), "Online");
        Assert.Equal(PerCpuStoppedOffset, (int)((byte*)&block.Stopped - start), "Stopped");
        Assert.Equal(PerCpuGicRedistributorBaseOffset, (int)((byte*)&block.GicRedistributorBase - start), "GicRedistributorBase");
        Assert.Equal(PerCpuSwitchPrevOnCpuOffset, (int)((byte*)&block.SwitchPrevOnCpu - start), "SwitchPrevOnCpu");
        Assert.Equal(PerCpuCollectorLockDepthOffset, (int)((byte*)&block.CollectorLockDepth - start), "CollectorLockDepth");
    }

    // Core's library initializer installs block 0 on the boot CPU, the first managed code the
    // boot runs: the CPU index the scheduler indexes its state by, the staging the stubs consume
    // and the block's own address all come from there. Main is on CPU 0 for the cell (see
    // BeforeRun), so the running CPU's block is the boot CPU's.
    private static unsafe void TestPerCpuBlockBootCpuIsIndexZero()
    {
        ref PerCpuBlock block = ref PerCpuBlock.Current;

        Assert.Equal(0, (int)block.CpuIndex, "the boot CPU is index 0");
        Assert.Equal(0, (int)SchedulerManager.GetCurrentCpuId(), "GetCurrentCpuId reads the block's index");
        Assert.Equal(0, (int)PerCpuBlock.CurrentIndex, "CurrentIndex reads the block's index");
        Assert.True(block.Self == (nuint)Unsafe.AsPointer(ref block), "Self is the block's own address");
        Assert.True(Unsafe.AreSame(ref block, ref PerCpuBlock.At(0)), "the running CPU's block is block 0 of the table");
        Assert.True(block.Online == 1, "the boot CPU is online");
        Assert.True(block.SwitchTargetSp == 0, "no context switch is staged while a thread runs");

        // Past the machine's CPUs the table is untouched: on the bare cell block 1 is the
        // first such block, on the smp4 cell block 4.
        uint cpuCount = SchedulerManager.CpuCount;
        Assert.True(PerCpuBlock.At(cpuCount).Online == 0 && PerCpuBlock.At(cpuCount).CpuIndex == 0, "the block past the last CPU is not installed");
    }

    // The boot CPU started every application processor the bootloader listed before the
    // drivers came up (SMP phase 2): each one's block carries its index, its own address, the
    // ExInfo chain head of its idle thread and the top of the boot stack it runs on, and
    // reports online. The scheduler has a state and an idle thread per CPU, the idle thread
    // being each CPU's current thread while nothing is placed on it: Main is on CPU 0 for the
    // cell (see BeforeRun), and the application processor it left is back on its idle thread.
    private static unsafe void TestPerCpuBlockApplicationProcessorsOnline()
    {
        uint cpuCount = SchedulerManager.CpuCount;
        Assert.Equal(Smp4CpuCount, cpuCount, "the scheduler counts the CPUs the bootloader listed");

        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            ref PerCpuBlock block = ref PerCpuBlock.At(cpu);
            PerCpuState? state = SchedulerManager.GetCpuState(cpu);

            Assert.True(block.Online == 1, "the application processor reported online");
            Assert.Equal(cpu, (uint)block.CpuIndex, "the block carries the CPU's index");
            Assert.True(block.Self == (nuint)Unsafe.AsPointer(ref block), "Self is the block's own address");
            Assert.True(block.BootStackTop != 0, "the block carries the top of the CPU's boot stack");
            Assert.True(block.BootStackTop != PerCpuBlock.At(0).BootStackTop, "each CPU boots on a stack of its own");
            Assert.True(block.SwitchTargetSp == 0, "no context switch is staged on an idle CPU");
            Assert.True(state is not null && state.IdleThread is not null, "the CPU has a state and an idle thread");
            Assert.True(state!.CurrentThread == state.IdleThread, "nothing is placed on the CPU: its idle thread is current");
            Assert.True(state.IdleThread!.CpuId == cpu && state.IdleThread.IsIdle, "the idle thread is the CPU's own");
            Assert.True(block.CurrentExInfoHead == state.IdleThread.ExInfoHeadSlot, "the block points at the idle thread's ExInfo chain head");
            Assert.True(block.HardwareId != PerCpuBlock.At(0).HardwareId, "the controller identity differs from the boot CPU's");
        }
    }

    // Every application processor runs its own timer and takes the scheduler tick on it: its
    // per-CPU count advances while CPU 0's does, and CPU 0's count, the thread clock, keeps
    // the pace of one CPU.
    private static void TestPerCpuBlockApplicationProcessorsTick()
    {
        uint cpuCount = SchedulerManager.CpuCount;
        uint[] before = new uint[cpuCount];
        for (uint cpu = 0; cpu < cpuCount; cpu++)
        {
            before[cpu] = SchedulerManager.GetCpuState(cpu)!.TickCount;
        }

        uint globalBefore = SchedulerManager.TickCount;
        int polls = 0;
        while (SchedulerManager.TickCount - globalBefore < ApTickWindowTicks && polls < ApTickWindowPolls)
        {
            SysThread.Sleep(FlagPollIntervalMs);
            polls++;
        }

        uint globalTicks = SchedulerManager.TickCount - globalBefore;
        Assert.True(globalTicks >= ApTickWindowTicks, "CPU 0's ticks passed the window");
        Assert.Equal(globalTicks, SchedulerManager.GetCpuState(0)!.TickCount - before[0], "the thread clock is CPU 0's count");

        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            uint ticks = SchedulerManager.GetCpuState(cpu)!.TickCount - before[cpu];
            Serial.WriteString("[Threading] CPU ");
            Serial.WriteNumber(cpu);
            Serial.WriteString(" ticked ");
            Serial.WriteNumber(ticks);
            Serial.WriteString(" times across ");
            Serial.WriteNumber(globalTicks);
            Serial.WriteString(" of CPU 0's\n");

            // A lower bound only: the counters start at different instants and TCG runs the
            // CPUs on host threads it schedules as it likes, so the two counts drift. Half the
            // window separates a ticking CPU from a dead one.
            Assert.True(ticks >= ApTickWindowTicks / 2, "the application processor's timer ticks on its own");
        }
    }

    // ===== The mechanism across CPUs (SMP phase 3a) =====
    // Main is on CPU 0 for these cells (see BeforeRun), where it ran before it had a thread of
    // its own: what it signals and releases crosses to another CPU.
    // A worker starts on CPU 0, parks, and is pinned to another CPU through its CPU set (SMP
    // phase 3b): parked, it moves at once; the wake then goes to that CPU by interrupt and the
    // worker runs there. It parks again once it has reported in, and comes back to CPU 0 the
    // same way before it exits: the cells prove the move each way. The worker touches statics
    // only while it is away, so that what it reports is read on CPU 0 without a lock; it may
    // allocate there since the collector stops every CPU (SMP phase 4).
    private static Cosmos.Kernel.Core.Scheduler.InterruptEvent? s_crossCpuGate;
    private static Cosmos.Kernel.Core.Scheduler.InterruptEvent? s_crossCpuRelease;
    private static Cosmos.Kernel.Core.Scheduler.Mutex? s_crossCpuMutex;
    private static SchedulerThread? s_crossCpuThread;
    private static volatile uint s_crossCpuSeenCpu;
    private static volatile bool s_crossCpuReported;
    private static volatile bool s_crossCpuDone;

    [MemberNotNull(nameof(s_crossCpuGate), nameof(s_crossCpuRelease), nameof(s_crossCpuMutex))]
    private static void ResetCrossCpu()
    {
        s_crossCpuGate = new Cosmos.Kernel.Core.Scheduler.InterruptEvent();
        s_crossCpuRelease = new Cosmos.Kernel.Core.Scheduler.InterruptEvent();
        s_crossCpuMutex = new Cosmos.Kernel.Core.Scheduler.Mutex();
        s_crossCpuThread = null;
        s_crossCpuSeenCpu = 0;
        s_crossCpuReported = false;
        s_crossCpuDone = false;
    }

    // Reports the CPU this code runs on and parks until main brings the thread home.
    private static void CrossCpuReportAndPark()
    {
        s_crossCpuSeenCpu = SchedulerManager.GetCurrentCpuId();
        s_crossCpuReported = true;
        s_crossCpuRelease!.Wait();
        s_crossCpuDone = true;
    }

    private static void CrossCpuEventWorker()
    {
        s_crossCpuThread = CurrentSchedulerThread();
        s_crossCpuGate!.Wait();
        CrossCpuReportAndPark();
    }

    private static void CrossCpuMutexWorker()
    {
        s_crossCpuThread = CurrentSchedulerThread();
        s_crossCpuMutex!.Acquire();
        s_crossCpuMutex.Release();
        CrossCpuReportAndPark();
    }

    // Pins the worker to `cpu` once it has reported in: a parked worker moves at once, a
    // running one on the next interrupt exit of its CPU, so the CPU is polled afterwards.
    private static void MoveWorker(uint cpu)
    {
        SchedulerThread? thread = null;
        for (int i = 0; i < FlagPollRetries && thread is null; i++)
        {
            thread = s_crossCpuThread;
            if (thread is null)
            {
                TimerManager.Wait(FlagPollIntervalMs);
            }
        }

        Assert.True(thread is not null, "the worker reported its control block");
        MoveThread(thread!, cpu);
    }

    private static void MoveThread(SchedulerThread thread, uint cpu)
    {
        SchedulerManager.SetAffinity(thread, CpuSet.Single(cpu));
        for (int i = 0; i < FlagPollRetries && thread.CpuId != cpu; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }

        Assert.Equal(cpu, thread.CpuId, "the pinned worker is assigned to that CPU");
    }

    // Waits for the worker's report from the other CPU, brings it back to CPU 0 and lets it exit.
    private static void FinishCrossCpuWorker(SysThread worker)
    {
        for (int i = 0; i < FlagPollRetries && !s_crossCpuReported; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }

        Assert.True(s_crossCpuReported, "the worker ran after its wake");
        Assert.Equal(CrossCpuTarget, s_crossCpuSeenCpu, "the worker ran on the CPU it was moved to");
        Assert.Equal(CrossCpuTarget, s_crossCpuThread!.CpuId, "the worker is assigned to that CPU");

        MoveWorker(0);
        s_crossCpuRelease!.Signal();
        Assert.True(worker.Join(ThrowJoinTimeoutMs), "the worker exits once released on CPU 0");
        Assert.True(s_crossCpuDone, "the worker ran to its end");
    }

    // A thread parked on an interrupt event and moved to another CPU runs there when the
    // event is signalled from CPU 0: the wake queues it on that CPU and sends the reschedule
    // interrupt, whose exit switches to it. Before phase 3a a wake only set the caller's own
    // reschedule request, and a thread queued on another CPU waited for that CPU's next tick,
    // or forever on a CPU halted in its idle loop.
    private static void TestInterruptEventWakesThreadOnOtherCpu()
    {
        ResetCrossCpu();
        SysThread worker = new(CrossCpuEventWorker);
        worker.Start();

        MoveWorker(CrossCpuTarget);
        s_crossCpuGate.Signal();
        FinishCrossCpuWorker(worker);
    }

    // The mutex hand-off across CPUs: the waiter parks on CPU 0, moves, and the release on
    // CPU 0 hands it the mutex and wakes it on the other CPU, where it owns the mutex.
    private static void TestMutexCrossCpuHandoff()
    {
        ResetCrossCpu();
        s_crossCpuMutex.Acquire();
        SysThread worker = new(CrossCpuMutexWorker);
        worker.Start();

        MoveWorker(CrossCpuTarget);
        s_crossCpuMutex.Release();
        FinishCrossCpuWorker(worker);
    }

    // ===== A policy swap while the other CPUs run threads =====
    private static uint[]? s_swapCounters;
    private static volatile bool s_swapStop;

    // Spins on the CPU it woke on, counting in its CPU's slot; statics only (see above).
    private static void SwapSpinner()
    {
        s_crossCpuThread = CurrentSchedulerThread();
        s_crossCpuGate!.Wait();

        uint cpu = SchedulerManager.GetCurrentCpuId();
        uint[] counters = s_swapCounters!;
        while (!s_swapStop)
        {
            Interlocked.Increment(ref counters[cpu]);
        }

        s_crossCpuRelease!.Wait();
    }

    private static uint SwapCounter(uint cpu)
    {
        return Volatile.Read(ref s_swapCounters![cpu]);
    }

    // SetScheduler stops every other CPU for the swap: a spinner on each of them keeps
    // counting after the swap in each direction, under the incoming policy. Without the stop,
    // a tick on another CPU would reach a run structure the incoming policy has not built yet.
    private static void TestSetSchedulerSwapsWhileOtherCpusRun()
    {
        uint cpuCount = SchedulerManager.CpuCount;
        ResetCrossCpu();
        s_swapCounters = new uint[cpuCount];
        s_swapStop = false;

        // One spinner per application processor, moved there one at a time: each parks on the
        // gate on CPU 0, moves, and is the only waiter the signal can wake.
        SysThread[] spinners = new SysThread[cpuCount];
        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            s_crossCpuThread = null;
            spinners[cpu] = new SysThread(SwapSpinner);
            spinners[cpu].Start();
            MoveWorker(cpu);
            s_crossCpuGate.Signal();
            for (int i = 0; i < FlagPollRetries && SwapCounter(cpu) == 0; i++)
            {
                TimerManager.Wait(FlagPollIntervalMs);
            }

            Assert.True(SwapCounter(cpu) > 0, "the spinner counts on its CPU");
        }

        RoundRobinScheduler roundRobin = new();
        AssertSpinnersAdvanceAcrossSwap(roundRobin, cpuCount, "Round-Robin");
        Cosmos.Kernel.Core.Scheduler.Stride.StrideScheduler stride = new();
        AssertSpinnersAdvanceAcrossSwap(stride, cpuCount, "Stride");

        // Home and release: each spinner parks on its CPU once stopped, moves back and exits on
        // CPU 0; a release wakes one waiter, so one per spinner.
        s_swapStop = true;
        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            SchedulerThread? thread = null;
            for (int i = 0; i < FlagPollRetries && thread is null; i++)
            {
                thread = FindBlockedThreadOn(cpu);
                if (thread is null)
                {
                    TimerManager.Wait(FlagPollIntervalMs);
                }
            }

            Assert.True(thread is not null, "the stopped spinner parked on its CPU");
            MoveThread(thread!, 0);
        }

        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            s_crossCpuRelease.Signal();
        }

        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            Assert.True(spinners[cpu].Join(ThrowJoinTimeoutMs), "the spinner exits once released on CPU 0");
        }
    }

    private static void AssertSpinnersAdvanceAcrossSwap(IScheduler policy, uint cpuCount, string name)
    {
        uint[] before = new uint[cpuCount];
        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            before[cpu] = SwapCounter(cpu);
        }

        SchedulerManager.SetScheduler(policy);
        Assert.True(ReferenceEquals(SchedulerManager.Current, policy), "the policy is installed");
        TimerManager.Wait(SwapSampleWindowMs);

        for (uint cpu = 1; cpu < cpuCount; cpu++)
        {
            Serial.WriteString("[Threading] CPU ");
            Serial.WriteNumber(cpu);
            Serial.WriteString(" spun ");
            Serial.WriteNumber(SwapCounter(cpu) - before[cpu]);
            Serial.WriteString(" times after the swap to ");
            Serial.WriteString(name);
            Serial.WriteString("\n");
            Assert.True(SwapCounter(cpu) != before[cpu], "the spinner keeps running under the incoming policy");
        }
    }

    // The registered thread parked on `cpu`, or null. The spinners share one event and the
    // gate's FIFO decides which one each signal woke, so the thread on a CPU is found by its
    // assignment, not remembered.
    private static SchedulerThread? FindBlockedThreadOn(uint cpu)
    {
        SchedulerThread?[]? threads = SchedulerManager.Threads;
        if (threads is null)
        {
            return null;
        }

        for (int i = 0; i < threads.Length; i++)
        {
            SchedulerThread? thread = threads[i];
            if (thread is not null && !thread.IsIdle && thread.CpuId == cpu && thread.State == SchedulerThreadState.Blocked)
            {
                return thread;
            }
        }

        return null;
    }

    // The bootloader stack whose top a CPU captured at its entry and its block carries is the
    // boot code's and then that CPU's idle thread's. Main runs on a thread of its own (SMP
    // phase 5b, CosmosOS/Cosmos#3344), on a stack the kernel allocated: BeforeRun's live stack
    // pointer lies in that stack and outside every CPU's boot stack. While Main ran on CPU 0's
    // idle thread it lay below block 0's top, within the boot stack's size.
    private static void TestPerCpuBlockBootStackTopIsNotMainStack()
    {
        SchedulerThread? main = SchedulerManager.CurrentThread;
        Assert.True(main is not null && !main.IsIdle, "BeforeRun runs on a thread, not on a CPU's idle thread");
        Assert.True(ReferenceEquals(main, SchedulerManager.MainThread), "the one the scheduler knows as the main thread");

        nuint sp = ContextSwitchNative.GetSp();
        Assert.True(main!.StackBase != 0 && sp >= main.StackBase && sp < main.StackBase + main.StackSize,
            "the main thread's stack pointer lies in the stack the kernel allocated for it");

        uint cpuCount = SchedulerManager.CpuCount;
        for (uint cpu = 0; cpu < cpuCount; cpu++)
        {
            nuint top = PerCpuBlock.At(cpu).BootStackTop;
            SchedulerThread? idle = SchedulerManager.GetCpuState(cpu)?.IdleThread;
            Assert.True(top != 0, "the block carries the boot stack top its CPU captured");
            Assert.True(sp >= top || top - sp > BootStack.Size, "the main thread's stack pointer lies outside that boot stack");
            Assert.True(idle is not null && idle.StackBase == 0, "the CPU's idle thread has no stack of its own: it runs on the boot stack");
        }

        // BootStack.Top reads the block of the CPU its caller runs on. Masked, so that Main
        // stays on one CPU across the two reads.
        nuint bootStackTop;
        nuint blockTop;
        using (InternalCpu.DisableInterruptsScope())
        {
            bootStackTop = BootStack.Top;
            blockTop = PerCpuBlock.Current.BootStackTop;
        }

        Assert.True(bootStackTop == blockTop, "BootStack.Top reads the block");
    }

    private static nuint s_workerSeenExInfoHead;
    private static nuint s_workerOwnExInfoSlot;

    // The chain head the running CPU's block points at. Masked: Main runs on a thread the
    // scheduler may move between two compute CPUs (SMP phase 5b), and moved between the read
    // of the block's address and the read of its field it would name the chain head of
    // whatever the CPU it left runs now.
    private static nuint CurrentExInfoHead()
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            return PerCpuBlock.Current.CurrentExInfoHead;
        }
    }

    // The exception stubs find the running thread's ExInfo chain head through the block's
    // CurrentExInfoHead: the scheduler points it at the thread it switches to, so each thread
    // sees its own slot there, and the boot code's chain head is no longer the head once a
    // thread is current.
    private static unsafe void TestPerCpuBlockExInfoHeadFollowsCurrentThread()
    {
        SchedulerThread main = SchedulerManager.CurrentThread!;
        nuint bootSlot = ExceptionHelper.BootExInfoHeadSlot;

        Assert.True(CurrentExInfoHead() == main.ExInfoHeadSlot, "on the main thread the block points at the main thread's chain head");
        Assert.True(CurrentExInfoHead() != bootSlot, "once a thread is current the boot code's chain head is no longer the head");

        s_workerSeenExInfoHead = 0;
        s_workerOwnExInfoSlot = 0;
        SysThread worker = new SysThread(() =>
        {
            // Masked: the worker runs on a compute CPU of the scheduler's
            // choice, and moved between the two reads it would compare its
            // own slot with the block of the CPU it left.
            using (InternalCpu.DisableInterruptsScope())
            {
                s_workerOwnExInfoSlot = SchedulerManager.CurrentThread!.ExInfoHeadSlot;
                s_workerSeenExInfoHead = PerCpuBlock.Current.CurrentExInfoHead;
            }
        });
        worker.Start();
        Assert.True(worker.Join(ThrowJoinTimeoutMs), "the worker must finish");
        // Join returns once the worker's exit callback signals it, before OnThreadExit takes
        // the worker's tickets back out of the Stride total: the grace wait lets that exit
        // finish inside this cell, not in a later cell that compares TotalTickets.
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.True(s_workerOwnExInfoSlot != 0 && s_workerSeenExInfoHead == s_workerOwnExInfoSlot, "on the worker the block points at the worker's chain head");
        Assert.True(s_workerOwnExInfoSlot != main.ExInfoHeadSlot, "two threads, two chain heads");
        Assert.True(CurrentExInfoHead() == main.ExInfoHeadSlot, "back on the main thread the block points at its chain head again");
    }

    // A throw links its ExInfo into the chain the block points at, a catch that ends it unlinks
    // it, and a rethrow reads the exception from the same head: the three stubs agree on where
    // the chain is, and leave it empty once the catches are done.
    private static unsafe void TestPerCpuBlockExInfoChainEmptyAfterCatch()
    {
        // The slot is the thread's own: read once, it stays the head wherever Main runs next.
        nuint* head = (nuint*)CurrentExInfoHead();
        Assert.True(*head == 0, "no throw is in flight before the cell");

        bool rethrown = false;
        bool linkedInCatch = false;
        try
        {
            try
            {
                throw new InvalidOperationException("per-CPU chain");
            }
            catch (InvalidOperationException)
            {
                linkedInCatch = *head != 0;
                throw;
            }
        }
        catch (InvalidOperationException e) when (e.Message == "per-CPU chain")
        {
            rethrown = true;
        }

        Assert.True(linkedInCatch, "inside the catch the throw's ExInfo is the chain head");
        Assert.True(rethrown, "the rethrow found its exception at the chain head");
        Assert.True(*head == 0, "the catch funclet unlinked the throws it ended");
    }

    // Thread.GetCurrentProcessorId reaches SystemNative_SchedGetCpu, which reads the block of
    // the CPU its caller runs on: for Main a compute CPU, CPU 0 when the machine has no other
    // and never CPU 0 when it has (SMP phase 5b). The first call is made unmasked, since it
    // runs CoreLib's one-time speed check of the call; the pair is read masked, so that Main
    // stays on one CPU across the two reads.
    private static void TestThreadGetCurrentProcessorIdIsRunningCpu()
    {
        SysThread.GetCurrentProcessorId();

        int processorId;
        uint blockIndex;
        using (InternalCpu.DisableInterruptsScope())
        {
            processorId = SysThread.GetCurrentProcessorId();
            blockIndex = PerCpuBlock.CurrentIndex;
        }

        Assert.Equal((int)blockIndex, processorId, "SchedGetCpu reports the index of the running CPU's block");
        Assert.True(Sys.Threading.KernelCpus.Compute.Contains(blockIndex), "Main runs on a compute CPU");
        Assert.True(SchedulerManager.CpuCount == 1 ? processorId == 0 : processorId != 0, "CPU 0 when it is the only CPU, another one otherwise");
    }

    private static void TestThreadStatics()
    {
        int secondThreadValue = 0;
        s_staticValue = 18;

        SysThread thread = new SysThread(() =>
        {
            s_staticValue = 42;
            secondThreadValue = s_staticValue;
        });

        thread.Start();

        TimerManager.Wait(ThreadStaticsWaitMs); // Wait 10ms for the thread to finish.

        Assert.Equal(18, s_staticValue);
        Assert.Equal(42, secondThreadValue);
    }

    // ==================== ThreadPool / Task / Async-Await Tests ====================

    private static volatile bool s_threadPoolExecuted;

    private static void TestThreadPoolQueueUserWorkItem()
    {
        Serial.WriteString("[Test] Testing ThreadPool.QueueUserWorkItem...\n");
        s_threadPoolExecuted = false;

        ThreadPool.QueueUserWorkItem(_ => { s_threadPoolExecuted = true; });

        for (int i = 0; i < TaskPollRetries && !s_threadPoolExecuted; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(s_threadPoolExecuted, "ThreadPool work item should execute");
    }

    private static void TestTaskFromResult()
    {
        Task<int> t = Task.FromResult(42);
        Assert.True(t.IsCompleted, "Task.FromResult should be already completed");
        Assert.Equal(42, t.Result, "Task.FromResult should expose the value via .Result");
    }

    private static void TestTaskRunExecutesAction()
    {
        Serial.WriteString("[Test] Testing Task.Run with Action...\n");
        bool ran = false;

        Task t = Task.Run(() => { ran = true; });

        for (int i = 0; i < TaskPollRetries && !t.IsCompleted; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(t.IsCompleted, "Task.Run task should reach completion");
        Assert.True(ran, "Task.Run delegate should have executed");
    }

    private static void TestTaskRunReturnsResult()
    {
        Serial.WriteString("[Test] Testing Task.Run<int>...\n");
        Task<int> t = Task.Run(() => 7 * 6);

        for (int i = 0; i < TaskPollRetries && !t.IsCompleted; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(t.IsCompleted, "Task<int>.Run task should reach completion");
        Assert.Equal(42, t.Result, "Task<int>.Run should return computed value");
    }

    private static async Task<int> AsyncReturnsValue()
    {
        await Task.CompletedTask;
        return 42;
    }

    private static void TestAsyncCompletedTask()
    {
        Serial.WriteString("[Test] Testing async method with awaited completed task...\n");
        Task<int> t = AsyncReturnsValue();

        for (int i = 0; i < TaskPollRetries && !t.IsCompleted; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(t.IsCompleted, "Async method should complete");
        Assert.Equal(42, t.Result, "Async method should return 42 via await");
    }

    private static async Task<int> AsyncAwaitsTaskRun()
    {
        return await Task.Run(() => 21 + 21);
    }

    private static void TestAsyncAwaitsTaskRun()
    {
        Serial.WriteString("[Test] Testing async method awaiting Task.Run...\n");
        Task<int> t = AsyncAwaitsTaskRun();

        for (int i = 0; i < TaskPollRetries && !t.IsCompleted; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(t.IsCompleted, "Async method awaiting Task.Run should complete");
        Assert.Equal(42, t.Result, "Awaited Task.Run should yield 42");
    }

    private static async Task<int> InnerAsync(int x)
    {
        await Task.CompletedTask;
        return x + 1;
    }

    private static async Task<int> OuterAsync()
    {
        int a = await InnerAsync(10);
        int b = await InnerAsync(31);
        return a + b;
    }

    private static void TestAsyncChain()
    {
        Serial.WriteString("[Test] Testing async chain composition...\n");
        Task<int> t = OuterAsync();

        for (int i = 0; i < TaskPollRetries && !t.IsCompleted; i++)
        {
            TimerManager.Wait(TaskPollIntervalMs);
        }

        Assert.True(t.IsCompleted, "Chained async method should complete");
        Assert.Equal(43, t.Result, "Async chain (10+1) + (31+1) should equal 43");
    }

    // ==================== Delegate Tests ====================

    // --- Basic invocation ---

    private static void TestDelegateActionBasicInvoke()
    {
        bool invoked = false;
        Action action = () => { invoked = true; };
        action();
        Assert.True(invoked, "Action delegate should set invoked flag when called");
    }

    private static void TestDelegateFuncReturnsValue()
    {
        Func<int> getAnswer = () => 42;
        int result = getAnswer();
        Assert.Equal(42, result, "Func<int> should return 42");
    }

    private static void TestDelegateActionWithParameter()
    {
        int received = 0;
        Action<int> action = (x) => { received = x; };
        action(99);
        Assert.Equal(99, received, "Action<int> should receive and store the parameter");
    }

    private static void TestDelegateFuncTransform()
    {
        Func<int, int> doubler = x => x * 2;
        int result = doubler(21);
        Assert.Equal(42, result, "Func<int,int> should double the input");
    }

    // --- Custom delegate types ---

    private static void TestDelegateCustomVoid()
    {
        bool called = false;
        VoidDelegate d = () => { called = true; };
        d();
        Assert.True(called, "Custom void delegate should be invoked");
    }

    private static void TestDelegateCustomWithReturn()
    {
        BinaryIntDelegate add = (a, b) => a + b;
        int result = add(10, 32);
        Assert.Equal(42, result, "Custom BinaryIntDelegate should add the two parameters");
    }

    // --- Static and instance method delegates ---

    private static int StaticMultiply(int x, int y) => x * y;

    private static void TestDelegateStaticMethod()
    {
        Func<int, int, int> multiply = StaticMultiply;
        int result = multiply(6, 7);
        Assert.Equal(42, result, "Delegate bound to static method should compute 6*7=42");
    }

    private class DelegateAccumulator
    {
        public int Total { get; private set; }
        public void Add(int value) => Total += value;
    }

    private static void TestDelegateInstanceMethod()
    {
        var accumulator = new DelegateAccumulator();
        Action<int> add = accumulator.Add;
        add(10);
        add(32);
        Assert.Equal(42, accumulator.Total, "Instance method delegate should accumulate values into the bound object");
    }

    // --- Multicast delegates ---

    private static void TestDelegateMulticastBothCalled()
    {
        int callCount = 0;
        Action a = () => { callCount++; };
        Action b = () => { callCount++; };
        Action combined = a + b;
        combined();
        Assert.Equal(2, callCount, "Multicast delegate should invoke both handlers");
    }

    private static void TestDelegateMulticastOrder()
    {
        // Verify that multicast delegates invoke handlers in registration order
        int[] log = new int[3];
        int index = 0;

        Action first = () => { log[index] = 1; index++; };
        Action second = () => { log[index] = 2; index++; };
        Action third = () => { log[index] = 3; index++; };

        Action combined = first + second + third;
        combined();

        Assert.Equal(1, log[0], "First handler should be invoked first");
        Assert.Equal(2, log[1], "Second handler should be invoked second");
        Assert.Equal(3, log[2], "Third handler should be invoked third");
    }

    private static void TestDelegateMulticastRemove()
    {
        int callCount = 0;
        Action a = () => { callCount++; };
        Action b = () => { callCount += 10; };

        Action combined = a + b;
        combined -= b;
        combined();

        // Only 'a' should remain: callCount == 1, not 11
        Assert.Equal(1, callCount, "After removing handler b, only handler a should fire");
    }

    private static void TestDelegateMulticastGetInvocationList()
    {
        Action a = () => { };
        Action b = () => { };
        Action c = () => { };

        Action combined = a + b + c;
        Delegate[] list = combined.GetInvocationList();

        Assert.Equal(3, list.Length, "GetInvocationList should return 3 delegates after combining three");
    }

    // --- Closures ---

    private static void TestDelegateClosureCapturesLocal()
    {
        int x = 10;
        Func<int> getX = () => x;
        int result = getX();
        Assert.Equal(10, result, "Closure should capture the local variable value at invocation time");
    }

    private static void TestDelegateClosureMutableCapture()
    {
        // Lambda mutates the captured variable; outer scope sees the change
        int counter = 0;
        Action increment = () => { counter++; };

        increment();
        increment();
        increment();

        Assert.Equal(3, counter, "Closure should mutate the captured variable; outer scope should see 3");
    }

    private static void TestDelegateClosureSharedCapture()
    {
        // Two distinct lambdas capturing the same local variable share the same closure slot
        int shared = 0;
        Action addTen = () => { shared += 10; };
        Action addFive = () => { shared += 5; };

        addTen();
        addFive();

        Assert.Equal(15, shared, "Both closures sharing a captured variable should both modify it (10 + 5 = 15)");
    }

    // --- Null delegate ---

    private static void TestDelegateNullSafeInvoke()
    {
        // ?. on a null delegate must not throw; it's a no-op
        Action? nullDelegate = null;
        nullDelegate?.Invoke();
        // Reaching here without a fault means the test passes
        Assert.True(true, "Null?.Invoke() should be a safe no-op and not fault");
    }

    // --- Delegate equality ---

    private static void DelegateEqualityTarget1() { }
    private static void DelegateEqualityTarget2() { }

    private static void TestDelegateEqualitySameMethod()
    {
        // Two delegates wrapping the same static method must compare equal
        Action a = DelegateEqualityTarget1;
        Action b = DelegateEqualityTarget1;
        Assert.True(a == b, "Delegates wrapping the same static method should be equal");
    }

    private static void TestDelegateEqualityDifferentMethod()
    {
        // Delegates wrapping different methods must compare unequal
        Action a = DelegateEqualityTarget1;
        Action b = DelegateEqualityTarget2;
        Assert.True(a != b, "Delegates wrapping different methods should not be equal");
    }

    // --- Delegate as parameter and return value ---

    private static int ApplyTransform(int value, Func<int, int> transform)
    {
        return transform(value);
    }

    private static void TestDelegateAsParameter()
    {
        Func<int, int> square = x => x * x;
        int result = ApplyTransform(7, square);
        Assert.Equal(49, result, "Delegate passed as parameter should be invoked: 7*7=49");
    }

    private static Func<int, int> CreateAdder(int amount)
    {
        return x => x + amount;
    }

    private static void TestDelegateAsReturnValue()
    {
        // CreateAdder captures 'amount' in a closure and returns the delegate
        Func<int, int> addTen = CreateAdder(10);
        int result = addTen(32);
        Assert.Equal(42, result, "Factory-returned delegate should close over 'amount': 32+10=42");
    }

    // --- Generic delegates with value types ---

    private static void TestDelegateGenericValueType()
    {
        Func<long, long> negate = x => -x;
        long result = negate(42L);
        Assert.Equal(-42L, result, "Generic Func<long,long> should negate the input");
    }

    // --- Predicate<T> ---

    private static void TestDelegatePredicate()
    {
        Predicate<int> isEven = x => (x % 2) == 0;

        Assert.True(isEven(4), "Predicate: 4 should be even");
        Assert.False(isEven(7), "Predicate: 7 should be odd");
        Assert.True(isEven(0), "Predicate: 0 should be even");
        Assert.False(isEven(1), "Predicate: 1 should be odd");
    }

    // --- Comparison<T> ---

    private static void TestDelegateComparison()
    {
        // Descending comparator: larger value sorts first
        Comparison<int> descending = (a, b) => b - a;

        // a=5, b=3 → b-a = -2 < 0 → a (5) comes before b (3) in descending order ✓
        int result = descending(5, 3);
        Assert.True(result < 0, "Descending comparison: compare(5,3) should be negative (5 before 3)");

        result = descending(3, 5);
        Assert.True(result > 0, "Descending comparison: compare(3,5) should be positive (3 after 5)");

        result = descending(4, 4);
        Assert.Equal(0, result, "Descending comparison: compare(4,4) should be zero (equal)");
    }

    // --- Delegate chaining / composition ---

    private static void TestDelegateChaining()
    {
        Func<int, int> addOne = x => x + 1;
        Func<int, int> multiplyByThree = x => x * 3;

        // Manual pipeline: (13 + 1) * 3 = 42
        Func<int, int> pipeline = x => multiplyByThree(addOne(x));
        int result = pipeline(13);
        Assert.Equal(42, result, "Composed pipeline (13+1)*3 should equal 42");
    }

    // --- Event-style multicast pattern ---

    private static void TestDelegateEventPattern()
    {
        int eventFireCount = 0;
        string? lastEventData = null;

        // Simulate an event using a nullable multicast delegate
        Action<string>? handlers = null;

        // Subscribe two handlers
        handlers += (data) => { eventFireCount++; lastEventData = data; };
        handlers += (_) => { eventFireCount++; };

        // Fire the event
        handlers?.Invoke("hello");

        Assert.Equal(2, eventFireCount, "Both event handlers should fire");
        Assert.Equal("hello", lastEventData, "First handler should receive the event payload");
    }

    // ==================== Scheduling-Policy Tests ====================
    // Stride is the boot default; RoundRobinScheduler.cs implements the
    // plugging guide's Round-Robin sketch over the public seam, exactly as a
    // user kernel would. The cells below validate Stride's proportional
    // share, the live Stride -> Round-Robin switch, Round-Robin's semantics
    // (FIFO first-runs, quantum preemption, equal shares, priority ignored,
    // run-queue membership), and the switch back. Both swaps happen at
    // quiescent points (every worker of the previous cells has exited), so
    // no thread is parked or queued across the policy change.

    private static RoundRobinScheduler? s_roundRobin;

    // Two measured CPU-bound spinners (the proportional-share/equal-share cells)
    private static volatile bool s_spinGo;
    private static volatile bool s_spinStop;
    private static volatile bool s_spinAReady, s_spinBReady;
    private static volatile bool s_spinADone, s_spinBDone;
    private static SchedulerThread? s_spinAThread, s_spinBThread;
    // Written by each worker before its volatile done flag; read by main after it.
    private static ulong s_spinACount, s_spinBCount;
    private static long s_observedPriorityA, s_observedPriorityB;

    // Through the manager's own lookup, which a move between CPUs cannot
    // split: the CPU's index and then that CPU's current thread, read in two
    // steps by a worker an idle CPU may pull in between, would name the
    // thread its old CPU runs now.
    private static SchedulerThread? CurrentSchedulerThread()
    {
        return SchedulerManager.CurrentThread;
    }

    /// <summary>
    /// Keeps Main and the threads it starts on one CPU, the one Main runs on
    /// when the scope is entered, until the scope is disposed. Main runs on a
    /// thread of its own (SMP phase 5b, CosmosOS/Cosmos#3344): like the
    /// threads it starts it takes the default set, the compute CPUs, where
    /// the scheduler gives each a CPU of its own and may move them (SMP phase
    /// 5, CosmosOS/Cosmos#3343). A cell whose reasoning needs its threads to
    /// take turns on one CPU, or that reads one CPU's run queue or ticket
    /// total, runs inside a scope. On one CPU nothing changes.
    /// </summary>
    private readonly struct OneCpuScope : IDisposable
    {
        private readonly Sys.Threading.CpuSet _mainSet;
        private readonly Sys.Threading.CpuSet _defaultSet;

        private OneCpuScope(Sys.Threading.CpuSet mainSet, Sys.Threading.CpuSet defaultSet)
        {
            _mainSet = mainSet;
            _defaultSet = defaultSet;
        }

        /// <summary>Pins Main where it runs and makes that CPU the default set.</summary>
        public static OneCpuScope Enter()
        {
            OneCpuScope scope = new(Sys.Threading.ThreadAffinity.Current, Sys.Threading.KernelCpus.DefaultAffinity);
            Sys.Threading.CpuSet one = Sys.Threading.CpuSet.Single(Sys.Threading.KernelCpus.Current);
            Sys.Threading.ThreadAffinity.Current = one;
            Sys.Threading.KernelCpus.DefaultAffinity = one;
            return scope;
        }

        /// <summary>Gives the default set and Main the sets they had.</summary>
        public void Dispose()
        {
            Sys.Threading.KernelCpus.DefaultAffinity = _defaultSet;
            Sys.Threading.ThreadAffinity.Current = _mainSet;
        }
    }

    /// <summary>
    /// True when <paramref name="thread"/> currently sits in the installed
    /// policy's run queue, via the read-only diagnostics hooks. While main is
    /// executing this scan, every other runnable thread is Ready, so a
    /// spinning worker must be queued and a parked one must not.
    /// </summary>
    private static bool RunQueueHolds(SchedulerThread? thread)
    {
        if (thread is null)
        {
            return false;
        }

        IScheduler? scheduler = SchedulerManager.Current;
        PerCpuState? state = SchedulerManager.GetCpuState(SchedulerManager.GetCurrentCpuId());
        if (scheduler is null || state is null)
        {
            return false;
        }

        // The CPU's queue lock over the whole scan: the hooks take no guard
        // of their own, and between the count and the per-index reads the
        // tick could otherwise rotate the queue and move the target past an
        // index already visited.
        using (SchedulerManager.LockCpu(state))
        {
            int count = scheduler.GetRunQueueCount(state);
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(scheduler.GetRunQueueThread(state, i), thread))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void MeasuredSpinWorkerA()
    {
        s_spinAThread = CurrentSchedulerThread();
        s_spinAReady = true;
        while (!s_spinGo)
        {
            // wait for main to apply priorities and open the measurement window
        }

        ulong count = 0;
        while (true)
        {
            count++;
            if ((count & SpinStopCheckMask) == 0 && s_spinStop)
            {
                break;
            }
        }

        s_spinACount = count;
        s_spinADone = true;
    }

    private static void MeasuredSpinWorkerB()
    {
        s_spinBThread = CurrentSchedulerThread();
        s_spinBReady = true;
        while (!s_spinGo)
        {
            // wait for main to apply priorities and open the measurement window
        }

        ulong count = 0;
        while (true)
        {
            count++;
            if ((count & SpinStopCheckMask) == 0 && s_spinStop)
            {
                break;
            }
        }

        s_spinBCount = count;
        s_spinBDone = true;
    }

    /// <summary>
    /// Runs the two CPU-bound spinners for <see cref="PolicyMeasureMs"/> with
    /// the given priorities applied through <see cref="SchedulerManager.SetPriority"/>,
    /// leaving their loop counts in _spinACount/_spinBCount and the priorities
    /// the policy reported (read while both spinners were alive) in
    /// _observedPriorityA/_observedPriorityB.
    /// </summary>
    private static void RunTwoSpinnersMeasured(long priorityA, long priorityB)
    {
        s_spinGo = false;
        s_spinStop = false;
        s_spinAReady = s_spinBReady = false;
        s_spinADone = s_spinBDone = false;
        s_spinAThread = s_spinBThread = null;
        s_spinACount = s_spinBCount = 0;
        s_observedPriorityA = s_observedPriorityB = 0;

        SysThread workerA = new(MeasuredSpinWorkerA);
        SysThread workerB = new(MeasuredSpinWorkerB);
        workerA.Start();
        workerB.Start();

        for (int i = 0; i < FlagPollRetries && !(s_spinAReady && s_spinBReady); i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }

        if (s_spinAThread is not null && s_spinBThread is not null)
        {
            // SetPriority takes the thread's CPU queue lock itself (SMP phase
            // 3a), which is what keeps the tick out of the rewrite.
            SchedulerManager.SetPriority(s_spinAThread, priorityA);
            SchedulerManager.SetPriority(s_spinBThread, priorityB);

            // Capture what the policy reports while the threads are alive:
            // OnThreadExit drops the bookkeeping GetPriority reads.
            s_observedPriorityA = SchedulerManager.GetPriority(s_spinAThread);
            s_observedPriorityB = SchedulerManager.GetPriority(s_spinBThread);
        }

        s_spinGo = true;
        TimerManager.Wait(PolicyMeasureMs);
        s_spinStop = true;

        for (int i = 0; i < FlagPollRetries && !(s_spinADone && s_spinBDone); i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);

        Serial.WriteString("[PolicyTest] policy=");
        Serial.WriteString(SchedulerManager.Current?.Name ?? "none");
        Serial.WriteString(" prioA=");
        Serial.WriteNumber(priorityA);
        Serial.WriteString(" prioB=");
        Serial.WriteNumber(priorityB);
        Serial.WriteString(" countA=");
        Serial.WriteNumber((long)s_spinACount);
        Serial.WriteString(" countB=");
        Serial.WriteNumber((long)s_spinBCount);
        Serial.WriteString("\n");
    }

    private static void TestBootPolicyIsStride()
    {
        IScheduler? current = SchedulerManager.Current;
        Assert.True(current is not null, "a scheduling policy must be installed at boot");
        Assert.Equal("Stride", current!.Name, "the boot default policy should be Stride");
    }

    private static void TestStrideProportionalShare()
    {
        RunTwoSpinnersMeasured(HighTickets, LowTickets);

        Assert.True(s_spinAReady && s_spinBReady, "both measured spinners should start");
        Assert.True(s_spinADone && s_spinBDone, "both measured spinners should finish the window");
        Assert.True(s_observedPriorityA == HighTickets && s_observedPriorityB == LowTickets,
            "Stride should report the tickets set through SetPriority");
        Assert.True(s_spinACount > 0 && s_spinBCount > 0,
            "both spinners must make progress under Stride (proportional share, not starvation)");
        Assert.True(s_spinACount * PolicySkewDenominator >= s_spinBCount * PolicySkewNumerator,
            "a 4x ticket edge must yield a clearly larger (>= 1.5x) CPU share under Stride");
    }

    // ===== Stride wakeup placement =====
    // ReadyThread calls OnThreadReady before it marks the thread Ready, so the
    // policy reads the state the thread wakes from (nativeaot-patcher#445).
    // The first cell drives a throwaway StrideScheduler over a throwaway
    // thread, as the Round-Robin hook cells do, and sets the state by hand to
    // reach each placement; GlobalPass only moves inside the hooks, so the
    // value read right after OnThreadReady is the one the placement used. The
    // second cell checks the live order through a real sleep: a worker that
    // slept far longer than it ran wakes classified interactive only if the
    // hook saw it Sleeping rather than Ready.

    private static void TestStrideHooksWakePlacement()
    {
        StrideScheduler policy = new();
        PerCpuState state = new();
        policy.InitializeCpu(state);

        SchedulerThread thread = new();
        policy.OnThreadCreate(state, thread);

        StrideCpuData? cpuData = state.SchedulerData as StrideCpuData;
        StrideThreadData? data = thread.SchedulerData as StrideThreadData;
        Assert.True(cpuData is not null && data is not null,
            "InitializeCpu and OnThreadCreate should attach Stride bookkeeping");
        if (cpuData is null || data is null)
        {
            return;
        }

        // First start: a Created thread is placed at GlobalPass, unboosted.
        policy.OnThreadReady(state, thread);
        Assert.True(data.Pass == (long)cpuData.GlobalPass, "a first start must be placed at GlobalPass");
        Assert.False(data.IsInteractive, "a first start must not be classified interactive");

        // A wake after a park with no run since the previous wake: interactive,
        // half a quantum ahead of GlobalPass.
        policy.OnThreadBlocked(state, thread);
        thread.State = SchedulerThreadState.Blocked;
        policy.OnThreadReady(state, thread);
        Assert.True(data.IsInteractive,
            "a thread that parked longer than twice what it ran since its wake must be interactive");
        Assert.True(data.Pass == (long)cpuData.GlobalPass - (long)(data.Stride / 2),
            "an interactive wake must be placed half a quantum ahead of GlobalPass");

        // A wake after a long run and a short park: reclassified, and placed
        // at GlobalPass + Remain, never more than two Stride1 behind.
        Assert.True(ReferenceEquals(policy.PickNext(state), thread), "the sole queued thread must be picked");
        thread.State = SchedulerThreadState.Running;
        for (int i = 0; i < WakeClassifyRunQuanta; i++)
        {
            policy.OnTick(state, thread, SchedulerManager.DefaultQuantumNs);
        }
        policy.OnThreadBlocked(state, thread);
        thread.State = SchedulerThreadState.Blocked;
        policy.OnThreadReady(state, thread);
        long capped = Math.Max((long)cpuData.GlobalPass + data.Remain,
            (long)cpuData.GlobalPass - (long)(2 * StrideScheduler.Stride1));
        Assert.False(data.IsInteractive,
            "a thread that ran far longer than it parked must lose the interactive classification");
        Assert.True(data.Pass == capped,
            "a non-interactive wake must be placed at GlobalPass + Remain, floored two Stride1 behind");
        Assert.Equal(1, policy.GetRunQueueCount(state), "each wake must queue the thread once");
    }

    private static void TestStrideHooksInheritedParkedFirstWake()
    {
        StrideScheduler policy = new();
        PerCpuState state = new();
        policy.InitializeCpu(state);

        // Two threads handed over parked, as SetScheduler does: one that never
        // ran, one that ran a hundred quanta under the previous policy.
        SchedulerThread fresh = new();
        SchedulerThread seasoned = new();
        fresh.State = SchedulerThreadState.Blocked;
        seasoned.State = SchedulerThreadState.Sleeping;
        seasoned.TotalRuntime = WakeClassifyRunQuanta * SchedulerManager.DefaultQuantumNs;
        policy.OnThreadCreate(state, fresh);
        policy.OnThreadCreate(state, seasoned);

        // Let real time pass, so the park measured from the hand-over is not
        // a few timestamp ticks that could round to nothing.
        TimerManager.Wait(FlagPollIntervalMs);

        StrideCpuData? cpuData = state.SchedulerData as StrideCpuData;
        StrideThreadData? freshData = fresh.SchedulerData as StrideThreadData;
        StrideThreadData? seasonedData = seasoned.SchedulerData as StrideThreadData;
        Assert.True(cpuData is not null && freshData is not null && seasonedData is not null,
            "OnThreadCreate should attach Stride bookkeeping to an inherited thread");
        if (cpuData is null || freshData is null || seasonedData is null)
        {
            return;
        }

        policy.OnThreadReady(state, fresh);
        Assert.True(freshData.IsInteractive,
            "an inherited parked thread that never ran must wake interactive: any park outweighs no run");

        policy.OnThreadReady(state, seasoned);
        long capped = Math.Max((long)cpuData.GlobalPass + seasonedData.Remain,
            (long)cpuData.GlobalPass - (long)(2 * StrideScheduler.Stride1));
        Assert.False(seasonedData.IsInteractive,
            "an inherited parked thread is judged on its lifetime runtime, not on a run of zero");
        Assert.True(seasonedData.Pass == capped,
            "a non-interactive inherited wake must take the capped placement");
        Assert.Equal(2, policy.GetRunQueueCount(state), "each inherited thread must be queued once");
    }

    private static volatile bool s_sleepWakeDone;
    private static volatile bool s_sleepWakeHadData;
    private static volatile bool s_sleepWakeInteractive;

    private static void SleepWakeWorker()
    {
        // Thread.Sleep on a worker: MarkSleeping, then the tick's
        // CheckSleepingThreads readies it from the Sleeping state.
        SysThread.Sleep(WakeClassifySleepMs);

        StrideThreadData? data = CurrentSchedulerThread()?.SchedulerData as StrideThreadData;
        s_sleepWakeHadData = data is not null;
        s_sleepWakeInteractive = data is not null && data.IsInteractive;
        s_sleepWakeDone = true;
    }

    private static void TestStrideSleepWakeClassifiesInteractive()
    {
        s_sleepWakeDone = false;
        s_sleepWakeHadData = false;
        s_sleepWakeInteractive = false;

        SysThread worker = new(SleepWakeWorker);
        worker.Start();

        for (int i = 0; i < FlagPollRetries && !s_sleepWakeDone; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.True(s_sleepWakeDone, "the sleeping worker should wake and finish");
        Assert.True(s_sleepWakeHadData, "the worker should carry Stride bookkeeping");
        Assert.True(s_sleepWakeInteractive,
            "a thread that slept far longer than it ran must wake classified interactive, which needs the hook to see it Sleeping rather than Ready");
    }

    private static void TestSetSchedulerInstallsRoundRobin()
    {
        s_roundRobin = new RoundRobinScheduler();

        // The swap stops the world itself (SMP phase 3a): no tick on any CPU
        // can observe the window between ShutdownCpu (old policy) and
        // InitializeCpu (new policy).
        SchedulerManager.SetScheduler(s_roundRobin);

        Assert.True(ReferenceEquals(SchedulerManager.Current, s_roundRobin),
            "SchedulerManager.Current should be the installed Round-Robin instance");
        Assert.Equal("RoundRobin", SchedulerManager.Current!.Name,
            "the installed policy should report its own name");

        PerCpuState? state = SchedulerManager.GetCpuState(SchedulerManager.GetCurrentCpuId());
        Assert.True(state is not null && state.SchedulerData is RoundRobinCpuData,
            "InitializeCpu should attach fresh Round-Robin per-CPU data");
        if (state is not null)
        {
            Assert.Equal(0, s_roundRobin!.GetRunQueueCount(state),
                "the incoming policy should start from an empty run queue");
        }
    }

    private static volatile bool s_policyProbeRan;

    private static void PolicyProbeWorker()
    {
        s_policyProbeRan = true;
    }

    private static void RunPolicyProbeWorker()
    {
        s_policyProbeRan = false;
        SysThread probe = new(PolicyProbeWorker);
        probe.Start();

        for (int i = 0; i < FlagPollRetries && !s_policyProbeRan; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);
    }

    private static void TestThreadRunsUnderRoundRobin()
    {
        RunPolicyProbeWorker();
        Assert.True(s_policyProbeRan,
            "a thread created under the Round-Robin policy must be scheduled and run");
    }

    // ===== Round-Robin hooks driven directly (deterministic) =====
    // FIFO order is a property of the policy's run structure, and observing it
    // through real dispatch is racy: a worker preempted anywhere inside
    // InvokeCurrentThreadStart's preamble is re-queued at the TAIL by
    // OnThreadYield, so the order threads reach their delegate is not the
    // order they became ready. These cells drive the hooks on a synthetic
    // PerCpuState instead: the policy keeps all its state in the data slots,
    // so a throwaway instance over throwaway Thread objects exercises the real
    // logic with no timer, no dispatch and no timing assumption at all.

    private static void TestRoundRobinHooksFifoOrder()
    {
        RoundRobinScheduler policy = new();
        PerCpuState state = new();
        policy.InitializeCpu(state);

        SchedulerThread first = new();
        SchedulerThread second = new();
        SchedulerThread third = new();
        policy.OnThreadCreate(state, first);
        policy.OnThreadCreate(state, second);
        policy.OnThreadCreate(state, third);

        policy.OnThreadReady(state, first);
        policy.OnThreadReady(state, second);
        policy.OnThreadReady(state, third);

        Assert.Equal(FifoWorkerCount, policy.GetRunQueueCount(state),
            "each readied thread should be queued once");
        Assert.True(ReferenceEquals(policy.GetRunQueueThread(state, 0), first)
            && ReferenceEquals(policy.GetRunQueueThread(state, 1), second)
            && ReferenceEquals(policy.GetRunQueueThread(state, 2), third),
            "OnThreadReady must enqueue at the tail, preserving ready order");

        Assert.True(ReferenceEquals(policy.PickNext(state), first),
            "PickNext must dequeue the head (first ready runs first)");
        Assert.True(ReferenceEquals(policy.PickNext(state), second),
            "PickNext must continue in FIFO order");
        Assert.True(ReferenceEquals(policy.PickNext(state), third),
            "PickNext must continue in FIFO order");
        Assert.True(policy.PickNext(state) is null,
            "an empty run queue must pick nothing (the mechanism keeps the running thread, or runs idle)");
    }

    private static void TestRoundRobinHooksReadyIsIdempotent()
    {
        RoundRobinScheduler policy = new();
        PerCpuState state = new();
        policy.InitializeCpu(state);

        SchedulerThread thread = new();
        policy.OnThreadCreate(state, thread);

        policy.OnThreadReady(state, thread);
        policy.OnThreadReady(state, thread);

        Assert.Equal(1, policy.GetRunQueueCount(state),
            "a thread readied twice must not occupy two queue slots (it would get double turns)");
    }

    private static void TestRoundRobinHooksQuantumAccounting()
    {
        RoundRobinScheduler policy = new();
        PerCpuState state = new();
        policy.InitializeCpu(state);

        SchedulerThread running = new();
        SchedulerThread waiting = new();
        policy.OnThreadCreate(state, running);
        policy.OnThreadCreate(state, waiting);
        policy.OnThreadReady(state, waiting);

        // The quantum spans two ticks, so the first must not preempt.
        bool midQuantum = policy.OnTick(state, running, SchedulerManager.DefaultQuantumNs);
        bool atExpiry = policy.OnTick(state, running, SchedulerManager.DefaultQuantumNs);

        Assert.False(midQuantum, "a half-spent quantum must not request a reschedule");
        Assert.True(atExpiry, "quantum expiry with another thread waiting must request a reschedule");
        Assert.Equal(2UL * SchedulerManager.DefaultQuantumNs, running.TotalRuntime,
            "OnTick must charge the elapsed time to the running thread");

        // Sole runnable thread: expiry grants a fresh slice in place rather
        // than asking for a pick that would find nothing.
        policy.PickNext(state);
        SchedulerThread alone = new();
        policy.OnThreadCreate(state, alone);
        bool aloneAtExpiry = policy.OnTick(state, alone, RoundRobinScheduler.QuantumNs);

        Assert.False(aloneAtExpiry,
            "quantum expiry with an empty run queue must not request a pointless switch");
    }

    private static void TestRoundRobinHooksBlockAndYield()
    {
        RoundRobinScheduler policy = new();
        PerCpuState state = new();
        policy.InitializeCpu(state);

        SchedulerThread parked = new();
        SchedulerThread other = new();
        policy.OnThreadCreate(state, parked);
        policy.OnThreadCreate(state, other);
        policy.OnThreadReady(state, parked);
        policy.OnThreadReady(state, other);

        policy.OnThreadBlocked(state, parked);

        Assert.Equal(1, policy.GetRunQueueCount(state),
            "a blocked thread must leave the run queue");
        Assert.True(ReferenceEquals(policy.GetRunQueueThread(state, 0), other),
            "blocking must remove the blocked thread, not its neighbour");

        // A preempted-but-still-runnable thread goes to the tail, behind the
        // thread that was already waiting, and that rotation is Round-Robin.
        policy.OnThreadYield(state, parked);
        Assert.True(ReferenceEquals(policy.GetRunQueueThread(state, 0), other)
            && ReferenceEquals(policy.GetRunQueueThread(state, 1), parked),
            "OnThreadYield must re-enqueue at the tail");

        policy.OnThreadExit(state, other);
        Assert.Equal(1, policy.GetRunQueueCount(state),
            "an exited thread must leave the run queue");
        Assert.True(other.SchedulerData is null,
            "OnThreadExit must drop the thread's bookkeeping");
    }

    // ===== Round-Robin live dispatch =====
    private static int s_fifoRecorded;

    private static void FifoWorker()
    {
        Interlocked.Increment(ref s_fifoRecorded);
    }

    private static void TestRoundRobinDispatchesEveryThread()
    {
        s_fifoRecorded = 0;

        // Liveness, not order: FIFO bounds every thread's wait at
        // quantum * queue depth, so all three must reach their delegate.
        // The exact order they get there is asserted deterministically in the
        // hook cells above, where no dispatch preamble can perturb it.
        SysThread w0 = new(FifoWorker);
        SysThread w1 = new(FifoWorker);
        SysThread w2 = new(FifoWorker);
        w0.Start();
        w1.Start();
        w2.Start();

        for (int i = 0; i < FlagPollRetries && Volatile.Read(ref s_fifoRecorded) < FifoWorkerCount; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.Equal(FifoWorkerCount, Volatile.Read(ref s_fifoRecorded),
            "Round-Robin must dispatch every ready thread (no starvation)");
    }

    // ===== Round-Robin quantum preemption =====
    private static volatile bool s_preemptStop;
    private static volatile bool s_preemptDone;
    private static volatile uint s_preemptCounter;

    private static void PreemptProbeSpinner()
    {
        while (!s_preemptStop)
        {
            s_preemptCounter++;
        }
        s_preemptDone = true;
    }

    private static void TestRoundRobinQuantumPreemption()
    {
        s_preemptStop = false;
        s_preemptDone = false;
        s_preemptCounter = 0;

        SysThread spinner = new(PreemptProbeSpinner);
        spinner.Start();

        // The spinner never blocks, so every sample below requires the tick
        // to preempt it at quantum expiry and rotate main back in: merely
        // reaching the asserts proves FIFO's bounded latency for main.
        TimerManager.Wait(PreemptSampleIntervalMs);
        uint sample1 = s_preemptCounter;
        TimerManager.Wait(PreemptSampleIntervalMs);
        uint sample2 = s_preemptCounter;
        TimerManager.Wait(PreemptSampleIntervalMs);
        uint sample3 = s_preemptCounter;

        s_preemptStop = true;
        for (int i = 0; i < FlagPollRetries && !s_preemptDone; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.True(s_preemptDone, "the preempted spinner should observe stop and exit");
        Assert.True(sample1 != sample2 && sample2 != sample3,
            "the spinner must keep progressing between main-thread samples (quantum rotation)");
    }

    private static void TestRoundRobinEqualShare()
    {
        RunTwoSpinnersMeasured(LowTickets, LowTickets);

        Assert.True(s_spinADone && s_spinBDone, "both measured spinners should finish the window");
        Assert.True(s_spinACount > 0 && s_spinBCount > 0,
            "both spinners must make progress under Round-Robin");
        Assert.True(s_spinACount * PolicySkewDenominator < s_spinBCount * PolicySkewNumerator
            && s_spinBCount * PolicySkewDenominator < s_spinACount * PolicySkewNumerator,
            "equal-quantum turns must yield shares within the 1.5x band under Round-Robin");
    }

    private static void TestRoundRobinIgnoresPriority()
    {
        RunTwoSpinnersMeasured(HighTickets, LowTickets);

        Assert.True(s_spinADone && s_spinBDone, "both measured spinners should finish the window");
        Assert.True(s_observedPriorityA == 0 && s_observedPriorityB == 0,
            "Round-Robin defines no priorities, so GetPriority should report 0 for both");
        Assert.True(s_spinACount * PolicySkewDenominator < s_spinBCount * PolicySkewNumerator
            && s_spinBCount * PolicySkewDenominator < s_spinACount * PolicySkewNumerator,
            "a 4x priority request must not push Round-Robin past the share ratio Stride clears");
    }

    // ===== Round-Robin run-queue diagnostics =====
    private static volatile bool s_gateRelease;
    private static volatile bool s_gateAStarted, s_gateBStarted, s_gateCStarted;
    private static SchedulerThread? s_gateAThread, s_gateBThread, s_gateCThread;

    private static void GateWorkerA()
    {
        s_gateAThread = CurrentSchedulerThread();
        s_gateAStarted = true;
        while (!s_gateRelease)
        {
            // stay runnable so main can observe us in the run queue
        }
    }

    private static void GateWorkerB()
    {
        s_gateBThread = CurrentSchedulerThread();
        s_gateBStarted = true;
        while (!s_gateRelease)
        {
            // stay runnable so main can observe us in the run queue
        }
    }

    private static void GateWorkerC()
    {
        s_gateCThread = CurrentSchedulerThread();
        s_gateCStarted = true;
        while (!s_gateRelease)
        {
            // stay runnable so main can observe us in the run queue
        }
    }

    private static void TestRoundRobinRunQueueDiagnostics()
    {
        s_gateRelease = false;
        s_gateAStarted = s_gateBStarted = s_gateCStarted = false;
        s_gateAThread = s_gateBThread = s_gateCThread = null;

        SysThread a = new(GateWorkerA);
        SysThread b = new(GateWorkerB);
        SysThread c = new(GateWorkerC);
        a.Start();
        b.Start();
        c.Start();

        for (int i = 0; i < FlagPollRetries && !(s_gateAStarted && s_gateBStarted && s_gateCStarted); i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        Assert.True(s_gateAStarted && s_gateBStarted && s_gateCStarted, "all gate spinners should start");

        IScheduler scheduler = SchedulerManager.Current!;
        PerCpuState state = SchedulerManager.GetCpuState(SchedulerManager.GetCurrentCpuId())!;

        // Main is running, so all three spinners are Ready and must be queued.
        Assert.True(scheduler.GetRunQueueCount(state) >= FifoWorkerCount,
            "the run queue should hold the three spinning workers");
        Assert.True(RunQueueHolds(s_gateAThread) && RunQueueHolds(s_gateBThread) && RunQueueHolds(s_gateCThread),
            "each spinning worker should be visible through the diagnostics hooks");
        Assert.True(scheduler.GetRunQueueThread(state, OutOfRangeQueueIndex) is null,
            "an out-of-range run-queue index must read as null");

        s_gateRelease = true;
        for (int i = 0; i < FlagPollRetries
            && (RunQueueHolds(s_gateAThread) || RunQueueHolds(s_gateBThread) || RunQueueHolds(s_gateCThread)); i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.True(!RunQueueHolds(s_gateAThread) && !RunQueueHolds(s_gateBThread) && !RunQueueHolds(s_gateCThread),
            "exited workers must leave the run queue");
    }

    // ===== Round-Robin blocked-thread queue membership =====
    private static Cosmos.Kernel.Core.Scheduler.Mutex? s_blockProbeMutex;
    private static volatile bool s_blockWorkerStarted;
    private static volatile bool s_blockWorkerThrough;
    private static volatile bool s_blockRelease;
    private static SchedulerThread? s_blockWorkerThread;

    private static void BlockProbeWorker()
    {
        s_blockWorkerThread = CurrentSchedulerThread();
        s_blockWorkerStarted = true;
        s_blockProbeMutex!.Acquire();   // parks: main holds the mutex
        s_blockWorkerThrough = true;
        while (!s_blockRelease)
        {
            // stay runnable so main can observe us back in the run queue
        }
        s_blockProbeMutex.Release();
    }

    private static void TestRoundRobinBlockedLeavesQueue()
    {
        s_blockProbeMutex = new Cosmos.Kernel.Core.Scheduler.Mutex();
        s_blockWorkerStarted = false;
        s_blockWorkerThrough = false;
        s_blockRelease = false;
        s_blockWorkerThread = null;

        s_blockProbeMutex.Acquire();   // uncontended: taken immediately

        SysThread worker = new(BlockProbeWorker);
        worker.Start();

        for (int i = 0; i < FlagPollRetries && !s_blockWorkerStarted; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        Assert.True(s_blockWorkerStarted, "the block-probe worker should start");
        if (s_blockWorkerThread is null)
        {
            // Asserts don't throw in this framework; bail before dereferencing,
            // and release so the parked worker can't leak into the next cell.
            s_blockRelease = true;
            s_blockProbeMutex.Release();
            return;
        }

        for (int i = 0; i < FlagPollRetries
            && s_blockWorkerThread!.State != Cosmos.Kernel.Core.Scheduler.SchedulerThreadState.Blocked; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        Assert.True(s_blockWorkerThread!.State == Cosmos.Kernel.Core.Scheduler.SchedulerThreadState.Blocked,
            "the worker should park on the held mutex");
        Assert.False(RunQueueHolds(s_blockWorkerThread),
            "a mutex-parked thread must leave the Round-Robin run queue");

        s_blockProbeMutex.Release();   // hand-off wakes the parked worker

        for (int i = 0; i < FlagPollRetries && !s_blockWorkerThrough; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        Assert.True(s_blockWorkerThrough, "the woken worker should acquire the handed-off mutex");
        Assert.True(RunQueueHolds(s_blockWorkerThread),
            "a woken, spinning thread must re-enter the Round-Robin run queue");

        s_blockRelease = true;
        for (int i = 0; i < FlagPollRetries && RunQueueHolds(s_blockWorkerThread); i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);
    }

    private static void TestSetSchedulerRestoresStride()
    {
        // Restoring the boot default needs Core's internal StrideScheduler
        // type (this suite is InternalsVisibleTo); a user kernel installs its
        // policy once at boot and never swaps back. The swap leaves the
        // remaining lifecycle (Finish/AfterRun) on the stock policy.

        // Every Round-Robin worker above exited (each cell waits for it), so
        // the run queue is empty here. That is a statement about the cells
        // above, not a precondition of the swap: SetScheduler re-homes every
        // live thread, and SetScheduler_RehomesLiveThreads below keeps one
        // alive across both directions on purpose.
        PerCpuState preSwapState = SchedulerManager.GetCpuState(SchedulerManager.GetCurrentCpuId())!;
        Assert.Equal(0, SchedulerManager.Current!.GetRunQueueCount(preSwapState),
            "every Round-Robin worker of the cells above should have exited");

        Cosmos.Kernel.Core.Scheduler.Stride.StrideScheduler stride = new();
        SchedulerManager.SetScheduler(stride);

        Assert.True(ReferenceEquals(SchedulerManager.Current, stride),
            "SchedulerManager.Current should be the restored Stride instance");
        Assert.Equal("Stride", SchedulerManager.Current!.Name,
            "the restored policy should report the Stride name");

        RunPolicyProbeWorker();
        Assert.True(s_policyProbeRan,
            "a thread created after restoring Stride must be scheduled and run");
    }

    private static volatile bool s_rehomeStop;
    private static volatile bool s_rehomeDone;
    private static volatile uint s_rehomeCounter;

    private static void RehomeProbeSpinner()
    {
        while (!s_rehomeStop)
        {
            s_rehomeCounter++;
        }
        s_rehomeDone = true;
    }

    // A thread alive across a policy swap must keep running under the new
    // policy. While main (the thread that calls SetScheduler) runs, the
    // spinner, which shares its CPU, sits in the installed policy's run
    // queue. Before SetScheduler re-homed live threads, ShutdownCpu discarded
    // that queue with the spinner in it: the thread stayed Ready, no hook ever
    // saw it again, and its counter froze. Both directions are checked, so
    // the stock Stride policy is exercised as the incoming side too.
    private static void TestSetSchedulerRehomesLiveThreads()
    {
        s_rehomeStop = false;
        s_rehomeDone = false;
        s_rehomeCounter = 0;

        SysThread spinner = new(RehomeProbeSpinner);
        spinner.Start();
        TimerManager.Wait(PreemptSampleIntervalMs);
        uint underStride = s_rehomeCounter;

        RoundRobinScheduler roundRobin = new();
        SchedulerManager.SetScheduler(roundRobin);
        TimerManager.Wait(PreemptSampleIntervalMs);
        uint underRoundRobin = s_rehomeCounter;

        Cosmos.Kernel.Core.Scheduler.Stride.StrideScheduler stride = new();
        SchedulerManager.SetScheduler(stride);
        TimerManager.Wait(PreemptSampleIntervalMs);
        uint backUnderStride = s_rehomeCounter;

        s_rehomeStop = true;
        for (int i = 0; i < FlagPollRetries && !s_rehomeDone; i++)
        {
            TimerManager.Wait(FlagPollIntervalMs);
        }
        TimerManager.Wait(ExitGraceWaitMs);

        Assert.True(underStride > 0, "the spinner must run under the boot policy before the swap");
        Assert.True(underRoundRobin > underStride,
            "a thread alive across the swap must keep running under Round-Robin");
        Assert.True(backUnderStride > underRoundRobin,
            "a thread alive across the swap back must keep running under Stride");
        Assert.True(s_rehomeDone, "the re-homed spinner should observe stop and exit");
    }

    // ==================== Console.Read on a session ====================

    /// <summary>How long the reader thread gets to start and block before the cell checks that it did.</summary>
    private const int ConsoleReadSettleMs = 1000;

    /// <summary>Polls of <see cref="ConsoleReadPollMs"/> before a Console.Read cell gives up on its reader thread.</summary>
    private const int ConsoleReadPollRetries = 100;

    /// <summary>Poll interval while a Console.Read cell waits for its reader thread.</summary>
    private const int ConsoleReadPollMs = 50;

    /// <summary>What the reader threads report: the values Console.Read and Peek returned.</summary>
    private static readonly int[] s_consoleReadResults = new int[3];
    private static volatile string? s_consoleReadLine;
    private static volatile bool s_consoleReadKeyAvailable;
    private static volatile int s_consoleReadPhase;
    private static volatile bool s_consoleReadDone;

    /// <summary>
    /// A session with no terminal behind it: keys come from
    /// <see cref="ConsoleSession.EnqueueInput"/> and the echo goes to its
    /// hidden screen. What the Telnet server's session is, minus the socket.
    /// </summary>
    private sealed class ProbeSession : ConsoleSession
    {
        public ProbeSession() : base(80, 25)
        {
        }

        public override string Name => "probe";

        public override bool IsRemote => true;

        /// <summary>Types a line: its characters, then Enter. Any thread, as a terminal server's would.</summary>
        public void Type(string text)
        {
            foreach (char c in text)
            {
                // The line editor reads the character; the key matters only
                // for the editing keys.
                EnqueueInput(new KeyEvent(c, Key.NoName, shift: false, alt: false, control: false, KeyEvent.KeyEventType.Make));
            }

            EnqueueInput(new KeyEvent('\0', Key.Enter, shift: false, alt: false, control: false, KeyEvent.KeyEventType.Make));
        }
    }

    private static bool WaitForConsoleRead()
    {
        for (int i = 0; i < ConsoleReadPollRetries && !s_consoleReadDone; i++)
        {
            TimerManager.Wait(ConsoleReadPollMs);
        }

        return s_consoleReadDone;
    }

    private static void ResetConsoleRead()
    {
        for (int i = 0; i < s_consoleReadResults.Length; i++)
        {
            s_consoleReadResults[i] = int.MinValue;
        }

        s_consoleReadLine = null;
        s_consoleReadKeyAvailable = false;
        s_consoleReadPhase = 0;
        s_consoleReadDone = false;
    }

    /// <summary>Starts a thread bound to a fresh probe session, or fails the cell.</summary>
    private static ProbeSession? StartProbe(Action body)
    {
        ProbeSession session = new();
        if (!SessionManager.TryRegister(session))
        {
            Assert.Fail("the session manager should list the probe session");
            return null;
        }

        SessionManager.Start(session, body);
        return session;
    }

    // Console.Read on gen3 answered -1, the end of the stream, whenever no key
    // was waiting, so this reader was done before the keys were typed with
    // -1 in every slot; a reader that waited for one key at a time read the
    // Enter as '\0'. It now waits for the line and returns its characters in
    // order, the new line last.
    private static void TestConsoleReadWaitsForLine()
    {
        ResetConsoleRead();
        ProbeSession? session = StartProbe(() =>
        {
            s_consoleReadPhase = 1;
            s_consoleReadResults[0] = Console.Read();
            s_consoleReadResults[1] = Console.Read();
            s_consoleReadResults[2] = Console.Read();
            s_consoleReadDone = true;
        });
        if (session is null)
        {
            return;
        }

        // The reader is blocked in Read before anything is typed.
        TimerManager.Wait(ConsoleReadSettleMs);
        Assert.Equal(1, s_consoleReadPhase, "the reader thread should have started");
        Assert.False(s_consoleReadDone, "Console.Read should block while no line was entered");

        session.Type("hi");

        Assert.True(WaitForConsoleRead(), "the reader should return once the line is entered");
        Assert.Equal((int)'h', s_consoleReadResults[0], "the first Read should return the line's first character");
        Assert.Equal((int)'i', s_consoleReadResults[1], "the second Read should return the line's second character");
        Assert.Equal((int)'\n', s_consoleReadResults[2], "the Enter that ended the line should read as a new line");
    }

    // The session holds what is left of a line Read started on, as .NET's
    // reader does: KeyAvailable reports it, Peek sees the next character
    // without taking it, and ReadLine returns the rest without its
    // terminator rather than waiting for a second line.
    private static void TestConsoleReadLineTakesRest()
    {
        ResetConsoleRead();
        ProbeSession? session = StartProbe(() =>
        {
            s_consoleReadResults[0] = Console.Read();
            s_consoleReadKeyAvailable = Console.KeyAvailable;
            s_consoleReadResults[1] = Console.In.Peek();
            s_consoleReadLine = Console.ReadLine();
            s_consoleReadResults[2] = Console.Read();
            s_consoleReadDone = true;
        });
        if (session is null)
        {
            return;
        }

        session.Type("abc");
        TimerManager.Wait(ConsoleReadSettleMs);
        Assert.False(s_consoleReadDone, "the last Read should block for a second line");

        session.Type("d");

        Assert.True(WaitForConsoleRead(), "the reader should finish once the second line is entered");
        Assert.Equal((int)'a', s_consoleReadResults[0], "Read should take the first character");
        Assert.True(s_consoleReadKeyAvailable, "KeyAvailable should report the rest of the line");
        Assert.Equal((int)'b', s_consoleReadResults[1], "Peek should show the next character without taking it");
        Assert.True(s_consoleReadLine == "bc", "ReadLine should return the rest of the line, without the new line");
        Assert.Equal((int)'d', s_consoleReadResults[2], "the next Read should start on the second line");
    }

    // Closing the session ends the stream: a Read blocked on it returns -1,
    // and so does every Read after it.
    private static void TestConsoleReadClosedSession()
    {
        ResetConsoleRead();
        ProbeSession? session = StartProbe(() =>
        {
            s_consoleReadPhase = 1;
            s_consoleReadResults[0] = Console.Read();
            s_consoleReadResults[1] = Console.In.Peek();
            s_consoleReadDone = true;
        });
        if (session is null)
        {
            return;
        }

        TimerManager.Wait(ConsoleReadSettleMs);
        Assert.Equal(1, s_consoleReadPhase, "the reader thread should have started");
        Assert.False(s_consoleReadDone, "Console.Read should block until the session closes");

        session.Close();

        Assert.True(WaitForConsoleRead(), "the reader should return once the session is closed");
        Assert.Equal(-1, s_consoleReadResults[0], "a Read blocked on a session that closes should return -1");
        Assert.Equal(-1, s_consoleReadResults[1], "Peek on a closed session should return -1");
    }
}
