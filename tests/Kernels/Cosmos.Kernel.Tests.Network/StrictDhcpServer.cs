using System;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network;

namespace Cosmos.Kernel.Tests.Network;

/// <summary>
/// A network device with a DHCP server behind it that answers as RFC 2131
/// tells a server to, and as dnsmasq does, where QEMU's own is lenient: a
/// reply goes to the offered address unless the client set the broadcast flag,
/// and a request that names no server is taken for a rebooting client's, which
/// a server with no lease for it leaves unanswered. White-box:
/// <see cref="INetworkDevice"/> is the stack's internal device contract, which
/// this suite reaches through InternalsVisibleTo.
/// </summary>
internal sealed class StrictDhcpServer : INetworkDevice
{
    private const int EthernetHeaderLength = 14;
    private const int BootpOffset = 42;
    private const int TransactionOffset = BootpOffset + 4;
    private const int FlagsOffset = BootpOffset + 10;
    private const int ClientHardwareOffset = BootpOffset + 28;
    private const int OptionsOffset = BootpOffset + 240;

    private const byte MessageTypeOption = 53;
    private const byte ServerIdentifierOption = 54;
    private const byte DiscoverType = 1;
    private const byte OfferType = 2;
    private const byte RequestType = 3;
    private const byte AckType = 5;

    private static readonly byte[] s_serverMac = [0x02, 0x00, 0x00, 0x00, 0x77, 0x01];
    private static readonly byte[] s_serverAddress = [192, 168, 77, 1];

    /// <summary>The address the server leases.</summary>
    public static readonly Address4 LeasedAddress = new(192, 168, 77, 20);

    public string Name => "dhcp0";

    public MacAddress MacAddress { get; }

    public bool LinkUp => true;

    public bool Ready => true;

    public PacketReceivedHandler? OnPacketReceived { get; set; }

    /// <summary>Whether every DHCP message that came had the broadcast flag set.</summary>
    public bool AskedForBroadcast { get; private set; } = true;

    /// <summary>The transaction of the offer, and of the request that answered it.</summary>
    public uint OfferTransaction { get; private set; }

    public uint RequestTransaction { get; private set; }

    /// <summary>The server the request named, null when it named none.</summary>
    public byte[]? RequestedServer { get; private set; }

    /// <summary>How many requests came.</summary>
    public int Requests { get; private set; }

    public StrictDhcpServer(MacAddress mac)
    {
        MacAddress = mac;
    }

    public void Initialize()
    {
    }

    public void Enable()
    {
    }

    public void Disable()
    {
    }

    public bool Send(byte[] data, int length)
    {
        ReadOnlySpan<byte> frame = data.AsSpan(0, length);
        if (length <= OptionsOffset || frame[12] != 0x08 || frame[13] != 0x00 || frame[23] != 17 || frame[37] != 67)
        {
            return true;
        }

        bool broadcast = (frame[FlagsOffset] & 0x80) != 0;
        AskedForBroadcast &= broadcast;
        uint transaction = ((uint)frame[TransactionOffset] << 24) | ((uint)frame[TransactionOffset + 1] << 16)
            | ((uint)frame[TransactionOffset + 2] << 8) | frame[TransactionOffset + 3];
        byte type = Option(frame, MessageTypeOption) is { Length: 1 } value ? value[0] : (byte)0;
        if (type == DiscoverType)
        {
            OfferTransaction = transaction;
            OnPacketReceived?.Invoke(Reply(frame, OfferType, broadcast), ReplyLength);
        }
        else if (type == RequestType)
        {
            Requests++;
            RequestTransaction = transaction;
            RequestedServer = Option(frame, ServerIdentifierOption);
            if (RequestedServer is not null && RequestedServer.AsSpan().SequenceEqual(s_serverAddress))
            {
                OnPacketReceived?.Invoke(Reply(frame, AckType, broadcast), ReplyLength);
            }
        }

        return true;
    }

    private static byte[]? Option(ReadOnlySpan<byte> frame, byte wanted)
    {
        int at = OptionsOffset;
        while (at + 1 < frame.Length && frame[at] != 0xFF)
        {
            int length = frame[at + 1];
            if (frame[at] == wanted && at + 2 + length <= frame.Length)
            {
                return frame.Slice(at + 2, length).ToArray();
            }

            at += 2 + length;
        }

        return null;
    }

    /// <summary>The options of a reply: 53, 54, 1, 3 and the end mark. No name server, which would stay in the stack's list for the cells after.</summary>
    private const int ReplyOptionsLength = 3 + 6 + 6 + 6 + 1;
    private const int ReplyLength = OptionsOffset + ReplyOptionsLength;

    private static byte[] Reply(ReadOnlySpan<byte> request, byte type, bool broadcast)
    {
        byte[] reply = new byte[ReplyLength];
        byte[] leased = [LeasedAddress.Parts[0], LeasedAddress.Parts[1], LeasedAddress.Parts[2], LeasedAddress.Parts[3]];
        byte[] everyone = [255, 255, 255, 255];

        // Ethernet: to the client's own address, or to all of them.
        if (broadcast)
        {
            Array.Fill(reply, (byte)0xFF, 0, 6);
        }
        else
        {
            request.Slice(ClientHardwareOffset, 6).CopyTo(reply);
        }

        s_serverMac.CopyTo(reply, 6);
        reply[12] = 0x08;

        // IPv4 and UDP, the datagram with no checksum, which UDP allows.
        int ipLength = ReplyLength - EthernetHeaderLength;
        reply[14] = 0x45;
        reply[16] = (byte)(ipLength >> 8);
        reply[17] = (byte)ipLength;
        reply[22] = 64;
        reply[23] = 17;
        s_serverAddress.CopyTo(reply, 26);
        (broadcast ? everyone : leased).CopyTo(reply, 30);
        int sum = 0;
        for (int i = 14; i < 34; i += 2)
        {
            sum += (reply[i] << 8) | reply[i + 1];
        }

        sum = (sum & 0xFFFF) + (sum >> 16);
        sum = ~((sum & 0xFFFF) + (sum >> 16)) & 0xFFFF;
        reply[24] = (byte)(sum >> 8);
        reply[25] = (byte)sum;
        reply[35] = 67;
        reply[37] = 68;
        reply[38] = (byte)((ipLength - 20) >> 8);
        reply[39] = (byte)(ipLength - 20);

        // BOOTP: the request's own transaction, flags and hardware address back.
        reply[BootpOffset] = 2;
        reply[BootpOffset + 1] = 1;
        reply[BootpOffset + 2] = 6;
        request.Slice(TransactionOffset, 4).CopyTo(reply.AsSpan(TransactionOffset));
        request.Slice(FlagsOffset, 2).CopyTo(reply.AsSpan(FlagsOffset));
        leased.CopyTo(reply, BootpOffset + 16);
        request.Slice(ClientHardwareOffset, 6).CopyTo(reply.AsSpan(ClientHardwareOffset));
        byte[] options =
        [
            0x63, 0x82, 0x53, 0x63,
            MessageTypeOption, 1, type,
            ServerIdentifierOption, 4, .. s_serverAddress,
            1, 4, 255, 255, 255, 0,
            3, 4, .. s_serverAddress,
            0xFF,
        ];
        options.CopyTo(reply, OptionsOffset - 4);
        return reply;
    }
}
