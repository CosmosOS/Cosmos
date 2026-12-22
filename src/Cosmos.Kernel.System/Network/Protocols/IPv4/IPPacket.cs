// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network.Protocols.Arp;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using Cosmos.Kernel.System.Network.Protocols.Udp;

namespace Cosmos.Kernel.System.Network.Protocols.IPv4;

/// <summary>
/// An IPv4 packet over Ethernet. The build constructors write the complete
/// IPv4 header, including the header checksum, at construction time; the
/// checksum is never recomputed, so the header bytes must not be modified
/// afterwards. Derive from this class to implement a custom IP protocol that
/// only IPv4 carries: pass the protocol number and payload length to a build
/// constructor and write the payload into
/// <see cref="EthernetPacket.RawData"/> from <see cref="DataOffset"/> onward.
/// A protocol that both versions carry composes an
/// <see cref="InternetPacket"/> instead of deriving from this class, the way
/// <see cref="UdpPacket"/> and <see cref="TcpPacket"/> do.
/// </summary>
[Experimental(Experimentals.PacketSeamDiagId)]
public class IPPacket : InternetPacket
{
    /// <summary>Header length in 32-bit words, as parsed from the IHL field.</summary>
    private protected byte _ipHeaderLength;

    /// <summary>Parsed source address backing <see cref="SourceIP"/>.</summary>
    private Address _sourceIP = null!;

    /// <summary>Parsed destination address backing <see cref="DestinationIP"/>.</summary>
    private Address _destinationIP = null!;

    /// <summary>Parsed payload offset backing <see cref="DataOffset"/>.</summary>
    private ushort _dataOffset;

    private static ushort s_nextFragmentID;

    /// <summary>
    /// Gets the next IP fragment ID. Reading advances the counter.
    /// </summary>
    internal static ushort NextIPFragmentID => s_nextFragmentID++;

    /// <summary>
    /// Gets the IP version of the packet.
    /// </summary>
    public byte IPVersion { get; private set; }

    /// <summary>
    /// Gets the length of the IP header, in bytes.
    /// </summary>
    public ushort HeaderLength => (ushort)(_ipHeaderLength * 4);

    /// <summary>
    /// Gets the type of service.
    /// </summary>
    public byte TypeOfService { get; private set; }

    /// <summary>
    /// Gets the total length of the IP packet (header plus payload), in bytes.
    /// </summary>
    public ushort IPLength { get; private set; }

    /// <summary>
    /// Gets the fragment ID.
    /// </summary>
    public ushort FragmentID { get; private set; }

    /// <summary>
    /// Gets the 3 flag bits of the packet.
    /// </summary>
    public byte IPFlags { get; private set; }

    /// <summary>
    /// Gets the fragment offset.
    /// </summary>
    public ushort FragmentOffset { get; private set; }

    /// <summary>
    /// Gets the TTL (Time-To-Live) of the packet.
    /// </summary>
    public byte TTL { get; private set; }

    /// <summary>
    /// Gets the IP protocol number of the payload (1 ICMP, 6 TCP, 17 UDP).
    /// </summary>
    public byte Protocol { get; private set; }

    /// <summary>
    /// Gets the IP header checksum as parsed from the header. On locally
    /// built packets it holds the value computed at construction.
    /// </summary>
    public ushort IPCRC { get; private set; }

    /// <summary>
    /// Gets the source IP address.
    /// </summary>
    public override Address SourceIP => _sourceIP;

    /// <summary>
    /// Gets the destination IP address.
    /// </summary>
    public override Address DestinationIP => _destinationIP;

    /// <summary>
    /// Gets the offset of the IP payload from the start of the frame
    /// (Ethernet header plus IP header), in bytes.
    /// </summary>
    public override ushort DataOffset => _dataOffset;

    /// <summary>
    /// Gets the length of the IP payload, in bytes.
    /// </summary>
    public override ushort DataLength => (ushort)(IPLength - HeaderLength);

    /// <summary>
    /// Whether a transport section must carry a checksum. False: IPv4 checksums
    /// its own header, so UDP over IPv4 may leave its checksum field zero to
    /// say it computed none.
    /// </summary>
    internal override bool TransportChecksumRequired => false;

    // Intentional IPv4 extension seam: base constructors and protocol internals
    // are restricted to this assembly; retain external IPPacket derivation.
#pragma warning disable RS0022
    /// <summary>
    /// Initializes a new instance of the <see cref="IPPacket"/> class over
    /// existing frame bytes. The array is aliased, not copied, and neither
    /// the length fields nor the header checksum are validated.
    /// </summary>
    /// <param name="rawData">Raw data.</param>
    public IPPacket(byte[] rawData)
        : base(rawData)
    {
        _sourceIP = new Address4(RawData, 26);
        _destinationIP = new Address4(RawData, 30);
    }
#pragma warning restore RS0022

