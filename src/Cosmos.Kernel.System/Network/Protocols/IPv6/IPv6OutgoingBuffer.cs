// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Devices.Network;

namespace Cosmos.Kernel.System.Network.Protocols.IPv6;

/// <summary>
/// The IPv6 packets of <see cref="OutgoingQueue"/>: a packet to a multicast
/// group leaves at once, a packet to a unicast neighbor waits for Neighbor
/// Discovery to resolve its MAC address, one solicitation per packet.
/// </summary>
internal static class IPv6OutgoingBuffer
{
    private sealed class Entry : OutgoingPacket
    {
        internal override IPv6Packet Packet { get; }

        internal bool SolicitationSent { get; set; }

        internal Entry(INetworkDevice nic, IPv6Packet packet, MacAddress? returnMac)
            : base(nic, returnMac)
        {
            Packet = packet;
        }

        internal override PassOutcome Advance()
        {
            return IPv6OutgoingBuffer.Advance(this);
        }
    }

    /// <summary>
    /// Queues a packet, resolving the sending device from the packet's source
    /// address. A packet it refuses never enters the queue, so it hands back
    /// here the frame a connection's segment was lent.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <param name="returnMac">For an answer to a received frame, the MAC address the frame came from, where the packet goes when the neighbor is not resolved.</param>
    /// <returns>False when no configured interface carries the packet's source address.</returns>
    internal static bool AddPacket(IPv6Packet packet, MacAddress? returnMac = null)
    {
        using (NetworkStackLock.Enter())
        {
            if (!NetworkStack.AddressMap.TryGetValue(packet.SourceIP, out INetworkDevice? device))
            {
                packet.ReleaseFrame();
                return false;
            }

            packet.SourceMac = device.MacAddress;
            OutgoingQueue.Add(new Entry(device, packet, returnMac));
            return true;
        }
    }

    /// <summary>
    /// Moves one queued packet on: sends it when it goes to a multicast
    /// group, when its neighbor resolved, or when it answers a frame, back
    /// where that one came from. Solicits the neighbor once otherwise. Under
    /// the stack's lock.
    /// </summary>
    private static PassOutcome Advance(Entry entry)
    {
        IPv6Packet packet = entry.Packet;
        if (!packet.DestinationIP.IsMulticast)
        {
            MacAddress? neighborMac = NeighborCache.Resolve(packet.DestinationIP) ?? entry.ReturnMac;
            if (neighborMac is null)
            {
                return Solicit(entry);
            }

            packet.DestinationMac = neighborMac;
        }

        return entry.Nic.Send(packet.RawData, packet.RawData.Length) ? PassOutcome.Left : PassOutcome.Refused;
    }

    /// <summary>
    /// Asks for the MAC address of a packet's destination, once. A
    /// solicitation the device refuses is sent again on the next pass.
    /// </summary>
    private static PassOutcome Solicit(Entry entry)
    {
        if (entry.SolicitationSent)
        {
            return PassOutcome.Waiting;
        }

        IPv6Packet packet = entry.Packet;
        NeighborSolicitation solicitation = new(packet.SourceIP, packet.DestinationIP, entry.Nic.MacAddress);
        if (!entry.Nic.Send(solicitation.RawData, solicitation.RawData.Length))
        {
            return PassOutcome.Refused;
        }

        entry.SolicitationSent = true;
        return PassOutcome.Waiting;
    }
}
