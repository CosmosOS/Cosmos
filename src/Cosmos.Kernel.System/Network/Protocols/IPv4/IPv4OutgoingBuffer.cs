// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network.Protocols.Arp;

namespace Cosmos.Kernel.System.Network.Protocols.IPv4;

/// <summary>
/// The IPv4 packets of <see cref="OutgoingQueue"/>: a broadcast leaves at
/// once, any other packet waits for ARP to resolve the MAC address of its
/// destination, or of the sending device's gateway when the destination is
/// off that device's link.
/// </summary>
internal static class IPv4OutgoingBuffer
{
    private sealed class BufferEntry : OutgoingPacket
    {
        internal enum EntryStatus
        {
            Added,
            ArpSent,
            JustSend,
            Done,
            DhcpRequest
        }

        internal override IPPacket Packet { get; }
        public EntryStatus Status { get; set; }
        public Address? NextHop { get; set; }

        public BufferEntry(INetworkDevice nic, IPPacket packet, MacAddress? returnMac)
            : base(nic, returnMac)
        {
            Packet = packet;

            if (Packet.DestinationIP.IsBroadcastAddress)
            {
                Status = EntryStatus.DhcpRequest;
            }
            else
            {
                Status = EntryStatus.Added;
            }
        }

        internal override PassOutcome Advance()
        {
            return IPv4OutgoingBuffer.Advance(this);
        }
    }

    /// <summary>
    /// Adds a packet to the buffer, resolving the sending device from the
    /// packet's source address. A packet it refuses never enters the queue,
    /// so it hands back here the frame a connection's segment was lent.
    /// </summary>
    /// <param name="packet">The IP packet.</param>
    /// <param name="returnMac">For an answer to a received frame, the MAC address the frame came from, where the packet goes when its next hop is not resolved.</param>
    /// <returns>False when no configured interface matches the packet's source address.</returns>
    public static bool AddPacket(IPPacket packet, MacAddress? returnMac = null)
    {
        using (NetworkStackLock.Enter())
        {
            INetworkDevice? device = IPConfig.FindInterface(packet.SourceIP);
            if (device is null)
            {
                packet.ReleaseFrame();
                return false;
            }

            AddPacket(packet, device, returnMac);
            return true;
        }
    }

    /// <summary>
    /// Adds a packet to the buffer.
    /// </summary>
    /// <param name="packet">The IP packet.</param>
    /// <param name="device">The Network Interface Controller.</param>
    /// <param name="returnMac">For an answer to a received frame, the MAC address the frame came from, where the packet goes when its next hop is not resolved.</param>
    public static void AddPacket(IPPacket packet, INetworkDevice device, MacAddress? returnMac = null)
    {
        using (NetworkStackLock.Enter())
        {
            packet.SourceMac = device.MacAddress;
            OutgoingQueue.Add(new BufferEntry(device, packet, returnMac));
        }
    }

    /// <summary>
    /// Moves one queued packet on: sends it once its next hop's MAC address
    /// is known, asks ARP for the address otherwise. Under the stack's lock.
    /// </summary>
    private static PassOutcome Advance(BufferEntry entry)
    {
        switch (entry.Status)
        {
            case BufferEntry.EntryStatus.Added:
                Address? nextHop = IPConfig.FindNextHop(entry.Nic, entry.Packet.DestinationIP);
                entry.NextHop = nextHop;
                return nextHop is null ? PassOutcome.Left : SendOrResolve(entry, nextHop);
            case BufferEntry.EntryStatus.ArpSent:
                MacAddress? repliedMac = entry.NextHop is null ? null : ArpCache.Resolve(entry.NextHop);
                return repliedMac is null ? PassOutcome.Waiting : Transmit(entry, repliedMac);
            case BufferEntry.EntryStatus.DhcpRequest:
            case BufferEntry.EntryStatus.JustSend:
                return Transmit(entry, null);
            default:
                return PassOutcome.Left;
        }
    }

    /// <summary>
    /// Sends the packet when ARP already knows <paramref name="nextHop"/>,
    /// or when it answers a frame, back where that one came from. Asks ARP
    /// otherwise. A request the device refuses is asked again on the next
    /// pass.
    /// </summary>
    private static PassOutcome SendOrResolve(BufferEntry entry, Address nextHop)
    {
        MacAddress? mac = ArpCache.Resolve(nextHop) ?? entry.ReturnMac;
        if (mac is not null)
        {
            return Transmit(entry, mac);
        }

        ArpRequestEthernet request = new(
            entry.Nic.MacAddress,
            entry.Packet.SourceIP,
            MacAddress.Broadcast,
            nextHop,
            MacAddress.None
        );
        if (!entry.Nic.Send(request.RawData, request.RawData.Length))
        {
            return PassOutcome.Refused;
        }

        entry.Status = BufferEntry.EntryStatus.ArpSent;
        return PassOutcome.Waiting;
    }

    /// <summary>
    /// Hands the frame to its device, addressed to <paramref name="mac"/>
    /// unless it carries its destination already (a broadcast, or a frame
    /// refused earlier). A refused frame keeps its address and is handed
    /// over again on the next pass.
    /// </summary>
    private static PassOutcome Transmit(BufferEntry entry, MacAddress? mac)
    {
        if (mac is not null)
        {
            entry.Packet.DestinationMac = mac;
        }

        if (entry.Nic.Send(entry.Packet.RawData, entry.Packet.RawData.Length))
        {
            return PassOutcome.Left;
        }

        if (entry.Status != BufferEntry.EntryStatus.DhcpRequest)
        {
            entry.Status = BufferEntry.EntryStatus.JustSend;
        }

        return PassOutcome.Refused;
    }
}