    /// <summary>
    /// Initializes a new instance of the <see cref="IPPacket"/> class. The
    /// source MAC is looked up from the configured devices by the source IP
    /// (<see cref="MacAddress.None"/> when the address is not configured)
    /// and the destination MAC is left unset for ARP resolution at send
    /// time.
    /// </summary>
    /// <param name="dataLength">Length of the IP payload, in bytes.</param>
    /// <param name="protocol">IP protocol number of the payload.</param>
    /// <param name="source">Source address.</param>
    /// <param name="dest">Destination address.</param>
    /// <param name="flags">Raw value of header byte 20: the 3 flag bits followed by the upper 5 bits of the fragment offset.</param>
    internal IPPacket(ushort dataLength, byte protocol, Address source, Address dest, byte flags)
        : this(GetSourceMac(source), MacAddress.None, dataLength, protocol, source, dest, flags)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IPPacket"/> class in
    /// <paramref name="frame"/>, as the constructor without it does in an
    /// array of its own.
    /// </summary>
    /// <param name="dataLength">Length of the IP payload, in bytes.</param>
    /// <param name="protocol">IP protocol number of the payload.</param>
    /// <param name="source">Source address.</param>
    /// <param name="dest">Destination address.</param>
    /// <param name="flags">Raw value of header byte 20: the 3 flag bits followed by the upper 5 bits of the fragment offset.</param>
    /// <param name="frame">The frame, zeroed and 34 bytes longer than <paramref name="dataLength"/>.</param>
    internal IPPacket(ushort dataLength, byte protocol, Address source, Address dest, byte flags, byte[] frame)
        : this(GetSourceMac(source), MacAddress.None, dataLength, protocol, source, dest, flags, frame)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IPPacket"/> class with
    /// a known destination MAC (used for broadcast destinations, which skip
    /// ARP resolution).
    /// </summary>
    /// <param name="dataLength">Length of the IP payload, in bytes.</param>
    /// <param name="protocol">IP protocol number of the payload.</param>
    /// <param name="source">Source address.</param>
    /// <param name="dest">Destination address.</param>
    /// <param name="flags">Raw value of header byte 20: the 3 flag bits followed by the upper 5 bits of the fragment offset.</param>
    /// <param name="destMac">Destination MAC address.</param>
    internal IPPacket(ushort dataLength, byte protocol, Address source, Address dest, byte flags, MacAddress destMac)
        : this(GetSourceMac(source), destMac, dataLength, protocol, source, dest, flags)
    {
    }

    // Intentional IPv4 extension seam: base constructors and protocol internals
    // are restricted to this assembly; retain external IPPacket derivation.
#pragma warning disable RS0022
    /// <summary>
    /// Initializes a new instance of the <see cref="IPPacket"/> class,
    /// writing the complete IPv4 header: TTL 0x80, a fragment ID drawn from
    /// a global counter, and the header checksum computed here.
    /// </summary>
    /// <param name="srcMac">Source MAC address.</param>
    /// <param name="destMac">Destination MAC address.</param>
    /// <param name="dataLength">Length of the IP payload, in bytes.</param>
    /// <param name="protocol">IP protocol number of the payload.</param>
    /// <param name="source">Source address.</param>
    /// <param name="dest">Destination address.</param>
    /// <param name="flags">Raw value of header byte 20: the 3 flag bits followed by the upper 5 bits of the fragment offset.</param>
    public IPPacket(MacAddress srcMac, MacAddress destMac, ushort dataLength, byte protocol,
        Address source, Address dest, byte flags)
        : this(srcMac, destMac, dataLength, protocol, source, dest, flags, new byte[dataLength + 14 + 20])
    {
    }
#pragma warning restore RS0022

    /// <summary>
    /// Writes the Ethernet header and the complete IPv4 header into
    /// <paramref name="frame"/>, as the public constructor describes.
    /// </summary>
    private IPPacket(MacAddress srcMac, MacAddress destMac, ushort dataLength, byte protocol,
        Address source, Address dest, byte flags, byte[] frame)
        : base(destMac, srcMac, EtherTypeIPv4, frame)
    {
        RawData[14] = 0x45;
        RawData[15] = 0;
        IPLength = (ushort)(dataLength + 20);
        _ipHeaderLength = 5;

        RawData[16] = (byte)((IPLength >> 8) & 0xFF);
        RawData[17] = (byte)((IPLength >> 0) & 0xFF);
        FragmentID = NextIPFragmentID;
        RawData[18] = (byte)((FragmentID >> 8) & 0xFF);
        RawData[19] = (byte)((FragmentID >> 0) & 0xFF);
        RawData[20] = flags;
        RawData[21] = 0x00;
        RawData[22] = 0x80;
        RawData[23] = protocol;
        RawData[24] = 0x00;
        RawData[25] = 0x00;
        for (int b = 0; b < 4; b++)
        {
            RawData[26 + b] = source.Parts[b];
            RawData[30 + b] = dest.Parts[b];
        }
        // An IPv4 address is kept as given; any other was written as its
        // first four bytes, which are what the header holds.
        _sourceIP = source as Address4 ?? new Address4(RawData, 26);
        _destinationIP = dest as Address4 ?? new Address4(RawData, 30);
        IPCRC = CalcIPCrc(20);
        RawData[24] = (byte)((IPCRC >> 8) & 0xFF);
        RawData[25] = (byte)((IPCRC >> 0) & 0xFF);

        InitializeFields();
    }

