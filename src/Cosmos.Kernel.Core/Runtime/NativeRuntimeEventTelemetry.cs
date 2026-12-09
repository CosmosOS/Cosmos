// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Threading;

namespace Cosmos.Kernel.Core.Runtime;

/// <summary>The NativeAOT event exports that we record without I/O or allocation.</summary>
internal enum NativeRuntimeEventKind : byte
{
    ContentionLockCreated,
    ContentionStart,
    ContentionStop,
    WaitHandleStart,
    WaitHandleStop,
    ThreadPoolMinMaxThreads
}

/// <summary>One fixed-size, best-effort runtime diagnostic record.</summary>
internal struct NativeRuntimeEventRecord
{
    internal long Sequence;
    internal NativeRuntimeEventKind Kind;
    internal int EventId;
    internal IntPtr LockOrHandle;
    internal IntPtr DeclaringType;
    internal string? MethodName;
    internal int LockLevel;
    internal int WorkerMinimum;
    internal int WorkerMaximum;
    internal int IoMinimum;
    internal int IoMaximum;
}

/// <summary>
/// Bounded record of NativeAOT lock, wait, and thread-pool events. Unlike the
/// former no-op exports, each event retains its arguments for crash analysis.
/// No serial output, heap allocation per event, filesystem dependency, or
/// blocking lock is introduced into the runtime's contention paths.
/// Records can be overwritten after 256 events. Readers detect in-flight
/// writes using the published sequence; they must tolerate missed entries.
/// </summary>
internal static class NativeRuntimeEventTelemetry
{
    private const int Capacity = 256;
    private static readonly NativeRuntimeEventRecord[] s_recent = new NativeRuntimeEventRecord[Capacity];
    private static long s_sequence;

    internal static long LatestSequence => Interlocked.Read(ref s_sequence);

    internal static void Record(NativeRuntimeEventKind kind, int eventId, IntPtr lockOrHandle,
        IntPtr declaringType, string? methodName, int lockLevel)
    {
        long sequence = Interlocked.Increment(ref s_sequence);
        int slot = (int)((sequence - 1) & (Capacity - 1));
        // Sequence 0 is unpublished. A reader only accepts a matching positive
        // sequence, checked both before and after copying the record.
        Volatile.Write(ref s_recent[slot].Sequence, 0);
        s_recent[slot].Kind = kind;
        s_recent[slot].EventId = eventId;
        s_recent[slot].LockOrHandle = lockOrHandle;
        s_recent[slot].DeclaringType = declaringType;
        s_recent[slot].MethodName = methodName;
        s_recent[slot].LockLevel = lockLevel;
        s_recent[slot].WorkerMinimum = 0;
        s_recent[slot].WorkerMaximum = 0;
        s_recent[slot].IoMinimum = 0;
        s_recent[slot].IoMaximum = 0;
        Volatile.Write(ref s_recent[slot].Sequence, sequence);
    }

    internal static void RecordThreadPool(int workerMin, int workerMax, int ioMin, int ioMax)
    {
        long sequence = Interlocked.Increment(ref s_sequence);
        int slot = (int)((sequence - 1) & (Capacity - 1));
        Volatile.Write(ref s_recent[slot].Sequence, 0);
        s_recent[slot].Kind = NativeRuntimeEventKind.ThreadPoolMinMaxThreads;
        s_recent[slot].EventId = 0;
        s_recent[slot].LockOrHandle = IntPtr.Zero;
        s_recent[slot].DeclaringType = IntPtr.Zero;
        s_recent[slot].MethodName = null;
        s_recent[slot].LockLevel = 0;
        s_recent[slot].WorkerMinimum = workerMin;
        s_recent[slot].WorkerMaximum = workerMax;
        s_recent[slot].IoMinimum = ioMin;
        s_recent[slot].IoMaximum = ioMax;
        Volatile.Write(ref s_recent[slot].Sequence, sequence);
    }

    internal static bool TryRead(long sequence, out NativeRuntimeEventRecord record)
    {
        record = default;
        if (sequence <= 0 || sequence > LatestSequence ||
            LatestSequence - sequence >= Capacity)
        {
            return false;
        }

        int slot = (int)((sequence - 1) & (Capacity - 1));
        if (Volatile.Read(ref s_recent[slot].Sequence) != sequence)
        {
            return false;
        }

        NativeRuntimeEventRecord snapshot = s_recent[slot];
        if (Volatile.Read(ref s_recent[slot].Sequence) != sequence)
        {
            return false;
        }

        record = snapshot;
        return true;
    }
}
