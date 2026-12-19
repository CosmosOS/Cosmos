using System.Collections.Generic;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.Arp;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.Tests.Network;

/// <summary>
/// A TCP peer a cell scripts segment by segment, against a listening
/// connection on the second adapter. Each segment goes through the stack's
/// TCP handler under the stack's lock, as the kit worker hands it a received
/// frame, and what the connection sent back is read off the recording
/// device. White-box: the connection, the handler and the ARP cache are the
/// stack's internals, which this suite reaches through InternalsVisibleTo.
/// </summary>
internal sealed class ScriptedTcpPeer
{
    // How long a segment's answers get to reach the device: a pump already
    // running on the kit worker sends them instead of this thread's.
    private const uint AnswerSettleMilliseconds = 200;

    private readonly RecordingNetworkDevice _device;
    private readonly Address4 _localAddress;
    private readonly Address4 _peerAddress;
    private readonly ushort _localPort;
    private readonly ushort _peerPort;
    private uint _sequence;
    private uint _acknowledgment;

    /// <summary>The connection under test, listening until the first SYN.</summary>
    public TcpConnection Connection { get; }

    /// <summary>
    /// Puts a connection in LISTEN on <paramref name="localPort"/> and caches
    /// the peer's MAC, so the answers leave without an ARP exchange.
    /// </summary>
    public ScriptedTcpPeer(RecordingNetworkDevice device, Address4 localAddress, Address4 peerAddress, MacAddress peerMac,
        ushort localPort, ushort peerPort, uint initialSequence)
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
            Connection = TcpConnection.CreateConnection(localPort, 0, Address4.Zero, Address4.Zero);
            Connection.Status = Status.LISTEN;
        }
    }

    /// <summary>
    /// Sends one segment from the peer at its next sequence number,
    /// acknowledging everything the connection sent so far.
    /// </summary>
    /// <returns>The segments the connection sent in answer, in order.</returns>
    public List<TcpPacket> Send(TcpFlags flags, byte[]? payload = null)
    {
        uint sequence = _sequence;
        _sequence += (uint)(payload?.Length ?? 0);
        if ((flags & (TcpFlags.SYN | TcpFlags.FIN)) != 0)
        {
            _sequence++;
        }

        return Deliver(flags, sequence, _acknowledgment, payload);
    }

    /// <summary>
    /// Sends one segment with the numbers given, without moving the peer's
    /// own sequence: a segment after a gap, or an acknowledgment of part of
    /// what the connection sent.
    /// </summary>
    /// <returns>The segments the connection sent in answer, in order.</returns>
    public List<TcpPacket> SendAt(TcpFlags flags, uint sequence, uint acknowledgment)
    {
        return Deliver(flags, sequence, acknowledgment, null);
    }

    /// <summary>
    /// Hands one segment to the stack's TCP handler and reads the answers
    /// off the recording device, taking their sequence numbers as what the
    /// peer acknowledges next.
    /// </summary>
    private List<TcpPacket> Deliver(TcpFlags flags, uint sequence, uint acknowledgment, byte[]? payload)
    {
        TcpPacket segment = payload is null
            ? new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, sequence, acknowledgment, 20, (byte)flags, 64240, 0)
            : new TcpPacket(_peerAddress, _localAddress, _peerPort, _localPort, sequence, acknowledgment, 20, (byte)flags, 64240, 0, payload);

        int before = _device.Frames.Count;
        using (NetworkStackLock.Enter())
        {
            TcpPacket.TCPHandler(segment.Network);
        }

        TimerManager.Wait(AnswerSettleMilliseconds);

        List<TcpPacket> answers = [];
        for (int i = before; i < _device.Frames.Count; i++)
        {
            TcpPacket answer = new(_device.Frames[i]);
            answers.Add(answer);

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

        return answers;
    }

    /// <summary>The sequence number the peer's next segment carries.</summary>
    public uint NextSequence => _sequence;

    /// <summary>Takes the connection out of the stack's table and the peer out of the ARP cache.</summary>
    public void Remove()
    {
        TcpConnection.RemoveConnection(Connection);
        using (NetworkStackLock.Enter())
        {
            ArpCache.Cache?.Remove(_peerAddress);
        }
    }
}
