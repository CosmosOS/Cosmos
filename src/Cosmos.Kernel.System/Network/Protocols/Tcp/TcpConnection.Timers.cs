// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using System.Net.Sockets;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The timers: the one timer a connection arms for an acknowledgment, for
/// room in the peer's window, for the peer's FIN or for the end of TIME_WAIT,
/// the alarm that runs the timers that are due, and the retransmission
/// timeout taken from round trip samples (RFC 6298).
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// The retransmission timeout before a round trip was measured (RFC 6298,
    /// section 2.1).
    /// </summary>
    private const int InitialRetransmissionTimeoutMs = 1000;

    /// <summary>
    /// The lowest retransmission timeout. RFC 6298 asks for one second,
    /// which a loss on a local network, whose round trips take under a
    /// millisecond, would pay in full; Linux uses 200 ms (TCP_RTO_MIN).
    /// </summary>
    private const int MinimumRetransmissionTimeoutMs = 200;

    /// <summary>
    /// How many times the oldest unacknowledged segment is sent again, or a
    /// closed window probed, with no answer before the connection is given
    /// up. With the timeout doubling from 200 ms, the last try expires after
    /// about 100 seconds; Linux's default (tcp_retries2) is 15.
    /// </summary>
    private const int MaximumRetransmissions = 8;

    /// <summary>
    /// How many times a SYN or SYN|ACK is sent again, as Linux's
    /// tcp_synack_retries default: 1, 3, 7, 15 and 31 seconds after the
    /// first, the handshake given up 32 seconds after the last. A SYN|ACK
    /// goes through them all; a connect stops sooner, since Connect waits 5
    /// seconds.
    /// </summary>
    private const int MaximumHandshakeRetransmissions = 5;

    /// <summary>
    /// How often the timers run: the retransmission timeouts and window
    /// probes, 200 ms and longer, and the ends of FIN_WAIT2 and TIME_WAIT.
    /// </summary>
    private const int TimerTickMs = 50;

    /// <summary>
    /// The highest retransmission timeout, the bound RFC 6298 (section 2.5)
    /// allows at 60 seconds or more. Only the Network suite sets it, to see
    /// a connection given up within a cell.
    /// </summary>
    internal static int MaximumRetransmissionTimeoutMs { get; set; } = 60_000;

    /// <summary>
    /// How long a connection no socket owns waits in FIN_WAIT2 for the
    /// peer's FIN, 60 seconds as on Linux (tcp_fin_timeout). RFC 9293 sets
    /// no bound, and a peer that crashed or lost its link never sends that
    /// FIN. Only the Network suite sets it, to see the wait end within a
    /// cell.
    /// </summary>
    internal static int FinWait2TimeoutMs { get; set; } = 60_000;

    /// <summary>
    /// The recurring alarm that runs the timers, 0 until the first timer is
    /// armed once the scheduler runs. Set under the stack's lock.
    /// </summary>
    private static ulong s_timerAlarm;

    /// <summary>
    /// When the timer expires, a <see cref="Stopwatch"/> timestamp, 0 when it
    /// is off. One timer per connection, armed for what the connection waits
    /// for: an acknowledgment, room in the peer's window, the peer's FIN once
    /// no socket owns the connection, or the end of TIME_WAIT.
    /// </summary>
    private long _timerDeadline;

    private int _retransmitTimeoutMs = InitialRetransmissionTimeoutMs;

    /// <summary>
    /// How many times in a row the timer sent a segment again with nothing
    /// acknowledged, or probed a closed window with no answer. The SYN
    /// <see cref="ProcessSynSent"/> sends again behind a reset counts as
    /// one.
    /// </summary>
    private int _retransmissions;

    /// <summary>Whether a segment's round trip is being timed: the one that ends at <see cref="_roundTripSequence"/>, sent at <see cref="_roundTripStart"/>.</summary>
    private bool _timingRoundTrip;

    private uint _roundTripSequence;

    private long _roundTripStart;

    /// <summary>The smoothed round trip time, -1 before the first sample (RFC 6298).</summary>
    private int _smoothedRoundTripMs = -1;

    private int _roundTripVarianceMs;

    /// <summary>
    /// Runs the timers that are due: retransmissions, window probes and the
    /// ends of FIN_WAIT2 and TIME_WAIT, and removes the detached connections
    /// that reached CLOSED. A recurring alarm calls it once the scheduler
    /// runs, in thread context; without one, the waits of the socket plug
    /// call it through <see cref="PollTimers"/>. Takes the stack's lock, and
    /// sends what the timers queued once it lets the lock go, without waiting
    /// for a peer that does not answer: the other connections' timers run on
    /// the same thread.
    /// </summary>
    private static void RunTimers()
    {
        long now = Stopwatch.GetTimestamp();
        using (NetworkStackLock.Enter())
        {
            for (int i = Connections.Count - 1; i >= 0; i--)
            {
                TcpConnection connection = Connections[i];
                if (connection._timerDeadline != 0 && now - connection._timerDeadline >= 0)
                {
                    connection.OnTimer();
                    connection.SignalChanged();
                }

                if (connection.Detached && connection.Status == Status.CLOSED)
                {
                    RemoveAt(i);
                }
            }
        }

        NetworkStack.Update(waitForNextHop: false);
    }

    /// <summary>
    /// Runs the timers from a thread that waits on a connection, when no
    /// alarm runs them: in a kernel without the scheduler. Any thread.
    /// </summary>
    internal static void PollTimers()
    {
        if (Volatile.Read(ref s_timerAlarm) == 0)
        {
            RunTimers();
        }
    }

    /// <summary>
    /// Starts the recurring alarm that runs the timers, the first time one is
    /// armed once the scheduler runs. Under the stack's lock, so two threads
    /// never start two alarms.
    /// </summary>
    private static void EnsureTimersRun()
    {
        if (s_timerAlarm != 0 || !SchedulerManager.IsRunning)
        {
            return;
        }

        s_timerAlarm = AlarmManager.ScheduleRecurring(RunTimers, TimeSpan.FromMilliseconds(TimerTickMs));
    }

    /// <summary>
    /// Acts on the timer once it expired: ends FIN_WAIT2 or TIME_WAIT, sends
    /// the SYN, the SYN|ACK or the oldest unacknowledged segment again with
    /// the timeout doubled, or probes a closed window. Past
    /// <see cref="MaximumHandshakeRetransmissions"/> a handshake a listening
    /// port started is dropped and a connect is given up; past
    /// <see cref="MaximumRetransmissions"/> a connection whose peer
    /// acknowledges nothing, or answers no probe, is given up. Under the
    /// stack's lock.
    /// </summary>
    private void OnTimer()
    {
        _timerDeadline = 0;
        switch (Status)
        {
            case Status.FIN_WAIT2:
            case Status.TIME_WAIT:
                // FIN_WAIT2 ends without a reset, as on Linux: the peer may
                // still read what it received before our FIN, which a reset
                // can make it lose.
                Status = Status.CLOSED;
                return;
            case Status.SYN_SENT:
            case Status.SYN_RECEIVED:
                if (_retransmissions >= MaximumHandshakeRetransmissions)
                {
                    if (Status == Status.SYN_RECEIVED)
                    {
                        DropHandshake();
                    }
                    else
                    {
                        Abort(SocketError.TimedOut);
                    }

                    return;
                }

                _retransmissions++;
                BackOff();
                TransmitControl(Status == Status.SYN_SENT ? TcpFlags.SYN : TcpFlags.SYN | TcpFlags.ACK, TCB.ISS);
                ArmTimer(_retransmitTimeoutMs);
                return;
            case Status.ESTABLISHED:
            case Status.CLOSE_WAIT:
            case Status.FIN_WAIT1:
            case Status.CLOSING:
            case Status.LAST_ACK:
                break;
            default:
                return;
        }

        bool inFlight = TCB.SndNxt != TCB.SndUna;
        if (!inFlight && (UnsentLength == 0 || TCB.SndWnd != 0))
        {
            return;
        }

        if (_retransmissions >= MaximumRetransmissions)
        {
            Serial.WriteString("[TCP] No acknowledgment after the last retransmission or window probe, connection given up\n");
            Abort(SocketError.TimedOut);
            return;
        }

        _retransmissions++;
        BackOff();
        if (inFlight)
        {
            _recover = TCB.SndNxt;
            _recovering = true;
            _duplicateAcknowledgments = 0;
            RetransmitFirst();
        }
        else
        {
            // Nothing in flight, bytes wait behind a closed window. The probe
            // is a segment the peer acknowledged already, which it answers
            // with its window, as Linux probes. The answer starts the count
            // over: a peer may keep its window closed for as long as it
            // answers (RFC 9293, section 3.8.6.1).
            TransmitControl(TcpFlags.ACK, TCB.SndUna - 1);
        }

        ArmTimer(_retransmitTimeoutMs);
    }

    /// <summary>
    /// Bounds the wait for the peer's FIN, <see cref="FinWait2TimeoutMs"/>
    /// from the time the connection is both in FIN_WAIT2 and detached.
    /// Either can come second: the acknowledgment of our FIN, on the kit
    /// worker, or the end of the socket's close. What the peer sends until
    /// then is still acknowledged and does not extend the wait. Under the
    /// stack's lock.
    /// </summary>
    private void ArmFinWait2Timer()
    {
        if (Detached && Status == Status.FIN_WAIT2)
        {
            ArmTimer(FinWait2TimeoutMs);
        }
    }

    /// <summary>
    /// Sets the timer from what the connection waits for: an acknowledgment
    /// while bytes are in flight, room while bytes wait behind a closed
    /// window, nothing otherwise. Under the stack's lock.
    /// </summary>
    private void RestartTimer()
    {
        if (TCB.SndNxt != TCB.SndUna || (UnsentLength > 0 && TCB.SndWnd == 0))
        {
            ArmTimer(_retransmitTimeoutMs);
        }
        else
        {
            _timerDeadline = 0;
        }
    }

    /// <summary>Arms the timer <paramref name="milliseconds"/> from now. Under the stack's lock.</summary>
    private void ArmTimer(int milliseconds)
    {
        long deadline = Stopwatch.GetTimestamp() + (milliseconds * Stopwatch.Frequency / 1000);
        _timerDeadline = deadline == 0 ? 1 : deadline;
        EnsureTimersRun();
    }

    /// <summary>
    /// Doubles the retransmission timeout, up to its bound, after the timer
    /// expired (RFC 6298, section 5.5). Under the stack's lock.
    /// </summary>
    private void BackOff()
    {
        _retransmitTimeoutMs = Math.Min(_retransmitTimeoutMs * 2, MaximumRetransmissionTimeoutMs);
        _timingRoundTrip = false;
    }

    /// <summary>
    /// Times the segment that ends at <paramref name="sequenceEnd"/>, unless
    /// one is timed already. Under the stack's lock.
    /// </summary>
    private void StartRoundTrip(uint sequenceEnd)
    {
        if (!_timingRoundTrip)
        {
            _timingRoundTrip = true;
            _roundTripSequence = sequenceEnd;
            _roundTripStart = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>
    /// Takes a round trip sample once <paramref name="acknowledgment"/> covers
    /// the timed segment, and derives the retransmission timeout from the
    /// samples (RFC 6298, section 2), the timer's tick standing for the
    /// clock granularity. Under the stack's lock.
    /// </summary>
    private void TakeRoundTrip(uint acknowledgment)
    {
        if (!_timingRoundTrip || SequenceBefore(acknowledgment, _roundTripSequence))
        {
            return;
        }

        _timingRoundTrip = false;
        int sample = (int)Math.Min((Stopwatch.GetTimestamp() - _roundTripStart) * 1000 / Stopwatch.Frequency, MaximumRetransmissionTimeoutMs);
        if (_smoothedRoundTripMs < 0)
        {
            _smoothedRoundTripMs = sample;
            _roundTripVarianceMs = sample / 2;
        }
        else
        {
            _roundTripVarianceMs = ((3 * _roundTripVarianceMs) + Math.Abs(_smoothedRoundTripMs - sample)) / 4;
            _smoothedRoundTripMs = ((7 * _smoothedRoundTripMs) + sample) / 8;
        }

        _retransmitTimeoutMs = Math.Clamp(_smoothedRoundTripMs + Math.Max(TimerTickMs, 4 * _roundTripVarianceMs),
            MinimumRetransmissionTimeoutMs, MaximumRetransmissionTimeoutMs);
    }
}
