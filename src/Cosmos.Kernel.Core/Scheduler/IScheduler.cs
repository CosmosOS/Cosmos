using System.Diagnostics.CodeAnalysis;

namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>
/// A scheduling policy: everything that decides which thread runs when.
/// The mechanism around it (the thread registry, the lifecycle transitions,
/// the timer-tick entry, the register save and restore) is fixed.
/// Install an implementation with <see cref="SchedulerManager.SetScheduler"/>.
/// <para>
/// Every hook runs in the kernel's most sensitive window. Every hook that
/// touches a CPU's run structure is called with that CPU's queue lock held
/// by the mechanism and interrupts masked on the calling CPU, the two
/// scheduling hooks inside the timer interrupt itself; each member below
/// says which. The lock is what keeps the tick of that CPU and a wake from
/// another CPU out of the structure while the hook runs, and it is not
/// re-entrant: a hook never takes it. No hook may block, park, or wait, and
/// none may allocate on the tick path, nor under the lock (SMP phase 3a:
/// a holder that started a collection would wait for CPUs that are waiting
/// for it). The two per-CPU lifecycle hooks and <see cref="OnThreadCreate"/>
/// run under no lock, with interrupts masked, and may allocate.
/// </para>
/// <para>
/// Three hooks spread threads over the CPUs (SMP phase 5):
/// <see cref="SelectCpu"/> places a thread when it is created and at every
/// wake, <see cref="Balance"/> names a thread for a CPU to pull when it is
/// about to run idle and once in a hundred of its ticks, and
/// <see cref="OnThreadMigrate"/> moves the bookkeeping of a queued thread the
/// mechanism moves. On one CPU none of them runs. Two hooks have no caller a
/// policy can count on: <see cref="OnPickFailed"/> runs only when a set
/// change takes a thread off its CPU, and nothing in-tree sets priorities.
/// Implement them, but do not expect them to be exercised.
/// </para>
/// <para>
/// Two rules hold for every hook. Each must tolerate being called more than
/// once for the same thread, and each must tolerate an empty
/// <see cref="SchedulerExtensible.SchedulerData"/> slot, because
/// <see cref="OnThreadExit"/> clears it and a thread can lose its record
/// between a tick and the hook that observes it; that is why a hook reads
/// the slot with <c>as</c> and never a cast. A record written by a different
/// policy is never handed to a hook: <see cref="SchedulerManager.SetScheduler"/>
/// re-homes every live thread through <see cref="OnThreadExit"/> on the
/// outgoing policy and <see cref="OnThreadCreate"/> on the incoming one.
/// </para>
/// <para>
/// A policy never sees an idle thread (SMP phase 5b). Each CPU has one,
/// <see cref="PerCpuState.IdleThread"/>, which the mechanism runs when the
/// CPU has nothing else: <see cref="PickNext"/> returned
/// <see langword="null"/> and the thread on the CPU cannot go on. No hook is
/// called for it, it is in no run structure, and it carries no record. While
/// a CPU runs its idle thread, <see cref="PerCpuState.CurrentThread"/> is
/// that thread, <see cref="OnTick"/> is not called, and every tick asks for
/// a pick instead.
/// </para>
/// <para>Inspired by Ekiben's EkibenScheduler trait.</para>
/// </summary>
[Experimental(Experimentals.SchedulerSeamDiagId)]
public interface IScheduler
{
    // ========== Identity ==========

    /// <summary>
    /// Display name for this policy, used in boot logs and reported on the
    /// ring as <c>SchedulerDiagnostics.SchedulerName</c>.
    /// </summary>
    string Name { get; }

    // ========== Lifecycle ==========

    /// <summary>
    /// Allocate this policy's per-CPU bookkeeping into
    /// <see cref="SchedulerExtensible.SchedulerData"/> on
    /// <paramref name="cpuState"/>. Called once per CPU by
    /// <see cref="SchedulerManager.SetScheduler"/>, in thread context with
    /// the world stopped (interrupts masked on the calling CPU, every other
    /// CPU held in its stop handler) across the whole swap, so no tick on any
    /// CPU observes the window between the outgoing policy's
    /// <see cref="ShutdownCpu"/> and this call. No lock is held: allocate here.
    /// </summary>
    /// <param name="cpuState">CPU whose state to attach bookkeeping to.</param>
    void InitializeCpu(PerCpuState cpuState);

