using System;
using System.Collections.Generic;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.Arp;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.Tests.Network;

/// <summary>
/// A TCP peer a cell scripts segment by segment, on the second adapter's
/// network. Each segment goes through the stack's TCP handler under the
/// stack's lock, as the kit worker hands it a received frame, and what the
/// connection sent back is read off the recording device. The peer talks to
/// a connection it puts in LISTEN itself, to a socket the cell listens on,
/// or to a connection the cell opens to it, whose SYN it then answers.
/// White-box: the connection, the handler and the ARP cache are the
/// stack's internals, which this suite reaches through InternalsVisibleTo.
/// </summary>
internal sealed class ScriptedTcpPeer
{
    // How long a segment's answers get to reach the device: a pump already
    // running on the kit worker sends them instead of this thread's.
    private const uint AnswerSettleMilliseconds = 200;

    // The window the peer offers unless a cell gives one, Linux's first.
    private const ushort DefaultWindow = 64240;

    private readonly RecordingNetworkDevice _device;
    private readonly Address4 _localAddress;
    private readonly Address4 _peerAddress;
    private readonly ushort _localPort;
    private readonly ushort _peerPort;
    private readonly TcpConnection? _listener;
    private uint _sequence;
    private uint _acknowledgment;
    private int _seen;
    private byte[]? _last;

    /// <summary>
    /// The connection the peer put in LISTEN, which stays listening: each
    /// SYN opens a connection of its own (<see cref="Connection"/>).
    /// </summary>
    public TcpConnection Listener => _listener ?? throw new InvalidOperationException("The cell's socket listens, not the peer");

    /// <summary>The connection the peer's SYN opened on the local port, from the stack's table.</summary>
    public TcpConnection Connection => Find() ?? throw new InvalidOperationException("No connection between the peer and the local port");

    /// <summary>How many frames the device sent so far, a mark for <see cref="SegmentsSince"/>.</summary>
    public int Mark => _device.FramesSent;

    /// <summary>The sequence number the peer's next segment carries.</summary>
    public uint NextSequence => _sequence;

    /// <summary>
    /// Caches the peer's MAC, so the answers leave without an ARP exchange,
    /// and puts a connection in LISTEN on <paramref name="localPort"/> when
    /// <paramref name="listen"/> says so; otherwise the cell's socket
    /// listens, or the cell opens the connection from that port.
    /// </summary>
    public ScriptedTcpPeer(RecordingNetworkDevice device, Address4 localAddress, Address4 peerAddress, MacAddress peerMac,
        ushort localPort, ushort peerPort, uint initialSequence, bool listen = true)
    {
        _device = device;
        _localAddress = localAddress;
        _peerAddress = peerAddress;
        _localPort = localPort;
        _peerPort = peerPort;
        _sequence = initialSequence;

        using (NetworkStackLock.Enter())
        {
            ArpCache.Update(peerAddress, peerMac);
            if (listen)
            {
                _listener = TcpConnection.CreateConnection(localPort, 0, Address4.Zero, Address4.Zero);
                _listener.Status = Status.LISTEN;
            }
        }

        _seen = device.FramesSent;
    }

