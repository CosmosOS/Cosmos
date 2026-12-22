// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.HAL.Devices.Network;

namespace Cosmos.Kernel.System.Network.Protocols;

/// <summary>
/// An Ethernet frame, the root of the packet hierarchy. The frame lives in
/// <see cref="RawData"/>; every header property is a snapshot parsed from
/// that buffer at construction time and is not refreshed by later writes to
/// the buffer. Derived types lay their headers into the same buffer from
/// their constructors, including checksums: there is no separate
/// finalize-before-send step.
/// </summary>
// For more info, refer to http://standards.ieee.org/about/get/802/802.3.html
[Experimental(Experimentals.PacketSeamDiagId)]
public class EthernetPacket
{
    /// <summary>Parsed source MAC address backing <see cref="SourceMac"/>.</summary>
    private protected MacAddress _srcMAC;

    /// <summary>Parsed destination MAC address backing <see cref="DestinationMac"/>.</summary>
    private protected MacAddress _destMAC;

    // This experimental packet seam intentionally exposes the live frame for custom protocol construction.
#pragma warning disable CA1819
    /// <summary>
    /// The complete wire image of the frame. The property is get-only but
    /// the array contents are mutable; header properties parsed from it do
    /// not track direct writes, and checksums computed at construction are
    /// not recomputed.
    /// </summary>
    public byte[] RawData { get; }
#pragma warning restore CA1819

    /// <summary>
    /// True while <see cref="RawData"/> is a frame <see cref="FramePool"/>
    /// lent, which only a segment a TCP connection builds to send is in:
    /// <see cref="ReleaseFrame"/> hands it back.
    /// </summary>
    internal bool FrameLent { get; private protected set; }

    /// <summary>
    /// The source MAC address. The setter (used by the transmit path when
    /// it stamps the sending device's address) writes the address into the
    /// buffer and keeps it; no other field changes.
    /// </summary>
    public MacAddress SourceMac
    {
        get => _srcMAC;
        internal set
        {
            value._bytes.AsSpan().CopyTo(RawData.AsSpan(6));
            _srcMAC = value;
        }
    }

    /// <summary>
    /// The destination MAC address. The setter (used by the transmit path
    /// once ARP resolution completes) writes the address into the buffer and
    /// keeps it; no other field changes.
    /// </summary>
    public MacAddress DestinationMac
    {
        get => _destMAC;
        internal set
        {
            value._bytes.AsSpan().CopyTo(RawData);
            _destMAC = value;
        }
    }

    /// <summary>
    /// The EtherType of the frame (0x0800 IPv4, 0x0806 ARP).
    /// </summary>
    public ushort EthernetType { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="EthernetPacket"/> class
    /// over existing frame bytes. The array is stored by reference, not
    /// copied: the caller must not reuse the buffer while the packet is
    /// alive.
    /// </summary>
    /// <param name="rawData">The raw data of the packet.</param>
    public EthernetPacket(byte[] rawData)
    {
        RawData = rawData;
        _destMAC = new MacAddress(rawData, 0);
        _srcMAC = new MacAddress(rawData, 6);
        InitializeFields();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EthernetPacket"/> class, with specified type and size.
    /// </summary>
    /// <param name="type">EtherType of the frame.</param>
    /// <param name="packetSize">Total frame size in bytes; the buffer is allocated here.</param>
    private protected EthernetPacket(ushort type, int packetSize)
        : this(MacAddress.None, MacAddress.None, type, packetSize)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EthernetPacket"/> class, with specified destination, source, type and size.
    /// </summary>
    /// <param name="dest">Destination MAC address.</param>
    /// <param name="src">Source MAC address.</param>
    /// <param name="type">EtherType of the frame.</param>
    /// <param name="packetSize">Total frame size in bytes; the buffer is allocated here.</param>
    private protected EthernetPacket(MacAddress dest, MacAddress src, ushort type, int packetSize)
        : this(dest, src, type, new byte[packetSize])
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EthernetPacket"/> class in
    /// <paramref name="frame"/>, writing the Ethernet header into it.
    /// </summary>
    /// <param name="dest">Destination MAC address.</param>
    /// <param name="src">Source MAC address.</param>
    /// <param name="type">EtherType of the frame.</param>
    /// <param name="frame">The frame, zeroed and of the packet's total size: a new array, or one <see cref="FramePool"/> lent.</param>
    private protected EthernetPacket(MacAddress dest, MacAddress src, ushort type, byte[] frame)
    {
        RawData = frame;
        dest._bytes.AsSpan().CopyTo(RawData);
        src._bytes.AsSpan().CopyTo(RawData.AsSpan(6));
        _destMAC = dest;
        _srcMAC = src;

        RawData[12] = (byte)(type >> 8);
        RawData[13] = (byte)(type >> 0);
        InitializeFields();
    }

    /// <summary>
    /// Parses the header fields from <see cref="RawData"/> into the typed
    /// properties. Runs from each constructor of the chain, the base
    /// constructor included, before derived-type state exists. The addresses
    /// are not parsed here, since each would be a new object on every run:
    /// a parse constructor reads them from the frame and a build constructor
    /// keeps the ones it was given, once.
    /// </summary>
    private protected virtual void InitializeFields()
    {
        EthernetType = (ushort)((RawData[12] << 8) | RawData[13]);
    }

    /// <summary>
    /// Hands <see cref="RawData"/> back to <see cref="FramePool"/> when it
    /// lent it, once the outgoing buffer is done with the packet: it refused
    /// the packet, the device copied the frame, the packet had no route, or
    /// the buffer gave up on its queue. Nothing reads the packet after.
    /// Any other packet keeps its frame.
    /// </summary>
    internal void ReleaseFrame()
    {
        if (FrameLent)
        {
            FrameLent = false;
            FramePool.Return(RawData);
        }
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return $"Ethernet Packet : Src={_srcMAC}, Dest={_destMAC}, Type={EthernetType}";
    }
}