    /// <summary>
    /// Release the per-CPU bookkeeping, leaving a clean slot for the incoming
    /// policy. Called once per CPU by
    /// <see cref="SchedulerManager.SetScheduler"/> before the replacement is
    /// initialized, in thread context with the world stopped and no lock
    /// held, like <see cref="InitializeCpu"/>. Thread slots are not cleared here; see
    /// <see cref="SchedulerExtensible.SchedulerData"/>.
    /// </summary>
    /// <param name="cpuState">CPU whose state to release bookkeeping from.</param>
    void ShutdownCpu(PerCpuState cpuState);

    // ========== Thread Lifecycle ==========

    /// <summary>
    /// Allocate this policy's per-thread bookkeeping into
    /// <see cref="SchedulerExtensible.SchedulerData"/> on
    /// <paramref name="thread"/>. Do not queue the thread yet:
    /// <see cref="OnThreadReady"/> does that. Called with interrupts masked
    /// and no lock held (the thread is reachable from no run structure yet,
    /// so the record may be allocated here), once for a new thread and once
    /// for every live thread the policy inherits through
    /// <see cref="SchedulerManager.SetScheduler"/>. An
    /// inherited thread arrives in whatever state it is in:
    /// <see cref="SchedulerThreadState.Ready"/> ones are handed to
    /// <see cref="OnThreadReady"/> right after, blocked and sleeping ones
    /// come back through it when they wake, and a
    /// <see cref="SchedulerThreadState.Running"/> one keeps running and must
    /// be accounted as runnable without being queued. The first policy,
    /// installed at boot, inherits nothing: only the idle threads exist
    /// then, and a policy is never handed one.
    /// </summary>
    /// <param name="cpuState">CPU the thread is being created on.</param>
    /// <param name="thread">Thread entering this policy's management.</param>
    void OnThreadCreate(PerCpuState cpuState, SchedulerThread thread);

    /// <summary>
    /// Make the thread runnable: place it and insert it into the run
    /// structure. Called for a first start, for a wake, and for a sleep
    /// expiry, so it arrives both from thread context and from interrupt
    /// context, either the timer tick waking a sleeper or a device ISR
    /// signalling a waiter, and from whichever CPU woke the thread, under
    /// the queue lock of <paramref name="cpuState"/>, the CPU the thread is
    /// assigned to; at a policy swap, for each thread that was waiting in a
    /// run queue, with the world stopped and no lock. It is the hook most
    /// likely to fire twice for one thread, so guard against inserting it
    /// twice. The manager calls it before it marks the thread Ready, so
    /// <see cref="SchedulerThread.State"/> still tells a wake (Blocked or
    /// Sleeping) from a first start (Created) and from the Ready threads a
    /// policy swap hands over.
    /// </summary>
    /// <param name="cpuState">CPU the thread is queued on.</param>
    /// <param name="thread">Thread becoming runnable.</param>
    void OnThreadReady(PerCpuState cpuState, SchedulerThread thread);

    /// <summary>
    /// Remove the thread from the run structure and save whatever must
    /// survive the park. Called for a block and for a timed sleep, under the
    /// CPU's queue lock.
    /// </summary>
    /// <param name="cpuState">CPU the thread was queued on.</param>
    /// <param name="thread">Thread parking.</param>
    void OnThreadBlocked(PerCpuState cpuState, SchedulerThread thread);

    /// <summary>
    /// Remove the thread everywhere and drop its bookkeeping. Called under
    /// the CPU's queue lock, before the mechanism unregisters the thread;
    /// with the world stopped and no lock at a policy swap; with interrupts
    /// masked and no lock for a thread the registry refused right after
    /// <see cref="OnThreadCreate"/>, which no run structure has seen.
    /// </summary>
    /// <param name="cpuState">CPU the thread was managed on.</param>
    /// <param name="thread">Thread terminating.</param>
    void OnThreadExit(PerCpuState cpuState, SchedulerThread thread);

