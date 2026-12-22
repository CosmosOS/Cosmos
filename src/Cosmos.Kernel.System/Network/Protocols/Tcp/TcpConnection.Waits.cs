// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Kernel.HAL.DriverKit.Threading;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The waits: the change count a segment, a timer or a close moves, and the
/// threads that sleep until it moves, or until the connection reaches or
/// leaves a status.
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// The longest a status wait sleeps between two looks when no change
    /// wakes it. Without the scheduler nothing sleeps: the wait looks again
    /// at once, and runs the timers at each look.
    /// </summary>
    private const int WaitSliceMs = 10;

    /// <summary>
    /// Every thread waiting for a change of the connection, woken all at once
    /// when a segment, a timer or a close changes it: a thread waiting for
    /// bytes, for room in the send buffer or for a status looks again.
    /// </summary>
    private readonly KernelConditionVariable _changed = new();

    /// <summary>
    /// How many times the connection changed, moved under the stack's lock
    /// with the change. A wait passes the count it read before its look, and
    /// sleeps only while the count is still that one.
    /// </summary>
    private int _changes;

    /// <summary>
    /// How many times the connection changed. A wait reads it before its
    /// look at the connection and hands it to <see cref="WaitChanged"/>.
    /// Any thread.
    /// </summary>
    internal int ChangeCount => Volatile.Read(ref _changes);

    /// <summary>
    /// Counts a change and wakes every thread waiting for one. Under the
    /// stack's lock, which a waiter holds from its check of the count to
    /// its sleep.
    /// </summary>
    private void SignalChanged()
    {
        Volatile.Write(ref _changes, _changes + 1);
        _changed.SignalAll();
    }

    /// <summary>
    /// Waits until the connection changed since <paramref name="seen"/>, a
    /// <see cref="ChangeCount"/> read before the caller's look at it, at most
    /// <paramref name="timeoutMs"/>. A change between the look and the wait
    /// ends it at once. Thread context, without the stack's lock: a hold the
    /// caller kept would last through the wait.
    /// </summary>
    internal void WaitChanged(int seen, uint timeoutMs)
    {
        PollTimers();
        using (NetworkStackLock.Enter())
        {
            if (_changes == seen)
            {
                NetworkStackLock.Wait(_changed, timeoutMs);
            }
        }
    }

    /// <summary>
    /// Waits until the connection reaches <paramref name="status"/>, at most
    /// <paramref name="timeout"/> milliseconds. The wait ends on the segment
    /// or the timer that moves the status. Thread context.
    /// </summary>
    /// <returns>Whether the connection is in <paramref name="status"/>.</returns>
    public bool WaitStatus(Status status, int timeout)
    {
        long deadline = Stopwatch.GetTimestamp() + (timeout * Stopwatch.Frequency / 1000);
        int seen = ChangeCount;
        while (Status != status && Stopwatch.GetTimestamp() - deadline < 0)
        {
            WaitChanged(seen, SliceBefore(deadline));
            seen = ChangeCount;
        }

        return Status == status;
    }

    /// <summary>
    /// Waits until the connection leaves <paramref name="status"/>, at most
    /// <paramref name="timeout"/> milliseconds. The wait ends on the segment
    /// or the timer that moves the status. Thread context.
    /// </summary>
    /// <returns>Whether the connection left <paramref name="status"/>.</returns>
    public bool WaitLeaveStatus(Status status, int timeout)
    {
        long deadline = Stopwatch.GetTimestamp() + (timeout * Stopwatch.Frequency / 1000);
        int seen = ChangeCount;
        while (Status == status && Stopwatch.GetTimestamp() - deadline < 0)
        {
            WaitChanged(seen, SliceBefore(deadline));
            seen = ChangeCount;
        }

        return Status != status;
    }

    /// <summary>
    /// How long a wait sleeps before its next look: a slice, or what is left
    /// before <paramref name="deadline"/>, a <see cref="Stopwatch"/>
    /// timestamp, when that is shorter, at least a millisecond.
    /// </summary>
    internal static uint SliceBefore(long deadline)
    {
        long left = (deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
        return (uint)Math.Clamp(left, 1, WaitSliceMs);
    }
}
