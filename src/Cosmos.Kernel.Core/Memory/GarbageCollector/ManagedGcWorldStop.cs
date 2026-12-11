// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>
/// Allocation-free stop-the-world handshake for the existing shared heap.
/// Once managed AP scheduling is enabled, each AP's timer interrupt must save
/// an inspectable context and acknowledge before sweeping may begin.
/// This does not bootstrap AP managed runtimes or enable multicore scheduling.
/// </summary>
internal static unsafe class ManagedGcWorldStop
{
    private const uint MaxCpus = 64;
    private const int MaximumSpins = 20000000;

    // Allocated once at type initialization, never during an individual rendezvous.
    // Array elements are accessed by ref, so Roslyn can verify that the epoch
    // storage is both read and written (CS0169/CS0649/CS0414 all avoided).
    // Initialize this coordinator before enabling secondary managed execution.
    private static readonly long[] s_arrivals = new long[64];
    private static int s_collectorGate;
    private static long s_requestedEpoch;
    private static long s_releasedEpoch;

    /// <summary>
    /// Called with the interrupt's full saved thread context on the actual
    /// CPU, before its timer handler can switch to another thread.
    /// </summary>
    internal static void PollFromTimer(uint cpuId, nuint contextAddress)
    {
        long requested = Volatile.Read(ref s_requestedEpoch);
        if (requested == 0 || requested <= Volatile.Read(ref s_releasedEpoch))
        {
            return;
        }

        uint count = SchedulerManager.CpuCount;
        if (cpuId >= count || cpuId >= MaxCpus || contextAddress == 0)
        {
            return;
        }

        PerCpuState? state = SchedulerManager.GetCpuState(cpuId);
        SchedulerThread? current = state?.CurrentThread;
        if (current is null || current.StackBase == 0 || current.StackSize == 0)
        {
            // Do not ACK: the collector cannot safely walk this stack yet.
            // The initiating CPU times out instead of sweeping unsafely.
            return;
        }

        // This is the *interrupted* register frame, not our C# call stack.
        current.StackPointer = contextAddress;
        Volatile.Write(ref s_arrivals[cpuId], requested);

        // The CPU cannot resume managed execution until the collector has
        // finished scanning all stacks and sweeping the common heap.
        while (Volatile.Read(ref s_releasedEpoch) < requested)
        {
            Thread.SpinWait(1);
        }
    }

    /// <summary>
    /// Serializes competing collectors. Must be acquired *before* masking
    /// interrupts so a second collector can still service the first one's
    /// rendezvous interrupt while waiting for ownership.
    /// </summary>
    internal static CollectorOwnership AcquireCollector()
    {
        int attempts = 0;
        while (Interlocked.CompareExchange(ref s_collectorGate, 1, 0) != 0)
        {
            if (++attempts == MaximumSpins)
            {
                Panic.Halt("SMP GC: collector ownership timed out; shared heap not swept.");
            }
            Thread.SpinWait(1);
        }
        return new CollectorOwnership();
    }

    /// <summary>
    /// Call with local interrupts disabled, after acquiring the collector
    /// gate. A timeout panics: it is NEVER safe to proceed to Mark/Sweep if
    /// any participating managed CPU has failed to acknowledge.
    /// </summary>
    internal static StopScope StopOtherCpus()
    {
        uint count = SchedulerManager.CpuCount;
        if (count <= 1)
        {
            return default;
        }
        if (count > MaxCpus)
        {
            Panic.Halt("SMP GC: managed CPU count exceeds rendezvous storage.");
        }

        uint owner = SchedulerManager.GetCurrentCpuId();
        if (owner >= count)
        {
            Panic.Halt("SMP GC: calling CPU is not a registered scheduler CPU.");
        }

        // The next request is visible to AP timer interrupts only after all
        // previous release state is complete. 64-bit atomics avoid torn epochs.
        long epoch = Interlocked.Increment(ref s_requestedEpoch);
        for (int attempts = 0; attempts < MaximumSpins; attempts++)
        {
            bool ready = true;
            for (uint cpu = 0; cpu < count; cpu++)
            {
                if (cpu != owner && Volatile.Read(ref s_arrivals[cpu]) != epoch)
                {
                    ready = false;
                    break;
                }
            }
            if (ready)
            {
                return new StopScope(epoch);
            }
            Thread.SpinWait(1);
        }

        Volatile.Write(ref s_releasedEpoch, epoch);
        Panic.Halt("SMP GC: CPU stop acknowledgement timed out; collection cancelled.");
        return default;
    }

    /// <summary>True only when this CPU acknowledged the current stop epoch.</summary>
    internal static bool IsStopped(uint cpuId)
    {
        if (cpuId >= MaxCpus)
        {
            return false;
        }
        long requested = Volatile.Read(ref s_requestedEpoch);
        if (requested == 0 || requested <= Volatile.Read(ref s_releasedEpoch))
        {
            return false;
        }
        return Volatile.Read(ref s_arrivals[cpuId]) == requested;
    }

    internal readonly struct CollectorOwnership : IDisposable
    {
        public void Dispose() => Volatile.Write(ref s_collectorGate, 0);
    }

    internal readonly struct StopScope : IDisposable
    {
        private readonly long _epoch;
        internal StopScope(long epoch) => _epoch = epoch;
        public void Dispose()
        {
            if (_epoch != 0)
            {
                Volatile.Write(ref s_releasedEpoch, _epoch);
            }
        }
    }
}