    /// <summary>
    /// Re-insert a thread that gave up the CPU while still runnable, whether
    /// preempted or yielding. Called in interrupt context, under the CPU's
    /// queue lock, by the switch that takes the thread off the CPU,
    /// <em>after</em> <see cref="PickNext"/>
    /// has already chosen the replacement: the outgoing thread is not a
    /// candidate for the switch it is leaving by.
    /// </summary>
    /// <param name="cpuState">CPU the thread is queued on.</param>
    /// <param name="thread">Thread giving up the CPU.</param>
    void OnThreadYield(PerCpuState cpuState, SchedulerThread thread);

    // ========== Scheduling Decisions ==========

    /// <summary>
    /// Pick the next thread to run. Called in interrupt context, under the
    /// CPU's queue lock, on every reschedule. The outgoing thread is not in
    /// the run structure at this point; it goes back through
    /// <see cref="OnThreadYield"/> afterwards.
    /// </summary>
    /// <param name="cpuState">CPU to schedule.</param>
    /// <returns>
    /// The thread to switch to, or <see langword="null"/> when the policy
    /// has none: the thread on the CPU then keeps it when it can go on (still
    /// Running, on a CPU its set allows), without a call to
    /// <see cref="OnThreadYield"/>, and the CPU falls back to its idle thread
    /// when it cannot. Remove the thread you return from the run structure:
    /// the manager re-inserts the outgoing thread through
    /// <see cref="OnThreadYield"/> after this call, and does not remove the
    /// incoming one, so leaving it queued grants it a second turn. The
    /// manager does not check the thread's state either, so never return one
    /// that is dead or parked. After a <see langword="null"/> that leaves
    /// the CPU nothing to run, on a machine with several CPUs, the mechanism
    /// asks <see cref="Balance"/>, and when a thread was pulled it calls this
    /// hook once more for the same reschedule: a <see langword="null"/> must
    /// leave nothing behind.
    /// </returns>
    SchedulerThread? PickNext(PerCpuState cpuState);

    /// <summary>
    /// Put back a thread the mechanism picked but could not switch to. One
    /// caller: the switch-out that evicts a thread whose set excludes its CPU
    /// overrides a pick of that same thread, and when the set changes back
    /// before the move the thread is re-queued through this hook. Under the
    /// CPU's queue lock, in interrupt context.
    /// </summary>
    /// <param name="cpuState">CPU the pick was made for.</param>
    /// <param name="thread">Thread that could not be switched to.</param>
    void OnPickFailed(PerCpuState cpuState, SchedulerThread thread);

    /// <summary>
    /// Account the elapsed time and decide whether to preempt. Called from
    /// the timer interrupt, under the CPU's queue lock, on every tick that
    /// lands on one of the policy's threads: keep it allocation-free. A tick
    /// that lands on the CPU's idle thread, or on a thread that ended, does
    /// not come here; the mechanism asks for a pick at once.
    /// </summary>
    /// <param name="cpuState">CPU being ticked.</param>
    /// <param name="current">
    /// Thread running on it. Never the CPU's idle thread, whose time the
    /// mechanism charges itself, and never a thread that ended, which the
    /// mechanism takes off the CPU without asking.
    /// </param>
    /// <param name="elapsedNs">
    /// The timer's configured period in nanoseconds, not a measurement of
    /// how long the thread actually ran. Charging it to
    /// <see cref="SchedulerThread.TotalRuntime"/> is the policy's job, and the ring's
    /// busy-CPU-time reading depends on the policy doing it.
    /// </param>
    /// <returns>
    /// <see langword="true"/> to request a reschedule, which runs
    /// <see cref="PickNext"/> before this interrupt returns.
    /// </returns>
    bool OnTick(PerCpuState cpuState, SchedulerThread current, ulong elapsedNs);

