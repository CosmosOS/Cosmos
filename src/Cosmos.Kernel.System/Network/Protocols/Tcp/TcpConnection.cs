// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

/*
* PROJECT:          Cosmos OS Development
* CONTENT:          TCP Connection
* PROGRAMMERS:      Valentin Charbonnier <valentinbreiz@gmail.com>
*                   Port of Cosmos Code.
*/

using System.Diagnostics;
using System.Net.Sockets;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// Used to manage the TCP state machine.
/// Handle received packets according to current TCP connection Status. Also contains TCB (Transmission Control Block) information.
/// </summary>
/// <remarks>
/// See <a href="https://datatracker.ietf.org/doc/html/rfc793">RFC 793</a> for more information.
/// </remarks>
internal class TcpConnection : IDisposable
{
    /// <summary>
    /// The TCP window size, which bounds the receive buffer too: the peer may
    /// send this much past the bytes the application read before it waits
    /// for the window to open again. 32 KiB (23 full segments) fits the 32
    /// receive descriptors of an e1000 between two drains, where the
    /// controller's interrupt does not reach the kernel and a timer drains
    /// it; at 8 KiB a download ran at 8 KiB per round trip.
    /// </summary>
    public const ushort TcpWindowSize = 32768;

    /// <summary>
    /// The maximum segment size the SYN segments announce over IPv4: a
    /// 1500 byte Ethernet payload less the IPv4 and TCP headers (20 bytes
    /// each). The drivers take frames up to 2048 bytes.
    /// </summary>
    private const ushort MaximumSegmentSizeIPv4 = 1460;

    /// <summary>
    /// The maximum segment size the SYN segments announce over IPv6: a
    /// 1500 byte Ethernet payload less the 40 byte IPv6 header and the
    /// 20 byte TCP header.
    /// </summary>
    private const ushort MaximumSegmentSizeIPv6 = 1440;

    /// <summary>
    /// The most bytes the send buffer holds: the ones sent and not
    /// acknowledged yet, then the ones waiting for room in the peer's
    /// window. A send blocks while it is full, so what a connection holds to
    /// send stays within 32 KiB whatever the application writes.
    /// </summary>
    internal const int SendBufferSize = 32768;

    /// <summary>
    /// The segment size this end sends until the peer announces one: a
    /// sender that receives no maximum segment size option assumes 536
    /// bytes (RFC 9293, section 3.7.1).
    /// </summary>
    private const ushort DefaultSendSegmentSize = 536;

    /// <summary>
    /// The smallest segment size a peer's option is taken at, Linux's
    /// TCP_MIN_SND_MSS: a peer that announces less would have this end cut
    /// what it sends into a flood of tiny segments.
    /// </summary>
    private const ushort MinimumSendSegmentSize = 48;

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
    /// The highest retransmission timeout, the bound RFC 6298 (section 2.5)
    /// allows at 60 seconds or more.
    /// </summary>
    private const int MaximumRetransmissionTimeoutMs = 60_000;

    /// <summary>
    /// How many times the oldest unacknowledged segment is sent again before
    /// the connection is given up. With the timeout doubling from 200 ms,
    /// the last try expires after about 100 seconds; Linux's default
    /// (tcp_retries2) is 15.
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
    /// The duplicate acknowledgments that tell a segment was lost, which is
    /// then sent again without waiting for the timeout (RFC 5681, section
    /// 3.2).
    /// </summary>
    private const int DuplicateAcknowledgmentThreshold = 3;

    /// <summary>
    /// How long a connection stays in TIME_WAIT: twice the maximum segment
    /// lifetime, 60 seconds as on Linux (TCP_TIMEWAIT_LEN). It answers a FIN
    /// the peer sends again because our acknowledgment of it was lost, and
    /// keeps a late segment of this connection out of a new one between the
    /// same ends.
    /// </summary>
    private const int TimeWaitMs = 60_000;

    /// <summary>
    /// The most connections kept in TIME_WAIT. A server that closes first
    /// leaves one per request, and each takes a slot every lookup of the
    /// connection table scans; past this count the oldest one ends early, as
    /// lwIP does when it runs out of control blocks.
    /// </summary>
    private const int MaximumTimeWaitConnections = 64;

    /// <summary>
    /// The most connections a listening port holds for a socket to accept:
    /// handshakes in progress and connections no socket accepted yet, each
    /// keeping what its peer sent. A listen's backlog is cut to it; .NET's
    /// <c>TcpListener.Start()</c> and <c>Socket.Listen()</c> ask for
    /// <see cref="int.MaxValue"/>, which Linux cuts to somaxconn (4096).
    /// </summary>
    private const int MaximumBacklog = 64;

    /// <summary>
    /// How often the timers run: the retransmission timeouts and window
    /// probes, 200 ms and longer, and the end of TIME_WAIT.
    /// </summary>
    private const int TimerTickMs = 50;

    /// <summary>
    /// The longest a status wait sleeps between two looks when no change
    /// wakes it. Without the scheduler nothing sleeps: the wait looks again
    /// at once, and runs the timers at each look.
    /// </summary>
    private const int WaitSliceMs = 10;

    /// <summary>
    /// The first port of the dynamic range <see cref="GetDynamicPort"/> hands out.
    /// </summary>
    public const ushort DynamicPortStart = 49152;

    private static ushort s_nextPort = DynamicPortStart;

    // A plain counter, not the clock-driven initial sequence number generator RFC 793 describes.
    private static uint s_sequenceCounter = 1000;

    /// <summary>
    /// The recurring alarm that runs the timers, 0 until the first timer is
    /// armed once the scheduler runs. Set under the stack's lock.
    /// </summary>
    private static ulong s_timerAlarm;

    /// <summary>
    /// A list of currently active connections.
    /// </summary>
    private static List<TcpConnection> Connections { get; } = [];

    /// <summary>
    /// String / enum correspondence (used for debugging)
    /// </summary>
    public static readonly string[] Table =
    [
        "LISTEN",
        "SYN_SENT",
        "SYN_RECEIVED",
        "ESTABLISHED",
        "FIN_WAIT1",
        "FIN_WAIT2",
        "CLOSE_WAIT",
        "CLOSING",
        "LAST_ACK",
        "TIME_WAIT",
        "CLOSED"
    ];

    #region TCB

    /// <summary>
    /// The local end-point.
    /// </summary>
    public EndPoint LocalEndPoint { get; }

    /// <summary>
    /// The remote end-point.
    /// </summary>
    public EndPoint RemoteEndPoint { get; }

    /// <summary>
    /// The connection Transmission Control Block.
    /// </summary>
    public TransmissionControlBlock TCB { get; }

    #endregion

    /// <summary>
    /// The connection status.
    /// </summary>
    public Status Status { get; set; }

    /// <summary>
    /// Whether the connection has been detached from its owning socket:
    /// Close() already returned but the peer has not finished the FIN
    /// handshake yet. A detached state machine keeps processing packets in
    /// the background and is removed from <see cref="Connections"/> as soon
    /// as it reaches <see cref="Status.CLOSED"/>. A handshake a listening
    /// port started that failed is detached too: no socket will own it.
    /// </summary>
    public bool Detached { get; set; }

    /// <summary>
    /// Why the connection ended, when it failed rather than closed: the peer
    /// reset or refused it (<see cref="SocketError.ConnectionReset"/>,
    /// <see cref="SocketError.ConnectionRefused"/>), or stopped
    /// acknowledging (<see cref="SocketError.TimedOut"/>).
    /// <see cref="SocketError.Success"/> otherwise.
    /// </summary>
    public SocketError Error { get; private set; } = SocketError.Success;

    /// <summary>
    /// The bytes waiting to leave or to be acknowledged, the ones at
    /// <see cref="TransmissionControlBlock.SndUna"/> first, from
    /// <see cref="_sendOffset"/>. Borrowed from <see cref="TcpBufferPool"/>
    /// when bytes are queued, grown up to <see cref="SendBufferSize"/>, and
    /// given back once the peer acknowledged them all or the connection
    /// ends: empty while nothing waits, unless the pool had no room for it
    /// and the connection kept it. Under the stack's lock.
    /// </summary>
    private byte[] _send = [];

    private int _sendOffset;

    /// <summary>
    /// How many bytes <see cref="_send"/> holds: the ones in flight, then the
    /// ones not sent yet.
    /// </summary>
    private int _sendLength;