    /// <summary>
    /// Sends one segment from the peer at its next sequence number. It
    /// acknowledges everything the connection sent so far, or
    /// <paramref name="acknowledgment"/>. A segment without payload
    /// announces <paramref name="maximumSegmentSize"/> when it is not 0, as a
    /// SYN does.
    /// </summary>
    /// <exception cref="ArgumentException">Both a payload and a maximum segment size were given.</exception>
    /// <returns>The segments the connection sent within <paramref name="settleMilliseconds"/>, in order.</returns>
    public List<TcpPacket> Send(TcpFlags flags, byte[]? payload = null, ushort window = DefaultWindow,
        ushort maximumSegmentSize = 0, uint? acknowledgment = null, uint settleMilliseconds = AnswerSettleMilliseconds)
    {
        if (maximumSegmentSize != 0 && payload is not null)
        {
            throw new ArgumentException("A segment that announces a maximum segment size carries no payload", nameof(payload));
        }

        Observe();
        uint ack = acknowledgment ?? _acknowledgment;
        TcpPacket segment = maximumSegmentSize != 0
            ? new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, _sequence, ack, (byte)flags, window, maximumSegmentSize)
            : payload is null
                ? new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, _sequence, ack, 20, (byte)flags, window, 0)
                : new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, _sequence, ack, 20, (byte)flags, window, 0, payload);

        _sequence += (uint)(payload?.Length ?? 0);
        if ((flags & (TcpFlags.SYN | TcpFlags.FIN)) != 0)
        {
            _sequence++;
        }

        _last = (byte[])segment.RawData.Clone();
        return Inject(segment, settleMilliseconds);
    }

    /// <summary>
    /// Builds the peer's next data segment without sending it, for a cell
    /// that counts what the stack allocates on the segment's way in
    /// (<see cref="Deliver"/>). It acknowledges what the connection sent up
    /// to the peer's last <see cref="Send"/>, and <see cref="Repeat"/> does
    /// not send it again.
    /// </summary>
    /// <returns>The segment, carrying <paramref name="payload"/> at the peer's next sequence number.</returns>
    public TcpPacket Prepare(byte[] payload)
    {
        TcpPacket segment = new(_peerAddress, _localAddress, _peerPort, _localPort, _sequence, _acknowledgment, 20,
            (byte)(TcpFlags.ACK | TcpFlags.PSH), DefaultWindow, 0, payload);
        _sequence += (uint)payload.Length;
        return segment;
    }

    /// <summary>
    /// Hands a segment <see cref="Prepare"/> built to the stack's TCP handler
    /// under the stack's lock, as the kit worker hands it a received frame,
    /// and allocates nothing itself. The connection's answers are read on the
    /// peer's next <see cref="Send"/>.
    /// </summary>
    public static void Deliver(TcpPacket segment)
    {
        using (NetworkStackLock.Enter())
        {
            TcpPacket.TCPHandler(segment.Network);
        }
    }

    /// <summary>
    /// Sends one segment with the numbers given, without moving the peer's
    /// own sequence: a segment after a gap, an acknowledgment of part of
    /// what the connection sent, or, with <paramref name="payload"/>, bytes
    /// at a sequence number the cell picks.
    /// </summary>
    /// <returns>The segments the connection sent in answer, in order.</returns>
    public List<TcpPacket> SendAt(TcpFlags flags, uint sequence, uint acknowledgment, byte[]? payload = null)
    {
        Observe();
        TcpPacket segment = payload is null
            ? new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, sequence, acknowledgment, 20, (byte)flags, DefaultWindow, 0)
            : new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, sequence, acknowledgment, 20, (byte)flags, DefaultWindow, 0, payload);
        _last = (byte[])segment.RawData.Clone();
        return Inject(segment, AnswerSettleMilliseconds);
    }

    /// <summary>
    /// Sends the last segment again, byte for byte, as a peer whose segment
    /// went unacknowledged does.
    /// </summary>
    /// <returns>The segments the connection sent in answer, in order.</returns>
    /// <exception cref="InvalidOperationException">The peer sent nothing yet.</exception>
    public List<TcpPacket> Repeat()
    {
        if (_last is null)
        {
            throw new InvalidOperationException("The peer sent nothing to repeat");
        }

        return Inject(new TcpPacket((byte[])_last.Clone()), AnswerSettleMilliseconds);
    }

    /// <summary>
    /// Sends the last segment again at its sequence number, acknowledging
    /// everything the connection sent since: a BSD peer, QEMU's user network
    /// among them, sets its FIN on each segment until that FIN is
    /// acknowledged, and a peer whose bytes went unacknowledged sends them
    /// again with what it has received since.
    /// </summary>
    /// <returns>The segments the connection sent in answer, in order.</returns>
    /// <exception cref="InvalidOperationException">The peer sent nothing yet.</exception>
    public List<TcpPacket> RepeatAcknowledging()
    {
        if (_last is null)
        {
            throw new InvalidOperationException("The peer sent nothing to repeat");
        }

        Observe();
        TcpPacket last = new((byte[])_last.Clone());
        ReadOnlySpan<byte> data = last.TcpData;
        byte[] payload = data.ToArray();
        TcpPacket segment = payload.Length == 0
            ? new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, last.SequenceNumber, _acknowledgment, 20, last.FlagBits, last.WindowSize, 0)
            : new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, last.SequenceNumber, _acknowledgment, 20, last.FlagBits, last.WindowSize, 0, payload);
        _last = (byte[])segment.RawData.Clone();
        return Inject(segment, AnswerSettleMilliseconds);
    }

    private List<TcpPacket> Inject(TcpPacket segment, uint settleMilliseconds)
    {
        int before = _device.FramesSent;
        using (NetworkStackLock.Enter())
        {
            TcpPacket.TCPHandler(segment.Network);
        }

        if (settleMilliseconds > 0)
        {
            TimerManager.Wait(settleMilliseconds);
        }

        List<TcpPacket> answers = [];
        foreach ((TcpPacket Segment, long Time) sent in SegmentsSince(before))
        {
            if (sent.Segment.DestinationPort == _peerPort)
            {
                answers.Add(sent.Segment);
            }
        }

        Observe();
        return answers;
    }

    /// <summary>
    /// Reads the segments the connection sent to the peer since the last
    /// look, so the peer's next segment acknowledges them. Segments to
    /// another port are another peer's.
    /// </summary>
    private void Observe()
    {
        int count = _device.FramesSent;
        foreach ((TcpPacket Segment, long Time) sent in SegmentsSince(_seen))
        {
            TcpPacket answer = sent.Segment;
            if (answer.DestinationPort != _peerPort)
            {
                continue;
            }

            uint next = answer.SequenceNumber + answer.TcpDataLength;
            if (answer._syn || answer._fin)
            {
                next++;
            }

            if (next > _acknowledgment || answer._syn)
            {
                _acknowledgment = next;
            }
        }

        _seen = count;
    }

    /// <summary>
    /// The TCP segments the device sent from frame <paramref name="start"/>
    /// on, each with the <see cref="global::System.Diagnostics.Stopwatch"/>
    /// timestamp of its send. Frames that are not IPv4 TCP are skipped.
    /// </summary>
    public List<(TcpPacket Segment, long Time)> SegmentsSince(int start)
    {
        List<(TcpPacket Segment, long Time)> segments = [];
        foreach ((byte[] Frame, long Time) sent in _device.FramesSince(start))
        {
            byte[] frame = sent.Frame;
            if (frame.Length > 34 && frame[12] == 0x08 && frame[13] == 0x00 && frame[23] == 6)
            {
                segments.Add((new TcpPacket(frame), sent.Time));
            }
        }

        return segments;
    }

    /// <summary>
    /// The connection between the peer and the local port in the stack's
    /// table, the one the peer's SYN opened; <see langword="null"/> once it
    /// left the table.
    /// </summary>
    public TcpConnection? Find()
    {
        using (NetworkStackLock.Enter())
        {
            TcpConnection? connection = TcpConnection.GetConnection(_localPort, _peerPort, _localAddress, _peerAddress);
            return connection is not null && connection.RemoteEndPoint.Port == _peerPort && connection.Status != Status.LISTEN
                ? connection
                : null;
        }
    }

    /// <summary>
    /// Takes the peer's connections out of the stack's table, the listening
    /// one with the connections it holds and the one a socket accepted, and
    /// the peer out of the ARP cache.
    /// </summary>
    public void Remove()
    {
        _listener?.CloseListener();

        TcpConnection? accepted = Find();
        if (accepted is not null)
        {
            TcpConnection.RemoveConnection(accepted);
        }

        using (NetworkStackLock.Enter())
        {
            ArpCache.Cache?.Remove(_peerAddress);
        }
    }
}
