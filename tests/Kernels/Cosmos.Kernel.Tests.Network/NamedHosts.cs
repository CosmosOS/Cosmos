using System;
using System.Collections.Generic;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using Cosmos.Kernel.System.Network.Protocols.Udp;

namespace Cosmos.Kernel.Tests.Network;

/// <summary>
/// What a host name leads to on the second adapter's network: a name server
/// that answers every query with <see cref="Addresses"/>, and a TCP peer at
/// each address. They answer a frame while the recording device sends it, so
/// a cell needs no thread beside the call it tests. A peer resets the
/// connection on its FIN, which leaves nothing of it in the stack's table.
/// White-box: <see cref="NetworkStack.HandlePacket"/> is the stack's receive
/// path, which this suite reaches through InternalsVisibleTo.
/// </summary>
internal sealed class NamedHosts
{
    private const ushort NameServerPort = 53;
    private const int DnsHeaderLength = 12;
    private const uint PeerSequence = 7000;
    private const ushort PeerWindow = 64240;

    /// <summary>The addresses every name resolves to, in the answer's order; none for a name that does not exist.</summary>
    public Address4[] Addresses { get; set; } = [];

    /// <summary>The addresses whose peer answers a SYN with a reset.</summary>
    public Address4[] Refusing { get; set; } = [];

    /// <summary>Run on each query before its answer, under the stack's lock.</summary>
    public Action? Asked { get; set; }

    /// <summary>The address of each SYN the peers got, in order.</summary>
    public List<Address> Connects { get; } = [];

    /// <summary>Each datagram the hosts got, queries aside: its address, its port and its bytes in hexadecimal.</summary>
    public List<string> Datagrams { get; } = [];

    /// <summary>Answers one frame the recording device sent: its <see cref="RecordingNetworkDevice.Taken"/>.</summary>
    public void Answer(byte[] frame)
    {
        if (frame[12] != 0x08 || frame[13] != 0x00)
        {
            return;
        }

        if (frame[23] == 6)
        {
            AnswerSegment(new TcpPacket(frame));
        }
        else if (frame[23] == 17)
        {
            AnswerDatagram(new UdpPacket(frame));
        }
    }

    private void AnswerSegment(TcpPacket segment)
    {
        if (segment._syn)
        {
            Connects.Add(segment.DestinationIP);
            bool refused = Array.Exists(Refusing, segment.DestinationIP.Equals);
            Reply(segment, refused ? 0 : PeerSequence, refused ? TcpFlags.RST | TcpFlags.ACK : TcpFlags.SYN | TcpFlags.ACK);
        }
        else if (segment._fin)
        {
            Reply(segment, PeerSequence + 1, TcpFlags.RST | TcpFlags.ACK);
        }
    }

    private static void Reply(TcpPacket segment, uint sequence, TcpFlags flags)
    {
        TcpPacket reply = new(segment.DestinationIP, segment.SourceIP, segment.DestinationPort, segment.SourcePort,
            sequence, segment.SequenceNumber + 1, 20, (byte)flags, PeerWindow, 0);
        NetworkStack.HandlePacket(reply.RawData, reply.RawData.Length);
    }

    private void AnswerDatagram(UdpPacket datagram)
    {
        byte[] data = datagram.GetUdpData();
        if (datagram.DestinationPort != NameServerPort)
        {
            Datagrams.Add(datagram.DestinationIP + ":" + datagram.DestinationPort + " " + Convert.ToHexString(data));
            return;
        }

        Asked?.Invoke();

        // The query's identifier and question back (RFC 1035, section 4.1):
        // a response with recursion available, whose code is 0, or 3 for a
        // name that does not exist. The question ends with its type and class
        // after the zero that closes the name; the stack's query goes on
        // past it, a byte for each dot of the name.
        int questionEnd = Array.IndexOf(data, (byte)0, DnsHeaderLength) + 5;
        List<byte> message =
        [
            data[0], data[1], 0x81, (byte)(Addresses.Length == 0 ? 0x83 : 0x80),
            0, 1, 0, (byte)Addresses.Length, 0, 0, 0, 0,
            .. data.AsSpan(DnsHeaderLength, questionEnd - DnsHeaderLength),
        ];

        // An A record of a minute for each address, its name a pointer to
        // the question's.
        foreach (Address4 address in Addresses)
        {
            message.AddRange([0xC0, DnsHeaderLength, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, .. address.ToBytes()]);
        }

        UdpPacket reply = new(datagram.DestinationIP, datagram.SourceIP, NameServerPort, datagram.SourcePort, message.ToArray());
        NetworkStack.HandlePacket(reply.RawData, reply.RawData.Length);
    }
}