    // ========== Load Balancing ==========

    /// <summary>
    /// Choose the CPU a thread goes to, among <paramref name="allowed"/>: the
    /// thread's effective set, never empty, which the mechanism computed from
    /// <see cref="SchedulerThread.Affinity"/> and the CPUs online. Called
    /// when a thread is created, which places its first start
    /// (<see cref="SchedulerThreadState.Created"/>, with
    /// <see cref="SchedulerThread.CpuId"/> and
    /// <see cref="SchedulerThread.IdealCpu"/> both the creating CPU, in the
    /// set or not); at every wake of a parked thread no CPU is on
    /// (<see cref="SchedulerThreadState.Blocked"/> or
    /// <see cref="SchedulerThreadState.Sleeping"/>, with
    /// <see cref="SchedulerThread.CpuId"/> the CPU it parked on, or the one
    /// a set change moved it to since), from whatever context wakes it, an
    /// interrupt handler included; when a set change excludes the thread's
    /// CPU; and from the interrupt exit that evicts a running thread for
    /// the same reason. Not called when <paramref name="allowed"/> names one
    /// CPU, which is the answer. The answer is checked against the set and
    /// <paramref name="allowed"/>'s first CPU is used when it is not in it.
    /// It places the thread and promises nothing more: the wake that asked
    /// may find the thread runnable already, or asleep again on a later
    /// deadline, and then no other hook follows. Under no queue lock, though
    /// the caller may hold a lock of its own (a primitive wakes its waiter
    /// under its guard): what the hook reads of other CPUs' data is a
    /// snapshot, and a structure another CPU rewrites is walked under that
    /// CPU's lock (<see cref="SchedulerManager.LockCpu"/>). Must not
    /// allocate or block. <see cref="SchedulerThread.IdealCpu"/> is the
    /// thread's preference and can name a CPU outside
    /// <paramref name="allowed"/>: at a creation, and in the two calls a set
    /// change causes, where the mechanism repoints it only once the thread
    /// has moved.
    /// </summary>
    /// <param name="thread">Thread being placed.</param>
    /// <param name="cpus">Every CPU the scheduler manages, by index.</param>
    /// <param name="allowed">The CPUs the thread may go to; never empty.</param>
    /// <returns>The CPU to place the thread on, one of <paramref name="allowed"/>.</returns>
    uint SelectCpu(SchedulerThread thread, PerCpuState[] cpus, CpuSet allowed);

    /// <summary>
    /// Move a thread's bookkeeping, and any virtual-time base, between CPUs:
    /// out of <paramref name="fromState"/>'s run structure, into
    /// <paramref name="toState"/>'s. Called under both CPUs' queue locks with
    /// <see cref="SchedulerThread.CpuId"/> already rewritten, for a thread
    /// that is either <see cref="SchedulerThreadState.Ready"/> and queued on
    /// <paramref name="fromState"/> (a migration of a queued thread) or
    /// <see cref="SchedulerThreadState.Running"/> and in no run structure
    /// (the switch-out on <paramref name="fromState"/> evicted it because its
    /// set excludes that CPU, and it turns Ready right after the hook); in
    /// both cases the thread's load is accounted on
    /// <paramref name="fromState"/>, so the hook moves it. The state tells
    /// the two apart. A queued thread moves when a set change excludes its
    /// CPU and when <see cref="Balance"/> named it. A parked thread that
    /// <see cref="SelectCpu"/> sends to another CPU at its wake is in no run
    /// structure: it moves without this hook, and
    /// <see cref="OnThreadReady"/> on the CPU it went to is what follows, so
    /// whatever a policy saved at the park must not be tied to the CPU the
    /// thread parked on.
    /// </summary>
    /// <param name="thread">Thread being migrated.</param>
    /// <param name="fromState">CPU the thread is leaving.</param>
    /// <param name="toState">CPU the thread is joining.</param>
    void OnThreadMigrate(SchedulerThread thread, PerCpuState fromState, PerCpuState toState);