    /// <summary>Whether a close asked for a FIN after the bytes the send buffer holds.</summary>
    private bool _finQueued;

    /// <summary>Whether that FIN went out; it takes the sequence number after the last byte.</summary>
    private bool _finSent;

    /// <summary>
    /// The largest segment this end sends: the size the peer's SYN
    /// announced, at most the one this end announced.
    /// </summary>
    private ushort _sendSegmentSize = DefaultSendSegmentSize;

    /// <summary>
    /// The listening connection whose port a peer's SYN opened this one on,
    /// until a socket accepts it or its handshake fails. Under the stack's
    /// lock.
    /// </summary>
    private TcpConnection? _listener;

    /// <summary>
    /// On a listening connection, the connections the port's SYNs opened
    /// that no socket accepted yet, in the order the SYNs came: handshakes
    /// in progress, and connections <see cref="TryAccept"/> hands out.
    /// Created by the first SYN. Under the stack's lock.
    /// </summary>
    private List<TcpConnection>? _children;

    /// <summary>
    /// On a listening connection, how many connections
    /// <see cref="_children"/> holds at most.
    /// </summary>
    private int _backlog = MaximumBacklog;

    /// <summary>
    /// When the timer expires, a <see cref="Stopwatch"/> timestamp, 0 when it
    /// is off. One timer per connection, armed for what the connection waits
    /// for: an acknowledgment, room in the peer's window, or the end of
    /// TIME_WAIT.
    /// </summary>
    private long _timerDeadline;

    private int _retransmitTimeoutMs = InitialRetransmissionTimeoutMs;

    /// <summary>How many times in a row the timer expired with nothing acknowledged.</summary>
    private int _retransmissions;

    private int _duplicateAcknowledgments;

    /// <summary>
    /// Whether the segments up to <see cref="_recover"/> are being sent again
    /// one at a time: each acknowledgment that stops short of it sends the
    /// next one at once, so a peer that dropped the segments after a loss
    /// gets them back a round trip apart, not a timeout apart.
    /// </summary>
    private bool _recovering;

    private uint _recover;

    /// <summary>Whether a segment's round trip is being timed: the one that ends at <see cref="_roundTripSequence"/>, sent at <see cref="_roundTripStart"/>.</summary>
    private bool _timingRoundTrip;

    private uint _roundTripSequence;

    private long _roundTripStart;

    /// <summary>The smoothed round trip time, -1 before the first sample (RFC 6298).</summary>
    private int _smoothedRoundTripMs = -1;

    private int _roundTripVarianceMs;

    /// <summary>
    /// Every thread waiting for a change of the connection, woken all at once
    /// when a segment, a timer or a close changes it: a thread waiting for
    /// bytes, for room in the send buffer or for a status looks again.
    /// </summary>
    private readonly ConditionVariable _changed = new();

    /// <summary>
    /// How many times the connection changed, moved under the stack's lock
    /// with the change. A wait passes the count it read before its look, and
    /// sleeps only while the count is still that one.
    /// </summary>
    private int _changes;

    /// <summary>
    /// The received bytes not read yet, from <see cref="_dataOffset"/>.
    /// Borrowed from <see cref="TcpBufferPool"/> when bytes arrive, grown up
    /// to <see cref="TcpWindowSize"/>, which the window the connection
    /// announces keeps the peer within, and given back once the application
    /// read them all or the connection ends: empty while nothing waits. The
    /// receive path appends on the kit worker under the stack's lock
    /// (<see cref="NetworkStackLock"/>), and every other access takes the
    /// same lock.
    /// </summary>
    private byte[] _data = [];
    /// <summary>
    /// Holds real data length as _data is usually longer.
    /// </summary>
    private int _dataLength;

    private int _dataOffset;

    /// <summary>
    /// The right edge of the window the last segment sent announced,
    /// RCV.NXT+RCV.WND in RFC 9293: the sequence number past the last byte
    /// the peer may send. Set once RcvNxt is known, moved on by
    /// <see cref="AnnounceWindow"/> and never back. Under the stack's lock.
    /// </summary>
    private uint _receiveEdge;

    /// <summary>
    /// The received bytes not consumed yet, unsynchronized: the receive path
    /// appends to them on the kit worker and may move them to a bigger array
    /// at any moment. The hosted tests read it; kernel code uses
    /// <see cref="DataLength"/> and <see cref="ReadData"/>.
    /// </summary>
    public ReadOnlySpan<byte> Data => _data.AsSpan().Slice(_dataOffset, _dataLength);

    /// <summary>
    /// How many received bytes wait to be consumed. A single read of one
    /// field, so any thread may take it without the stack's lock: it never
    /// sees a half-updated buffer, only a count the receive path may raise
    /// right after.
    /// </summary>
    public int DataLength => Volatile.Read(ref _dataLength);