    /// <summary>
    /// Handles a single IPv4 packet.
    /// </summary>
    /// <param name="packetData">The raw data of the packet.</param>
    internal static void IPv4Handler(byte[] packetData)
    {
        IPPacket ipPacket = new(packetData);

        ArpCache.Update(ipPacket.SourceIP, ipPacket.SourceMac);

        bool isForUs = NetworkStack.AddressMap.ContainsKey(ipPacket.DestinationIP);
        bool isBroadcast = ipPacket.DestinationIP.Parts[3] == 255;

        if (isForUs || isBroadcast)
        {
            switch (ipPacket.Protocol)
            {
                case ProtocolIcmp:
                    IcmpPacket.ICMPHandler(packetData);
                    break;
                case ProtocolTcp:
                    TcpPacket.TCPHandler(ipPacket);
                    break;
                case ProtocolUdp:
                    UdpPacket.UDPHandler(ipPacket);
                    break;
            }
        }
    }

    /// <summary>
    /// Gets the source MAC address from the NetworkStack based on source IP.
    /// </summary>
    private static MacAddress GetSourceMac(Address sourceIP)
    {
        return NetworkStack.AddressMap.TryGetValue(sourceIP, out INetworkDevice? device) ? device.MacAddress : MacAddress.None;
    }

    /// <summary>
    /// Parses the IPv4 header fields from <see cref="EthernetPacket.RawData"/>,
    /// in addition to the base fields, except the addresses, which the
    /// constructors set once. No length field is validated.
    /// </summary>
    private protected override void InitializeFields()
    {
        base.InitializeFields();
        IPVersion = (byte)((RawData[14] & 0xF0) >> 4);
        _ipHeaderLength = (byte)(RawData[14] & 0x0F);
        TypeOfService = RawData[15];
        IPLength = (ushort)((RawData[16] << 8) | RawData[17]);
        FragmentID = (ushort)((RawData[18] << 8) | RawData[19]);
        IPFlags = (byte)((RawData[20] & 0xE0) >> 5);
        FragmentOffset = (ushort)(((RawData[20] & 0x1F) << 8) | RawData[21]);
        TTL = RawData[22];
        Protocol = RawData[23];
        IPCRC = (ushort)((RawData[24] << 8) | RawData[25]);
        _dataOffset = (ushort)(14 + HeaderLength);
    }

    /// <summary>
    /// Computes the Internet ones'-complement checksum over a range of
    /// <see cref="EthernetPacket.RawData"/>. Available to derived packet
    /// types for their own header checksums.
    /// </summary>
    /// <param name="offset">The offset, in bytes.</param>
    /// <param name="length">The length, in bytes.</param>
    private protected ushort CalcOcCrc(ushort offset, ushort length)
    {
        return CalcOcCrc(RawData, offset, length);
    }

    /// <summary>
    /// Computes the IPv4 header checksum over the first
    /// <paramref name="headerLength"/> bytes of the IP header.
    /// </summary>
    /// <param name="headerLength">The length of the header, in bytes.</param>
    private protected ushort CalcIPCrc(ushort headerLength)
    {
        return CalcOcCrc(14, headerLength);
    }

    /// <summary>
    /// Computes a transport checksum with the IPv4 pseudo-header of RFC 793:
    /// the source and destination addresses, a zero byte, the protocol number
    /// and the transport length.
    /// </summary>
    /// <param name="protocol">The protocol number to put in the pseudo-header.</param>
    /// <param name="length">The transport length: the whole section, header included.</param>
    internal override ushort ComputeTransportChecksum(byte protocol, ushort length)
    {
        // The zero byte and the protocol byte pair up into one word, so the
        // protocol number adds as-is.
        uint sum = SumWords(RawData, 26, 8);
        sum += protocol;
        sum += length;
        sum += SumWords(RawData, DataOffset, length);

        return (ushort)~Fold(sum);
    }

    /// <inheritdoc/>
    internal override bool Enqueue()
    {
        return IPv4OutgoingBuffer.AddPacket(this);
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return $"IP Packet Src={SourceIP}, Dest={DestinationIP}, Protocol={Protocol}, TTL={TTL}, DataLen={DataLength}";
    }
}