    /// <summary>
    /// Name a thread the policy wants pulled onto <paramref name="cpuState"/>
    /// from another CPU, the one <see cref="SchedulerThread.CpuId"/> names, or
    /// <see langword="null"/> for none. Called on <paramref name="cpuState"/>'s
    /// CPU, in interrupt context, when <see cref="PickNext"/> returned
    /// <see langword="null"/> and the CPU is about to run its idle thread, and
    /// from its tick once in a hundred, whatever it runs; only on a machine
    /// with several CPUs. Under no lock, with interrupts
    /// masked: what the hook reads is a snapshot, and a run structure another
    /// CPU rewrites is walked under that CPU's lock
    /// (<see cref="SchedulerManager.LockCpu"/>), one CPU at a time. The
    /// mechanism checks the answer under both CPUs' queue locks before it
    /// calls <see cref="OnThreadMigrate"/> (still Ready, still on that CPU, no
    /// CPU on its stack, its set allows <paramref name="cpuState"/>), so a
    /// stale answer is dropped, not applied. Must not allocate.
    /// </summary>
    /// <param name="cpuState">CPU asking for work.</param>
    /// <param name="allCpuStates">Every CPU the scheduler manages.</param>
    /// <returns>The thread to pull, or <see langword="null"/>.</returns>
    SchedulerThread? Balance(PerCpuState cpuState, PerCpuState[] allCpuStates);

    // ========== Dynamic Reconfiguration ==========

    /// <summary>
    /// Change a thread's priority. The meaning is policy-defined: Stride
    /// reads it as a ticket count, a real-time policy would read it as a
    /// priority level. Reached only through
    /// <see cref="SchedulerManager.SetPriority"/>, under the queue lock of
    /// the CPU the thread is assigned to, which is <paramref name="cpuState"/>.
    /// </summary>
    /// <param name="cpuState">CPU whose run structure the update rewrites.</param>
    /// <param name="thread">Thread to reprioritize.</param>
    /// <param name="priority">New policy-defined priority.</param>
    void SetPriority(PerCpuState cpuState, SchedulerThread thread, long priority);

    /// <summary>
    /// Report a thread's current priority in the same policy-defined units
    /// <see cref="SetPriority"/> takes. Called from thread context under the
    /// queue lock of the thread's CPU, on every thread snapshot the
    /// <c>SchedulerDiagnostics</c> facade takes, so it must not mutate anything.
    /// </summary>
    /// <param name="thread">Thread to query. This hook receives no <see cref="PerCpuState"/>.</param>
    /// <returns>The thread's priority, or 0 when the policy does not track one for it.</returns>
    long GetPriority(SchedulerThread thread);

    // ========== Diagnostics ==========

    /// <summary>
    /// Report how many threads are waiting in the run structure, without
    /// changing it. <c>Thread.Yield</c> switches only when it is not 0, so a
    /// count that stays 0 while threads are queued turns every yield into a
    /// plain return; the <c>SchedulerDiagnostics</c> facade reads it too. Both
    /// call it from thread context under the CPU's queue lock, which the
    /// caller holds through <see cref="SchedulerManager.LockCpu"/>, the facade
    /// around its whole walk (this count, then each index): one hook call
    /// alone would be atomic, the walk would not, and the tick could rotate
    /// the queue between the calls.
    /// </summary>
    /// <param name="cpuState">CPU to inspect.</param>
    /// <returns>The number of queued threads.</returns>
    int GetRunQueueCount(PerCpuState cpuState);

    /// <summary>
    /// Report the queued thread at a position. Same calling context as
    /// <see cref="GetRunQueueCount"/>.
    /// </summary>
    /// <param name="cpuState">CPU to inspect.</param>
    /// <param name="index">Queue position, from 0 to <see cref="GetRunQueueCount"/> exclusive.</param>
    /// <returns>The queued thread, or <see langword="null"/> when the index is out of range.</returns>
    SchedulerThread? GetRunQueueThread(PerCpuState cpuState, int index);
}