    private TcpConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        LocalEndPoint = new EndPoint(localIp, localPort);
        RemoteEndPoint = new EndPoint(remoteIp, remotePort);
        TCB = new TransmissionControlBlock();
    }

    #region Static

    /// <summary>
    /// Creates a TCP connection object.
    /// </summary>
    /// <returns>The new <see cref="TcpConnection"/>, registered in the connection table.</returns>
    internal static TcpConnection CreateNewConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        return CreateConnection(localPort, remotePort, localIp, remoteIp);
    }

    /// <summary>
    /// Creates a connection and adds it to the table, under the stack's lock:
    /// the kit worker looks connections up in the same table, and
    /// <see cref="List{T}.Add"/> counts the new slot before it stores into it.
    /// A caller that sets the connection up further before the worker may
    /// see it (its status, its end points) holds the lock around both.
    /// </summary>
    /// <returns>The new <see cref="TcpConnection"/>, registered in the connection table.</returns>
    public static TcpConnection CreateConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        TcpConnection tcp = new(localPort, remotePort, localIp, remoteIp);
        using (NetworkStackLock.Enter())
        {
            Connections.Add(tcp);
        }

        return tcp;
    }

    /// <summary>
    /// Gets a dynamic port (simple incrementing approach for AOT compatibility).
    /// </summary>
    /// <returns>A port no registered connection uses locally, or 0 when all <paramref name="tries"/> ports tried are in use.</returns>
    public static ushort GetDynamicPort(int tries = 10)
    {
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < tries; i++)
            {
                ushort port = s_nextPort++;
                if (s_nextPort >= 65535)
                {
                    s_nextPort = DynamicPortStart;
                }

                if (!IsLocalPortInUse(port))
                {
                    return port;
                }
            }

            return 0;
        }
    }

    /// <summary>
    /// Whether a connection in the table uses <paramref name="port"/> locally.
    /// Under the stack's lock: the kit worker removes closed connections from
    /// the table, which would skip an entry or break an enumerator mid-scan.
    /// </summary>
    private static bool IsLocalPortInUse(ushort port)
    {
        for (int i = 0; i < Connections.Count; i++)
        {
            if (Connections[i].LocalEndPoint.Port == port)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets a TCP connection object that matches the specified local and remote ports and addresses.
    /// Called by the receive path, under the stack's lock.
    /// </summary>
    internal static TcpConnection? GetConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.Equals(localPort, remotePort, localIp, remoteIp))
            {
                return connection;
            }
        }

        // A listener answers for any remote end, so it is only picked once no
        // established connection matched.
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.LocalEndPoint.Port == localPort && connection.Status == Status.LISTEN)
            {
                return connection;
            }
        }

        return null;
    }

    /// <summary>
    /// Hands a received segment to the connection its four-tuple names. A
    /// SYN that opens a new connection between the ends of one in TIME_WAIT,
    /// past that one's sequence numbers, ends it and goes to the listener,
    /// and the new connection's sequence numbers start past the old one's
    /// (RFC 1122, section 4.2.2.13). Under the stack's lock.
    /// </summary>
    internal static void Deliver(TcpPacket packet)
    {
        TcpConnection? connection = GetConnection(packet.DestinationPort, packet.SourcePort, packet.DestinationIP, packet.SourceIP);
        if (connection is { Status: Status.TIME_WAIT } && packet._syn && !packet._ack
            && !SequenceBefore(packet.SequenceNumber, connection.TCB.RcvNxt))
        {
            // Past the last number the old connection sent, with the margin
            // Linux adds (tcp_timewait_state_process): a late segment of the
            // old connection then falls before the new one's window.
            uint firstSequence = connection.TCB.SndNxt + ushort.MaxValue + 2;
            if (SequenceBefore(s_sequenceCounter, firstSequence))
            {
                s_sequenceCounter = firstSequence;
            }

            connection.Status = Status.CLOSED;
            connection._timerDeadline = 0;
            RemoveConnection(connection);
            connection = GetConnection(packet.DestinationPort, packet.SourcePort, packet.DestinationIP, packet.SourceIP);
        }

        connection?.ReceiveData(packet);
    }

    /// <summary>
    /// Runs the timers that are due: retransmissions, window probes and the
    /// ends of TIME_WAIT, and removes the detached connections that reached
    /// CLOSED. A recurring alarm calls it once the scheduler runs, in thread
    /// context; without one, the waits of the socket plug call it through
    /// <see cref="PollTimers"/>. Takes the stack's lock, and sends what the
    /// timers queued once it lets the lock go.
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
                    connection.Dispose();
                    Connections.RemoveAt(i);
                }
            }
        }

        NetworkStack.Update();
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
    /// Whether <paramref name="a"/> comes before <paramref name="b"/> in the
    /// sequence space, which wraps at 2^32 (RFC 9293, section 3.4).
    /// </summary>
    private static bool SequenceBefore(uint a, uint b)
    {
        return (int)(a - b) < 0;
    }

    /// <summary>
    /// Removes a TCP connection object that matches the specified local and remote ports and addresses.
    /// </summary>
    /// <returns>True when a connection was removed, false when none matched.</returns>
    public static bool RemoveConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        // Locked from the search to the removal, for the same reason as the
        // overload below.
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < Connections.Count; i++)
            {
                TcpConnection conn = Connections[i];
                if (conn.Equals(localPort, remotePort, localIp, remoteIp))
                {
                    conn.Dispose();
                    Connections.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Removes a TCP connection object by reference.
    /// </summary>
    /// <returns>True when the connection was removed, false when it was not registered.</returns>
    public static bool RemoveConnection(TcpConnection connection)
    {
        // Locked from the search to the removal: the kit worker reaps closed
        // connections from the same table, and an index found before it
        // removed an earlier entry would take out the next connection
        // instead.
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < Connections.Count; i++)
            {
                TcpConnection conn = Connections[i];
                if (ReferenceEquals(conn, connection))
                {
                    conn.Dispose();
                    Connections.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    #endregion

    /// <summary>
    /// Handles incoming TCP packets according to the current connection status.
    /// </summary>
    internal void ReceiveData(TcpPacket packet)
    {
        ReceiveDataInternal(packet);

        // A thread waiting on the connection looks again: a receive for
        // the bytes, a send for room in the buffer, a close for the
        // acknowledgment of its FIN.
        SignalChanged();

        // A detached connection has no owner left to clean it up: reap it
        // from the connection table once the state machine lands on CLOSED.
        if (Detached && Status == Status.CLOSED)
        {
            RemoveConnection(this);
        }

        // What the acknowledgment let out of the send buffer.
        NetworkStack.Update();
    }

    private void ReceiveDataInternal(TcpPacket packet)
    {
        if (Status == Status.LISTEN)
        {
            ProcessListen(packet);
        }
        else if (Status == Status.SYN_SENT)
        {
            ProcessSynSent(packet);
        }
        else if (Status == Status.CLOSED)
        {
            // Connection is closed - just ignore all packets
            // Don't send RST as the connection state may be invalid
            return;
        }
        else if (Status == Status.TIME_WAIT)
        {
            ProcessTimeWait(packet);
        }
        else if (Status == Status.SYN_RECEIVED && packet._syn && !packet._ack && packet.SequenceNumber == TCB.IRS)
        {
            // The peer did not get our SYN|ACK and sent its SYN again.
            TransmitControl(TcpFlags.SYN | TcpFlags.ACK, TCB.ISS);
        }
        else
        {
            // Taken: a segment from RcvNxt on whose bytes end within the
            // window, its last byte at RCV.NXT+RCV.WND-1 at most (RFC 9293,
            // section 3.10.7.4), or one that repeats what came before
            // RcvNxt. Any other is acknowledged and dropped.
            uint end = packet.SequenceNumber + packet.TcpDataLength;
            bool fits = !SequenceBefore(TCB.RcvNxt + ReceiveWindow, end);
            if (fits && (!SequenceBefore(packet.SequenceNumber, TCB.RcvNxt) || IsRepeat(packet)))
            {
                switch (Status)
                {
                    case Status.SYN_RECEIVED:
                        ProcessSynReceived(packet);
                        break;
                    case Status.ESTABLISHED:
                        ProcessEstablished(packet);
                        break;
                    case Status.FIN_WAIT1:
                        ProcessFinWait1(packet);
                        break;
                    case Status.FIN_WAIT2:
                        ProcessFinWait2(packet);
                        break;
                    case Status.CLOSE_WAIT:
                        ProcessCloseWait(packet);
                        break;
                    case Status.CLOSING:
                        ProcessClosing(packet);
                        break;
                    case Status.LAST_ACK:
                        ProcessLastAck(packet);
                        break;
                    default:
                        Serial.WriteString($"[TCP] Unknown TCP connection state = {(int)Status}\n");
                        break;
                }
            }
            else
            {
                if (!packet._rst)
                {
                    // Bytes at RcvNxt the window has no room for, the peer's
                    // probe of a closed window among them: dropped, but the
                    // acknowledgment they carry is as valid as a bare one's,
                    // which the RFC takes under a closed window (section
                    // 3.10.7.4). Taken in the states that send data, so a
                    // peer that acknowledges on its own segments does not
                    // stall this end's sending while its window is shut.
                    if (!fits && packet.SequenceNumber == TCB.RcvNxt && packet._ack && !packet._syn
                        && Status is Status.ESTABLISHED or Status.CLOSE_WAIT)
                    {
                        AcknowledgeSent(packet);
                    }

                    SendEmptyPacket(TcpFlags.ACK);
                }
            }
        }
    }

    /// <summary>
    /// Whether a segment starts before RcvNxt and reaches it, its FIN
    /// counted: the peer sends again bytes or a FIN this end took, and the
    /// acknowledgment it carries may be newer. When both ends close at
    /// once, a BSD peer, QEMU's user network among them, acknowledges our
    /// FIN with its own FIN again. Such a segment goes to the state's
    /// handler, which takes its acknowledgment but not its bytes or its
    /// FIN, since they do not start at RcvNxt, and acknowledges it. Under
    /// RFC 9293 (section 3.10.7.4) a segment that ends at RcvNxt is dropped
    /// whole, and our FIN, which it acknowledged, went out again at the
    /// retransmission timeout; Linux and BSD take its acknowledgment. A
    /// segment that goes past RcvNxt is acceptable to the RFC, which takes
    /// its new bytes, as Linux and BSD do: here they are left for the peer
    /// to send again from RcvNxt.
    /// A reset or a SYN before RcvNxt is still dropped, and so is any
    /// segment in SYN_RECEIVED, where only the peer's SYN precedes RcvNxt.
    /// </summary>
    private bool IsRepeat(TcpPacket packet)
    {
        uint end = packet.SequenceNumber + packet.TcpDataLength + (packet._fin ? 1u : 0u);
        return packet._ack && !packet._rst && !packet._syn && Status != Status.SYN_RECEIVED
            && SequenceBefore(packet.SequenceNumber, TCB.RcvNxt) && !SequenceBefore(end, TCB.RcvNxt);
    }

    #region Listen

    /// <summary>
    /// Puts the connection in LISTEN on its local port. The port holds up to
    /// <paramref name="backlog"/> connections for <see cref="TryAccept"/>,
    /// handshakes in progress included, cut to 1 to
    /// <see cref="MaximumBacklog"/>. Any thread.
    /// </summary>
    internal void Listen(int backlog)
    {
        using (NetworkStackLock.Enter())
        {
            _backlog = Math.Clamp(backlog, 1, MaximumBacklog);
            Status = Status.LISTEN;
        }
    }

    /// <summary>
    /// Whether a connection whose handshake completed waits on this
    /// listening connection for a socket to accept it. Any thread.
    /// </summary>
    internal bool HasPendingAccept
    {
        get
        {
            using (NetworkStackLock.Enter())
            {
                return FindAcceptable() >= 0;
            }
        }
    }

    /// <summary>
    /// Takes the oldest connection whose handshake completed off this
    /// listening connection, for a socket to own. One the peer closed or
    /// reset since is taken too: what it sent before is still to be read.
    /// Any thread.
    /// </summary>
    /// <returns>The connection, or <see langword="null"/> when none waits.</returns>
    internal TcpConnection? TryAccept()
    {
        using (NetworkStackLock.Enter())
        {
            int index = FindAcceptable();
            if (_children is null || index < 0)
            {
                return null;
            }

            TcpConnection connection = _children[index];
            _children.RemoveAt(index);
            connection._listener = null;
            return connection;
        }
    }

    /// <summary>
    /// The index in <see cref="_children"/> of the oldest connection past its
    /// handshake, -1 when none is. Under the stack's lock.
    /// </summary>
    private int FindAcceptable()
    {
        if (_children is null)
        {
            return -1;
        }

        for (int i = 0; i < _children.Count; i++)
        {
            if (_children[i].Status != Status.SYN_RECEIVED)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Ends a listening connection. The connections it holds that no socket
    /// accepted get a reset and leave the table, as Linux resets them when
    /// the listening socket closes, and a thread waiting to accept on it
    /// finds it CLOSED. Any thread.
    /// </summary>
    internal void CloseListener()
    {
        using (NetworkStackLock.Enter())
        {
            Status = Status.CLOSED;
            if (_children is not null)
            {
                for (int i = 0; i < _children.Count; i++)
                {
                    TcpConnection connection = _children[i];
                    connection._listener = null;
                    connection.TransmitControl(TcpFlags.RST, connection.TCB.SndNxt);
                    connection.Status = Status.CLOSED;
                    RemoveConnection(connection);
                }

                _children.Clear();
            }

            RemoveConnection(this);
            SignalChanged();
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// Opens the connection a peer's SYN asked a listening port for: takes
    /// the peer's sequence numbers, window and segment size, and answers with
    /// a SYN|ACK, sent again until the peer acknowledges it. Under the
    /// stack's lock.
    /// </summary>
    private void OpenPassive(TcpPacket packet)
    {
        uint sequenceNumber = s_sequenceCounter++;

        TCB.SndUna = sequenceNumber;
        TCB.SndNxt = sequenceNumber;
        TCB.SndWnd = packet.WindowSize;
        TCB.SndUp = 0;
        TCB.SndWl1 = packet.SequenceNumber;
        TCB.SndWl2 = 0;
        TCB.ISS = sequenceNumber;

        TCB.RcvNxt = packet.SequenceNumber + 1;
        TCB.RcvWnd = TcpWindowSize;
        TCB.RcvUp = 0;
        TCB.IRS = packet.SequenceNumber;
        _receiveEdge = TCB.RcvNxt + TCB.RcvWnd;

        TakePeerSegmentSize(packet);
        Status = Status.SYN_RECEIVED;

        SendEmptyPacket(TcpFlags.SYN | TcpFlags.ACK);
    }

    /// <summary>
    /// Drops a connection a listening port's SYN opened, whose handshake the
    /// peer reset or never completed. The port's listener goes on listening,
    /// which is what RFC 9293 (section 3.10.7.4) asks of a connection a
    /// passive open started. This one leaves the listener's connections,
    /// and the path that ended it takes it out of the table, as it does a
    /// detached connection. Under the stack's lock.
    /// </summary>
    private void DropHandshake()
    {
        _listener?._children?.Remove(this);
        _listener = null;
        _timerDeadline = 0;
        Detached = true;
        Status = Status.CLOSED;
    }

    #endregion

    #region Process Status

    /// <summary>
    /// Processes a segment that reaches a listening connection (RFC 9293,
    /// section 3.10.7.2): a reset is ignored, an acknowledgment gets a reset,
    /// and a SYN starts a handshake. Anything else, a FIN without the ACK
    /// flag or a SYN|FIN, opens nothing and is dropped, as Linux drops it.
    /// </summary>
    public void ProcessListen(TcpPacket packet)
    {
        if (packet._rst)
        {
            // Dropped: a reset on a port that only listens resets nothing.
            return;
        }

        if (packet._ack)
        {
            // An acknowledgment of nothing this listener sent: a late segment
            // of a connection that ended, a FIN the peer sends again
            // included. It gets a reset, at the acknowledged sequence number,
            // so the peer drops its side. The listener keeps listening.
            new TcpPacket(packet.DestinationIP, packet.SourceIP, packet.DestinationPort, packet.SourcePort,
                packet.AckNumber, 0, 20, (byte)TcpFlags.RST, 0, 0).Network.Enqueue();
        }
        else if (packet._syn && !packet._fin)
        {
            _children ??= [];
            if (_children.Count >= _backlog)
            {
                // The port holds as many connections as its backlog. No
                // answer, so the peer sends its SYN again a second or more
                // later, when an accept may have made room, as Linux drops a
                // SYN its full accept queue has no room for.
                return;
            }

            // The listener stays in LISTEN: the SYN opens a connection of
            // its own, which the port holds until a socket accepts it.
            Address localAddress = IPConfig.FindNetwork(packet.SourceIP) ?? throw new Exception("Address can not be null");
            TcpConnection connection = CreateConnection(LocalEndPoint.Port, packet.SourcePort, localAddress, packet.SourceIP);
            connection._listener = this;
            _children.Add(connection);
            connection.OpenPassive(packet);
        }
    }

    /// <summary>
    /// Processes a TCP SYN_RECEIVED state packet and updates the connection status accordingly.
    /// A reset drops the handshake (<see cref="DropHandshake"/>).
    /// </summary>
    public void ProcessSynReceived(TcpPacket packet)
    {
        if (packet._rst)
        {
            DropHandshake();
        }
        else if (packet._ack)
        {
            // It must acknowledge our SYN|ACK: SND.UNA < SEG.ACK <= SND.NXT.
            if (SequenceBefore(TCB.SndUna, packet.AckNumber) && !SequenceBefore(TCB.SndNxt, packet.AckNumber))
            {
                TCB.SndUna = packet.AckNumber;
                TCB.SndWnd = packet.WindowSize;
                TCB.SndWl1 = packet.SequenceNumber;
                TCB.SndWl2 = packet.AckNumber;
                TakeRoundTrip(packet.AckNumber);
                _retransmissions = 0;
                _timerDeadline = 0;

                Status = Status.ESTABLISHED;

                // The handshake's last segment may carry the peer's first
                // bytes, or its FIN.
                if (packet.TcpDataLength > 0 || packet._fin)
                {
                    ProcessEstablished(packet);
                }

                // A socket waiting to accept on the port takes it.
                _listener?.SignalChanged();
            }
            else
            {
                SendEmptyPacket(TcpFlags.RST, packet.AckNumber);
            }
        }
    }

    /// <summary>
    /// Processes a SYN_SENT state TCP packet and updates the connection state
    /// accordingly. An acknowledgment must be the one of our SYN: a reset
    /// that carries it refuses the connection, one that does not is ignored,
    /// and any other acknowledgment is answered with a reset (RFC 9293,
    /// section 3.10.7.3). A SYN|ACK establishes the connection; a bare SYN, a
    /// simultaneous open, closes it.
    /// </summary>
    public void ProcessSynSent(TcpPacket packet)
    {
        bool acknowledgesSyn = packet._ack && packet.AckNumber == TCB.SndNxt;

        if (packet._rst)
        {
            if (acknowledgesSyn)
            {
                Abort(SocketError.ConnectionRefused);
                Serial.WriteString("[TCP] Connection refused by remote computer.\n");
            }

            return;
        }

        if (packet._ack && !acknowledgesSyn)
        {
            SendEmptyPacket(TcpFlags.RST, packet.AckNumber);
            Serial.WriteString("[TCP] Bad ACK received at SYN_SENT.\n");
            return;
        }

        if (!packet._syn)
        {
            return;
        }

        TCB.IRS = packet.SequenceNumber;
        TCB.RcvNxt = packet.SequenceNumber + 1;

        // The window our SYN announced starts after the peer's SYN.
        _receiveEdge = TCB.RcvNxt + TCB.RcvWnd;

        if (packet._ack)
        {
            TCB.SndUna = packet.AckNumber;
            TCB.SndWnd = packet.WindowSize;
            TCB.SndWl1 = packet.SequenceNumber;
            TCB.SndWl2 = packet.AckNumber;
            TakePeerSegmentSize(packet);
            TakeRoundTrip(packet.AckNumber);
            _retransmissions = 0;
            _timerDeadline = 0;

            Status = Status.ESTABLISHED;

            SendEmptyPacket(TcpFlags.ACK);
        }
        else
        {
            Status = Status.CLOSED;
            Serial.WriteString("[TCP] Simultaneous open not supported.\n");
        }
    }

    /// <summary>
    /// Processes a ESTABLISHED state TCP packet.
    /// </summary>
    public void ProcessEstablished(TcpPacket packet)
    {
        if (packet._rst)
        {
            Abort(SocketError.ConnectionReset);
            return;
        }

        // A segment without the ACK flag is dropped once the connection is
        // synchronized (RFC 9293, section 3.10.7.4), a FIN included: taken,
        // it ended the peer's stream without the gap test below.
        if (packet._ack)
        {
            // Something not yet sent
            if (SequenceBefore(TCB.SndNxt, packet.AckNumber))
            {
                SendEmptyPacket(TcpFlags.ACK);
                return;
            }

            AcknowledgeSent(packet);

            // Data is taken from every segment that carries it, PSH or not: a
            // peer sets PSH on the last segment of a write only. Only the
            // segment that continues the stream is taken, since one after a
            // gap would be appended as if it came next. Every segment is
            // acknowledged, which moves the peer's window on and, after a gap,
            // has it resend from RcvNxt.
            if (packet.TcpDataLength > 0)
            {
                if (packet.SequenceNumber != TCB.RcvNxt)
                {
                    SendEmptyPacket(TcpFlags.ACK);
                    return;
                }

                // Appended before RcvNxt moves on, so bytes the buffer has
                // no room for, which throw, move nothing on.
                AppendToData(packet.TcpData);
                TCB.RcvNxt += packet.TcpDataLength;

                if (packet._fin)
                {
                    ReceiveFin();
                }
                else
                {
                    SendEmptyPacket(TcpFlags.ACK);
                }
                return;
            }
            else if (packet._fin)
            {
                // A FIN after a gap is not taken: the bytes before it are
                // still missing.
                if (packet.SequenceNumber != TCB.RcvNxt)
                {
                    SendEmptyPacket(TcpFlags.ACK);
                    return;
                }

                ReceiveFin();
                return;
            }
        }
    }

    /// <summary>
    /// Takes the peer's FIN in ESTABLISHED, its data already appended. The
    /// peer sends nothing more, so the connection waits in CLOSE_WAIT for
    /// its owner to close it, and may still send until then: a client that
    /// shuts down its sending side after a request reads the answer. Our
    /// FIN leaves when the socket closes, with the ACK flag.
    /// </summary>
    private void ReceiveFin()
    {
        TCB.RcvNxt++;

        // Moved on after the data, so a reader that sees CLOSE_WAIT also
        // finds every byte the peer sent.
        Status = Status.CLOSE_WAIT;

        SendEmptyPacket(TcpFlags.ACK);
    }

    /// <summary>
    /// Process FIN_WAIT1 Status: our FIN is queued or out. The peer's
    /// acknowledgment of it moves on to FIN_WAIT2; the peer's own FIN moves
    /// on to TIME_WAIT once ours is acknowledged, to CLOSING before.
    /// </summary>
    public void ProcessFinWait1(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
            return;
        }

        if (packet._ack)
        {
            AcknowledgeSent(packet);
        }

        bool finAcknowledged = _finSent && TCB.SndUna == TCB.SndNxt;
        if (SkipDataAfterClose(packet) && packet._fin)
        {
            TCB.RcvNxt++;

            SendEmptyPacket(TcpFlags.ACK);

            if (finAcknowledged)
            {
                EnterTimeWait();
            }
            else
            {
                Status = Status.CLOSING;
            }
        }
        else if (finAcknowledged)
        {
            Status = Status.FIN_WAIT2;
        }
    }

    /// <summary>
    /// Process FIN_WAIT2 Status: our FIN is acknowledged, and the peer's ends
    /// the connection in TIME_WAIT.
    /// </summary>
    public void ProcessFinWait2(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
        }
        else if (SkipDataAfterClose(packet) && packet._fin)
        {
            TCB.RcvNxt++;

            SendEmptyPacket(TcpFlags.ACK);

            EnterTimeWait();
        }
    }

    /// <summary>
    /// Skips the bytes a segment carries after this end closed: nothing
    /// reads them any more, but their acknowledgment lets the peer go on to
    /// its FIN. Under the stack's lock.
    /// </summary>
    /// <returns>Whether the segment continues the stream, so a FIN it carries can be taken.</returns>
    private bool SkipDataAfterClose(TcpPacket packet)
    {
        if (packet.SequenceNumber != TCB.RcvNxt)
        {
            SendEmptyPacket(TcpFlags.ACK);
            return false;
        }

        if (packet.TcpDataLength > 0)
        {
            TCB.RcvNxt += packet.TcpDataLength;
            if (!packet._fin)
            {
                SendEmptyPacket(TcpFlags.ACK);
            }
        }

        return true;
    }

    /// <summary>
    /// Process CLOSING Status: both FINs crossed, and the acknowledgment of
    /// ours moves on to TIME_WAIT, from the peer's FIN sent again as well
    /// (<see cref="IsRepeat"/>).
    /// </summary>
    public void ProcessClosing(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
        }
        else if (packet._ack)
        {
            AcknowledgeSent(packet);
            AcknowledgeRepeat(packet);
            if (TCB.SndUna == TCB.SndNxt)
            {
                EnterTimeWait();
            }
        }
    }

    /// <summary>
    /// Process TIME_WAIT Status: a FIN the peer sends again, because our
    /// acknowledgment of it was lost, is acknowledged again and the wait
    /// starts over (RFC 9293, section 3.10.7.4).
    /// </summary>
    private void ProcessTimeWait(TcpPacket packet)
    {
        if (packet._fin && !packet._rst)
        {
            SendEmptyPacket(TcpFlags.ACK);
            ArmTimer(TimeWaitMs);
        }
    }

    /// <summary>
    /// Process CLOSE_WAIT Status: the peer closed its side and acknowledges
    /// what this end still sends, until the socket closes.
    /// </summary>
    public void ProcessCloseWait(TcpPacket packet)
    {
        if (packet._rst)
        {
            Abort(SocketError.ConnectionReset);
        }
        else if (packet._ack)
        {
            AcknowledgeSent(packet);
            AcknowledgeRepeat(packet);
        }
    }

    /// <summary>
    /// Process LAST_ACK Status: our FIN follows the peer's, and the
    /// acknowledgment that covers it ends the connection. One that only
    /// covers data sent before it moves the send window on.
    /// </summary>
    public void ProcessLastAck(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
        }
        else if (packet._ack)
        {
            AcknowledgeSent(packet);
            if (_finSent && TCB.SndUna == TCB.SndNxt)
            {
                Status = Status.CLOSED;
            }
            else
            {
                AcknowledgeRepeat(packet);
            }
        }
    }

    /// <summary>
    /// Acknowledges a segment that carries bytes or a FIN once the peer's
    /// FIN was taken, in CLOSE_WAIT, CLOSING and LAST_ACK: it can only
    /// repeat what the peer sent, our acknowledgment of it lost. Under the
    /// stack's lock.
    /// </summary>
    private void AcknowledgeRepeat(TcpPacket packet)
    {
        if (packet.TcpDataLength > 0 || packet._fin)
        {
            SendEmptyPacket(TcpFlags.ACK);
        }
    }

    #endregion

    #region Send

    /// <summary>
    /// Room left in the send buffer. A single read of one field, so any
    /// thread may take it without the stack's lock.
    /// </summary>
    public int SendSpace => SendBufferSize - Volatile.Read(ref _sendLength);

    /// <summary>
    /// How many queued bytes have not been sent yet: the ones past
    /// <see cref="TransmissionControlBlock.SndNxt"/>. Under the stack's lock.
    /// </summary>
    private int UnsentLength => _sendLength - (int)Math.Min(TCB.SndNxt - TCB.SndUna, (uint)_sendLength);

    /// <summary>
    /// Copies as many of <paramref name="data"/>'s bytes as the send buffer
    /// has room for, and sends what the peer's window allows. The rest of
    /// the buffer leaves as the peer acknowledges, from the receive path,
    /// and a lost segment is sent again from the timers. Any thread.
    /// </summary>
    /// <returns>How many bytes were taken, 0 when the buffer is full, or -1 once the connection sends no more: it is closing, closed, reset or given up.</returns>
    internal int QueueSend(ReadOnlySpan<byte> data)
    {
        int count;
        using (NetworkStackLock.Enter())
        {
            if (Status is not (Status.ESTABLISHED or Status.CLOSE_WAIT) || _finQueued)
            {
                return -1;
            }

            count = Math.Min(data.Length, SendBufferSize - _sendLength);
            if (count > 0)
            {
                ReserveSend(count);
                data[..count].CopyTo(_send.AsSpan(_sendOffset + _sendLength));
                Volatile.Write(ref _sendLength, _sendLength + count);
                Output();
            }
        }

        if (count > 0)
        {
            NetworkStack.Update();
        }

        return count;
    }

    /// <summary>
    /// Closes this end's sending side, as a socket's close does: the FIN
    /// leaves after every byte the send buffer holds. ESTABLISHED moves to
    /// FIN_WAIT1 and CLOSE_WAIT to LAST_ACK, one step under the stack's lock
    /// with the receive path's own moves, so a FIN the peer sent meanwhile
    /// is not overwritten. Any thread.
    /// </summary>
    /// <returns>The status the connection moved to, or the one it was in when it had nothing to close: its FIN out already, or not connected.</returns>
    internal Status BeginClose()
    {
        Status status;
        using (NetworkStackLock.Enter())
        {
            if (Status == Status.ESTABLISHED)
            {
                Status = Status.FIN_WAIT1;
            }
            else if (Status == Status.CLOSE_WAIT)
            {
                Status = Status.LAST_ACK;
            }
            else
            {
                return Status;
            }

            _finQueued = true;
            Output();
            status = Status;

            // A receive another thread blocks in on the socket ends on the
            // close.
            SignalChanged();
        }

        NetworkStack.Update();
        return status;
    }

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
    /// Sends the queued bytes the peer's window has room for, in segments of
    /// the size the peer announced, then the FIN once every byte went out
    /// and a close asked for it. A short segment waits while bytes are in
    /// flight unless it ends the queued bytes, so a window that opens a
    /// little at a time is not answered with tiny segments (RFC 9293, section
    /// 3.8.6.2.1). Under the stack's lock; the caller sends the outgoing
    /// queue once it lets the lock go.
    /// </summary>
    private void Output()
    {
        if (Status is not (Status.ESTABLISHED or Status.CLOSE_WAIT or Status.FIN_WAIT1 or Status.LAST_ACK) || _finSent)
        {
            return;
        }

        bool idle = TCB.SndNxt == TCB.SndUna;
        int inFlight = (int)(TCB.SndNxt - TCB.SndUna);
        int unsent = _sendLength - inFlight;
        int room = TCB.SndWnd - inFlight;
        while (unsent > 0 && room > 0)
        {
            int length = Math.Min(Math.Min(unsent, room), _sendSegmentSize);
            if (length < _sendSegmentSize && length < unsent && inFlight > 0)
            {
                break;
            }

            TransmitData(TCB.SndNxt, inFlight, length, length == unsent ? TcpFlags.PSH | TcpFlags.ACK : TcpFlags.ACK);
            TCB.SndNxt += (uint)length;
            StartRoundTrip(TCB.SndNxt);
            inFlight += length;
            unsent -= length;
            room -= length;
        }

        if (_finQueued && unsent == 0)
        {
            TransmitControl(TcpFlags.FIN | TcpFlags.ACK, TCB.SndNxt);
            TCB.SndNxt++;
            _finSent = true;
        }

        if (idle && TCB.SndNxt != TCB.SndUna)
        {
            ArmTimer(_retransmitTimeoutMs);
        }
        else if (idle && unsent > 0 && TCB.SndWnd == 0 && _timerDeadline == 0)
        {
            // Bytes wait behind a closed window: the timer probes it.
            ArmTimer(_retransmitTimeoutMs);
        }
    }

    /// <summary>
    /// Takes the acknowledgment and the window a segment carries (RFC 9293,
    /// section 3.10.7.4). Acknowledged bytes leave the send buffer and
    /// restart the timer; the window is taken unless an earlier segment set
    /// it from newer numbers; the third duplicate acknowledgment sends the
    /// oldest segment again without waiting for the timeout (RFC 5681,
    /// section 3.2). Then sends what the window has room for. Under the
    /// stack's lock.
    /// </summary>
    private void AcknowledgeSent(TcpPacket packet)
    {
        uint acknowledgment = packet.AckNumber;
        if (SequenceBefore(acknowledgment, TCB.SndUna) || SequenceBefore(TCB.SndNxt, acknowledgment))
        {
            // An old acknowledgment, or one of bytes never sent.
            return;
        }

        bool windowChanged = false;
        if (SequenceBefore(TCB.SndWl1, packet.SequenceNumber)
            || (TCB.SndWl1 == packet.SequenceNumber && !SequenceBefore(acknowledgment, TCB.SndWl2)))
        {
            windowChanged = TCB.SndWnd != packet.WindowSize;
            TCB.SndWnd = packet.WindowSize;
            TCB.SndWl1 = packet.SequenceNumber;
            TCB.SndWl2 = acknowledgment;
        }

        if (acknowledgment != TCB.SndUna)
        {
            DropAcknowledged((int)Math.Min(acknowledgment - TCB.SndUna, (uint)_sendLength));
            TCB.SndUna = acknowledgment;
            _retransmissions = 0;
            _duplicateAcknowledgments = 0;
            TakeRoundTrip(acknowledgment);

            if (_recovering)
            {
                if (SequenceBefore(acknowledgment, _recover))
                {
                    RetransmitFirst();
                }
                else
                {
                    _recovering = false;
                }
            }

            RestartTimer();
        }
        else if (packet.TcpDataLength == 0 && !packet._syn && !packet._fin && !windowChanged && TCB.SndNxt != TCB.SndUna)
        {
            _duplicateAcknowledgments++;
            if (_duplicateAcknowledgments == DuplicateAcknowledgmentThreshold)
            {
                _recover = TCB.SndNxt;
                _recovering = true;
                RetransmitFirst();
                ArmTimer(_retransmitTimeoutMs);
            }
        }

        Output();
    }

    /// <summary>
    /// Sends again the oldest segment the peer has not acknowledged: the
    /// bytes at <see cref="TransmissionControlBlock.SndUna"/>, or our FIN once
    /// every byte before it was acknowledged. Its round trip is not timed,
    /// since the acknowledgment cannot tell which copy arrived (Karn's
    /// algorithm). Under the stack's lock.
    /// </summary>
    private void RetransmitFirst()
    {
        int unacknowledged = (int)Math.Min(TCB.SndNxt - TCB.SndUna, (uint)_sendLength);
        if (unacknowledged > 0)
        {
            int length = Math.Min(unacknowledged, _sendSegmentSize);
            TransmitData(TCB.SndUna, 0, length, length == unacknowledged ? TcpFlags.PSH | TcpFlags.ACK : TcpFlags.ACK);
        }
        else if (_finSent)
        {
            TransmitControl(TcpFlags.FIN | TcpFlags.ACK, TCB.SndNxt - 1);
        }

        _timingRoundTrip = false;
    }

    /// <summary>
    /// Acts on the timer once it expired: ends TIME_WAIT, sends the SYN, the
    /// SYN|ACK or the oldest unacknowledged segment again with the timeout
    /// doubled, or probes a closed window. Past
    /// <see cref="MaximumHandshakeRetransmissions"/> a handshake a listening
    /// port started is dropped and a connect is given up; past
    /// <see cref="MaximumRetransmissions"/> an established connection is
    /// given up. Under the stack's lock.
    /// </summary>
    private void OnTimer()
    {
        _timerDeadline = 0;
        switch (Status)
        {
            case Status.TIME_WAIT:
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

        if (TCB.SndNxt == TCB.SndUna)
        {
            // Nothing in flight, bytes wait behind a closed window. The probe
            // is a segment the peer acknowledged already, which it answers
            // with its window, as Linux probes.
            if (UnsentLength > 0 && TCB.SndWnd == 0)
            {
                BackOff();
                TransmitControl(TcpFlags.ACK, TCB.SndUna - 1);
                ArmTimer(_retransmitTimeoutMs);
            }

            return;
        }

        if (_retransmissions >= MaximumRetransmissions)
        {
            Serial.WriteString("[TCP] No acknowledgment after the last retransmission, connection given up\n");
            Abort(SocketError.TimedOut);
            return;
        }

        _retransmissions++;
        BackOff();
        _recover = TCB.SndNxt;
        _recovering = true;
        _duplicateAcknowledgments = 0;
        RetransmitFirst();
        ArmTimer(_retransmitTimeoutMs);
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

    /// <summary>
    /// Takes the segment size the peer's SYN announces, at most the one this
    /// end announced, 536 bytes when the SYN carries none.
    /// </summary>
    private void TakePeerSegmentSize(TcpPacket packet)
    {
        int size = DefaultSendSegmentSize;
        if (packet.Options is not null)
        {
            foreach (TcpOption option in packet.Options)
            {
                if (option.Kind == TcpPacket.MaximumSegmentSizeOptionKind && option.Data is { Length: 2 } data)
                {
                    size = (data[0] << 8) | data[1];
                }
            }
        }

        _sendSegmentSize = (ushort)Math.Clamp(size, MinimumSendSegmentSize, MaximumSegmentSize);
    }

    /// <summary>
    /// Makes room in <see cref="_send"/> for <paramref name="count"/> more
    /// bytes after the queued ones: moves them to the front of the array, or
    /// to one at least twice as large, at most <see cref="SendBufferSize"/>,
    /// borrowed from <see cref="TcpBufferPool"/>, which takes the old one
    /// back. Under the stack's lock.
    /// </summary>
    private void ReserveSend(int count)
    {
        if (_sendOffset + _sendLength + count <= _send.Length)
        {
            return;
        }

        int required = _sendLength + count;
        byte[] target = required <= _send.Length
            ? _send
            : TcpBufferPool.Lend(Math.Max(required, _send.Length * 2));
        _send.AsSpan(_sendOffset, _sendLength).CopyTo(target);
        if (target != _send)
        {
            TcpBufferPool.Return(_send);
            _send = target;
        }

        _sendOffset = 0;
    }

    /// <summary>
    /// Drops the first <paramref name="count"/> bytes of the send buffer,
    /// which the peer acknowledged. Once it holds no more, the buffer goes
    /// back to <see cref="TcpBufferPool"/> and the next queued bytes borrow
    /// another, unless the pool has no room for it: the connection then
    /// keeps it for them. Under the stack's lock.
    /// </summary>
    private void DropAcknowledged(int count)
    {
        _sendOffset += count;
        Volatile.Write(ref _sendLength, _sendLength - count);
        if (_sendLength == 0)
        {
            // Left to the collector, an array the pool refuses would cost
            // this connection a new one at its next send, and again each
            // time its peer has acknowledged everything.
            if (TcpBufferPool.Return(_send))
            {
                _send = [];
            }

            _sendOffset = 0;
        }
    }

    /// <summary>
    /// Gives the send buffer back to <see cref="TcpBufferPool"/> and leaves
    /// the connection with an empty one: the connection sends no more. An
    /// array the pool has no room for is left to the collector. Under the
    /// stack's lock.
    /// </summary>
    private void ReturnSendBuffer()
    {
        TcpBufferPool.Return(_send);
        _send = [];
        _sendOffset = 0;
        Volatile.Write(ref _sendLength, 0);
    }

    /// <summary>
    /// Ends the connection on a failure its owner hears about through
    /// <see cref="Error"/>: the peer reset or refused it, or stopped
    /// acknowledging. The send buffer goes; what was received stays readable.
    /// Under the stack's lock.
    /// </summary>
    private void Abort(SocketError error)
    {
        Error = error;
        Status = Status.CLOSED;
        _timerDeadline = 0;
        ReturnSendBuffer();
    }

    /// <summary>
    /// Enters TIME_WAIT once both FINs are acknowledged, for
    /// <see cref="TimeWaitMs"/>. The buffers go: nothing reads or sends on
    /// the connection any more. Past <see cref="MaximumTimeWaitConnections"/>
    /// the oldest connection in TIME_WAIT ends now. Under the stack's lock.
    /// </summary>
    private void EnterTimeWait()
    {
        Status = Status.TIME_WAIT;
        ReleaseBuffers();
        ArmTimer(TimeWaitMs);

        int waiting = 0;
        TcpConnection? oldest = null;
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.Status == Status.TIME_WAIT)
            {
                waiting++;
                if (oldest is null || connection._timerDeadline - oldest._timerDeadline < 0)
                {
                    oldest = connection;
                }
            }
        }

        if (waiting > MaximumTimeWaitConnections && oldest is not null)
        {
            oldest.Status = Status.CLOSED;
            oldest._timerDeadline = 0;
        }
    }

    #endregion

    #region Utils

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

    /// <summary>
    /// Sends a segment without data at <see cref="TransmissionControlBlock.SndNxt"/>.
    /// The segment is built from the TCB and queued under the stack's lock,
    /// so the numbers it carries are the ones the receive path sees next; the
    /// queue is pumped after the lock is let go. A SYN announces the largest
    /// segment this end takes, without which the peer sends 536 bytes at
    /// most; it takes a sequence number and is sent again until the peer
    /// acknowledges it. A FIN goes through <see cref="BeginClose"/>, behind
    /// the bytes the send buffer holds.
    /// </summary>
    public void SendEmptyPacket(TcpFlags flag)
    {
        using (NetworkStackLock.Enter())
        {
            TransmitControl(flag, TCB.SndNxt);

            if ((flag & TcpFlags.SYN) != 0)
            {
                bool idle = TCB.SndNxt == TCB.SndUna;
                TCB.SndNxt++;
                StartRoundTrip(TCB.SndNxt);
                if (idle)
                {
                    ArmTimer(_retransmitTimeoutMs);
                }
            }
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// The maximum segment size this end's SYN announces, by the IP version
    /// of its local address.
    /// </summary>
    private ushort MaximumSegmentSize => LocalEndPoint.Address is Address6 ? MaximumSegmentSizeIPv6 : MaximumSegmentSizeIPv4;

    /// <summary>
    /// Sends a segment without data at the given sequence number, an answer
    /// such as a reset. Moves nothing on.
    /// </summary>
    internal void SendEmptyPacket(TcpFlags flag, uint sequenceNumber)
    {
        using (NetworkStackLock.Enter())
        {
            TransmitControl(flag, sequenceNumber);
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// Queues a segment without data at <paramref name="sequenceNumber"/>; a
    /// SYN carries the maximum segment size option. Moves nothing on, so it
    /// sends a segment again as well as for the first time. Under the stack's
    /// lock.
    /// </summary>
    private void TransmitControl(TcpFlags flags, uint sequenceNumber)
    {
        ushort window = AnnounceWindow();
        TcpPacket packet = (flags & TcpFlags.SYN) != 0
            ? new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                sequenceNumber, TCB.RcvNxt, (byte)flags, window, MaximumSegmentSize)
            : new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                sequenceNumber, TCB.RcvNxt, 20, (byte)flags, window, 0);
        packet.Network.Enqueue();
    }

    /// <summary>
    /// Queues a segment carrying <paramref name="length"/> bytes of the send
    /// buffer from <paramref name="offset"/>, offset 0 being the byte at
    /// <see cref="TransmissionControlBlock.SndUna"/>. A full segment goes in a
    /// lent frame, which the outgoing buffer hands back once the device took
    /// it. Moves nothing on. Under the stack's lock.
    /// </summary>
    private void TransmitData(uint sequenceNumber, int offset, int length, TcpFlags flags)
    {
        TcpPacket packet = TcpPacket.CreateInLentFrame(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
            sequenceNumber, TCB.RcvNxt, (byte)flags, AnnounceWindow(), _send.AsSpan(_sendOffset + offset, length));
        packet.Network.Enqueue();
    }

    /// <summary>
    /// What is left of the window the last segment sent announced: RCV.WND
    /// in RFC 9293, whose right edge RCV.NXT+RCV.WND stays put while the
    /// bytes it covers arrive (section 3.8.6.2.2). Zero once they all
    /// arrived. Under the stack's lock.
    /// </summary>
    private uint ReceiveWindow => SequenceBefore(TCB.RcvNxt, _receiveEdge) ? _receiveEdge - TCB.RcvNxt : 0;

    /// <summary>
    /// The room the receive buffer has past RcvNxt, RCV.BUFF - RCV.USER in
    /// RFC 9293: <see cref="TcpWindowSize"/> less the bytes waiting to be
    /// read. Once this end closed (FIN_WAIT1, FIN_WAIT2) the bytes that
    /// arrive are skipped rather than kept, so the room is the whole buffer
    /// and the peer is never held back on its way to its FIN. Under the
    /// stack's lock.
    /// </summary>
    private uint ReceiveRoom => Status is Status.FIN_WAIT1 or Status.FIN_WAIT2 ? TcpWindowSize : (uint)(TcpWindowSize - _dataLength);

    /// <summary>
    /// The window the next segment announces, after the receiver's silly
    /// window syndrome avoidance (RFC 9293, section 3.8.6.2.2): the right
    /// edge moves on only once the room past it reaches min(half the
    /// buffer, Eff.snd.MSS), the segment size this end sends, so a reader
    /// that takes a few bytes at a time does not have the peer send a few
    /// bytes at a time. It never moves back, which section 3.8.6 strongly
    /// discourages. Under the stack's lock.
    /// </summary>
    private uint SelectWindow()
    {
        uint window = ReceiveWindow;
        uint room = ReceiveRoom;
        return room >= window + Math.Min(TcpWindowSize / 2u, _sendSegmentSize) ? room : window;
    }

    /// <summary>
    /// Takes the window <see cref="SelectWindow"/> gives for a segment about
    /// to be sent: moves the right edge to it and keeps it in
    /// <see cref="TransmissionControlBlock.RcvWnd"/>. Under the stack's lock.
    /// </summary>
    /// <returns>The window the segment announces.</returns>
    private ushort AnnounceWindow()
    {
        uint window = SelectWindow();
        _receiveEdge = TCB.RcvNxt + window;
        TCB.RcvWnd = window;
        return (ushort)window;
    }

    /// <summary>
    /// Whether a read freed enough of the receive buffer to announce the
    /// window at once rather than with the next segment, as Linux's
    /// __tcp_cleanup_rbuf does: what is left of the window announced is at
    /// most half the buffer, and the window <see cref="SelectWindow"/> gives
    /// is not zero and at least twice that. A peer that filled the window
    /// otherwise waits for its persist timer to learn it opened. Only while
    /// the peer may still send bytes this end keeps. Under the stack's lock.
    /// </summary>
    private bool WindowWorthAnnouncing()
    {
        if (Status != Status.ESTABLISHED)
        {
            return false;
        }

        uint window = ReceiveWindow;
        if (2 * window > TcpWindowSize)
        {
            return false;
        }

        uint next = SelectWindow();
        return next != 0 && next >= 2 * window;
    }

    /// <summary>
    /// Copies up to <paramref name="destination"/>'s length of the received
    /// bytes into it and consumes them, as one step under the stack's lock.
    /// The receive path appends on the kit worker, under the same lock: a
    /// copy and a consume made apart could read a buffer the worker just
    /// moved, or race its append and lose acknowledged bytes. A read that
    /// opened the window enough (<see cref="WindowWorthAnnouncing"/>)
    /// announces it with an acknowledgment, queued under the lock and
    /// pumped once it is let go. Any thread.
    /// </summary>
    /// <param name="destination">Where the bytes go.</param>
    /// <returns>How many bytes were copied; zero when none are waiting.</returns>
    public int ReadData(Span<byte> destination)
    {
        int count;
        bool announce = false;
        using (NetworkStackLock.Enter())
        {
            count = Math.Min(_dataLength, destination.Length);
            if (count > 0)
            {
                _data.AsSpan(_dataOffset, count).CopyTo(destination);
                ConsumeData(count);

                announce = WindowWorthAnnouncing();
                if (announce)
                {
                    TransmitControl(TcpFlags.ACK, TCB.SndNxt);
                }
            }
        }

        if (announce)
        {
            NetworkStack.Update();
        }

        return count;
    }

    /// <summary>
    /// Consumes bytes a reader took from <see cref="Data"/>, unsynchronized
    /// like it: for the hosted tests, while kernel code uses
    /// <see cref="ReadData"/>.
    /// </summary>
    /// <param name="offset">How many bytes were taken.</param>
    public void AdvanceDataOffset(int offset)
    {
        if (offset == 0)
        {
            return;
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, _dataLength);

        ConsumeData(offset);
    }

    /// <summary>
    /// Drops the first <paramref name="count"/> received bytes, at most
    /// <see cref="_dataLength"/>. Once all of them are gone the buffer goes
    /// back to <see cref="TcpBufferPool"/>, and the next append borrows
    /// another. Never throws.
    /// </summary>
    private void ConsumeData(int count)
    {
        _dataOffset += count;
        _dataLength -= count;
        if (_dataLength == 0)
        {
            ReturnReceiveBuffer();
        }
    }

    /// <summary>
    /// Gives the receive buffer back to <see cref="TcpBufferPool"/> and
    /// leaves the connection with an empty one: the application read every
    /// byte, or the connection receives no more. Under the stack's lock.
    /// </summary>
    private void ReturnReceiveBuffer()
    {
        TcpBufferPool.Return(_data);
        _data = [];
        _dataOffset = 0;
        _dataLength = 0;
    }

    /// <summary>
    /// Appends bytes to <see cref="_data"/>. Called by the receive path, under
    /// the stack's lock, so a reader's <see cref="ReadData"/> never sees it
    /// half-done. At most <see cref="TcpWindowSize"/> bytes wait: the window
    /// the connection announces never lets the peer past that.
    /// </summary>
    /// <exception cref="InvalidOperationException">The bytes would take the buffer past <see cref="TcpWindowSize"/>; nothing is appended.</exception>
    internal void AppendToData(ReadOnlySpan<byte> other)
    {
        if (other.Length == 0)
        {
            return;
        }

        if (_dataLength + other.Length > TcpWindowSize)
        {
            throw new InvalidOperationException("The receive buffer holds at most TcpWindowSize bytes");
        }

        Span<byte> target;
        // if new data fits into existing buffer, then no need to allocate a new one and write there
        // just append to existing buffer
        if (_dataOffset + _dataLength + other.Length <= _data.Length)
        {
            target = _data.AsSpan(_dataOffset + _dataLength);
            other.CopyTo(target);
            _dataLength += other.Length;
            return;
        }

        // _dataLength already excludes the bytes a reader consumed, so the
        // live data is _dataLength bytes from _dataOffset. When the array
        // holds them plus the new bytes, they move to its front (CopyTo
        // copies overlapping spans correctly); otherwise they move to an array
        // twice as large, borrowed from the pool, which takes the old one
        // back: the copies stay linear in the bytes received.
        int requiredLength = _dataLength + other.Length;
        byte[] result = requiredLength <= _data.Length
            ? _data
            : TcpBufferPool.Lend(Math.Min(Math.Max(requiredLength, _data.Length * 2), TcpWindowSize));
        _data.AsSpan(_dataOffset, _dataLength).CopyTo(result);
        target = result.AsSpan(_dataLength);
        other.CopyTo(target);

        if (result != _data)
        {
            TcpBufferPool.Return(_data);
        }

        _data = result;
        _dataOffset = 0;
        _dataLength = requiredLength;
    }

    internal bool Equals(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        return LocalEndPoint.Port.Equals(localPort) && RemoteEndPoint.Port.Equals(remotePort) &&
               LocalEndPoint.Address.Equals(localIp) && RemoteEndPoint.Address.Equals(remoteIp);
    }

    #endregion

    /// <summary>
    /// Gives the receive and send buffers back.
    /// </summary>
    public void Dispose()
    {
        // The buffers are dropped under the stack's lock: the kit worker
        // appends and acknowledges under it, and between the stores it would
        // find an empty array with the old offset and length.
        using (NetworkStackLock.Enter())
        {
            ReleaseBuffers();
        }
    }

    /// <summary>Gives the receive and send buffers back. Under the stack's lock.</summary>
    private void ReleaseBuffers()
    {
        ReturnReceiveBuffer();
        ReturnSendBuffer();
    }
}
