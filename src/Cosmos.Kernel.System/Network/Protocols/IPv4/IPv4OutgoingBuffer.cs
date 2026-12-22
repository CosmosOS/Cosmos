// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network.Protocols.Arp;

namespace Cosmos.Kernel.System.Network.Protocols.IPv4;

/// <summary>
/// The outgoing IPv4 queue: a broadcast leaves at once, any other packet
/// waits for ARP to resolve the MAC address of its destination, or of its
/// gateway when the destination is off the link.
/// </summary>
internal static class IPv4OutgoingBuffer
{
    private sealed class BufferEntry
    {
        internal enum EntryStatus
        {
            Added,
            ArpSent,
            RouteArpSent,
            JustSend,
            Done,
            DhcpRequest
        }

        public INetworkDevice NIC { get; }
        public IPPacket Packet { get; }
        public EntryStatus Status { get; set; }
        public Address? NextHop { get; set; }

        public BufferEntry(INetworkDevice nic, IPPacket packet)
        {
            NIC = nic;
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
    }

    /// <summary>Spins of the send loop before the queue is abandoned.</summary>
    private const int MaxIterations = 10_000;

    /// <summary>
    /// The queue. Initialized eagerly to avoid issues with interrupt context.
    /// </summary>
    private static readonly List<BufferEntry> s_queue = [];

    /// <summary>
    /// Adds a packet to the buffer, resolving the sending device from the
    /// packet's source address. A packet it refuses never enters the queue,
    /// so it hands back here the frame a connection's segment was lent.
    /// </summary>
    /// <param name="packet">The IP packet.</param>
    /// <returns>False when no configured interface matches the packet's source address.</returns>
    public static bool AddPacket(IPPacket packet)
    {
        using (NetworkStackLock.Enter())
        {
            INetworkDevice? device = IPConfig.FindInterface(packet.SourceIP);
            if (device is null)
            {
                packet.ReleaseFrame();
                return false;
            }

            AddPacket(packet, device);
            return true;
        }
    }

    /// <summary>
    /// Adds a packet to the buffer.
    /// </summary>
    /// <param name="packet">The IP packet.</param>
    /// <param name="device">The Network Interface Controller.</param>
    public static void AddPacket(IPPacket packet, INetworkDevice device)
    {
        using (NetworkStackLock.Enter())
        {
            packet.SourceMac = device.MacAddress;
            s_queue.Add(new BufferEntry(device, packet));
        }
    }

    /// <summary>
    /// Sends packets from the buffer, pass after pass until it is empty or
    /// the iteration cap is reached. Each pass runs under the stack's lock;
    /// the wait between two passes does not, since the ARP replies a pass
    /// asked for come in on the kit worker, which needs the lock to deliver
    /// them. A caller that holds the lock already (the receive path, which
    /// answers a segment) keeps it through the wait: a frame the device
    /// refused still leaves as soon as the device sent the one before it,
    /// which both drivers see without the kit worker, but an ARP reply does
    /// not come in meanwhile. Past the cap it drops what is still queued
    /// and hands back the frames lent to its segments.
    /// </summary>
    internal static void Send()
    {
        int iterations = 0;

        while (true)
        {
            using (NetworkStackLock.Enter())
            {
                if (s_queue.Count == 0)
                {
                    return;
                }

                iterations++;
                if (iterations >= MaxIterations)
                {
                    Log.WriteString("[IPv4OutgoingBuffer] Queue abandoned: no ARP reply, or the device kept refusing frames\n");
                    foreach (BufferEntry entry in s_queue)
                    {
                        entry.Packet.ReleaseFrame();
                    }

                    s_queue.Clear();
                    return;
                }

                SendPass();
                if (s_queue.Count == 0)
                {
                    return;
                }
            }

            // Spin to let the receive path take the ARP replies, and the
            // device send what its transmit ring holds.
            Thread.SpinWait(10_000);
        }
    }

    /// <summary>
    /// One pass over the queue, oldest packet first, so the segments of a
    /// burst leave in the order they were queued: sends every packet whose
    /// next hop resolved and asks ARP for the others. A frame the device
    /// refuses (its transmit ring is full) stays queued with its MAC address
    /// and ends the pass, so nothing queued behind it overtakes it; the next
    /// pass hands it to the device again. A packet that leaves the queue
    /// hands back the frame a connection's segment was lent. Under the
    /// stack's lock.
    /// </summary>
    private static void SendPass()
    {
        int e = 0;
        while (e < s_queue.Count)
        {
            BufferEntry entry = s_queue[e];
            PassOutcome outcome = Advance(entry);
            if (outcome == PassOutcome.Refused)
            {
                return;
            }

            if (outcome == PassOutcome.Left)
            {
                entry.Packet.ReleaseFrame();
                s_queue.RemoveAt(e);
            }
            else
            {
                e++;
            }
        }
    }

    /// <summary>What one pass did with a queued packet.</summary>
    private enum PassOutcome
    {
        /// <summary>The packet left the queue: the device took it, or it has no route.</summary>
        Left,

        /// <summary>The packet waits for an ARP reply.</summary>
        Waiting,

        /// <summary>The device refused the frame, which stays queued.</summary>
        Refused,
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
                if (!IPConfig.IsLocalAddress(entry.Packet.DestinationIP))
                {
                    Address? nextHop = IPConfig.FindRoute(entry.Packet.DestinationIP);
                    entry.NextHop = nextHop;
                    if (nextHop is null)
                    {
                        return PassOutcome.Left;
                    }

                    return SendOrResolve(entry, nextHop, BufferEntry.EntryStatus.RouteArpSent);
                }

                return SendOrResolve(entry, entry.Packet.DestinationIP, BufferEntry.EntryStatus.ArpSent);
            case BufferEntry.EntryStatus.ArpSent:
                MacAddress? repliedMac = ArpCache.Resolve(entry.Packet.DestinationIP);
                return repliedMac is null ? PassOutcome.Waiting : Transmit(entry, repliedMac);
            case BufferEntry.EntryStatus.RouteArpSent:
                MacAddress? routedMac = entry.NextHop is null ? null : ArpCache.Resolve(entry.NextHop);
                return routedMac is null ? PassOutcome.Waiting : Transmit(entry, routedMac);
            case BufferEntry.EntryStatus.DhcpRequest:
            case BufferEntry.EntryStatus.JustSend:
                return Transmit(entry, null);
            default:
                return PassOutcome.Left;
        }
    }

    /// <summary>
    /// Sends the packet when ARP already knows <paramref name="target"/>,
    /// asks for it otherwise. A request the device refuses is asked again
    /// on the next pass.
    /// </summary>
    private static PassOutcome SendOrResolve(BufferEntry entry, Address target, BufferEntry.EntryStatus asked)
    {
        MacAddress? mac = ArpCache.Resolve(target);
        if (mac is not null)
        {
            return Transmit(entry, mac);
        }

        Log.WriteString("[IPv4OutgoingBuffer] Sending ARP request\n");
        ArpRequestEthernet request = new(
            entry.NIC.MacAddress,
            entry.Packet.SourceIP,
            MacAddress.Broadcast,
            target,
            MacAddress.None
        );
        if (entry.NIC.Send(request.RawData, request.RawData.Length))
        {
            entry.Status = asked;
        }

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

        if (entry.NIC.Send(entry.Packet.RawData, entry.Packet.RawData.Length))
        {
            return PassOutcome.Left;
        }

        if (entry.Status != BufferEntry.EntryStatus.DhcpRequest)
        {
            entry.Status = BufferEntry.EntryStatus.JustSend;
        }

        return PassOutcome.Refused;
    }

    /// <summary>
    /// Hands an ARP reply to the queued entries waiting on it: each one whose
    /// destination, or next hop, is the reply's sender takes the sender's MAC
    /// address and leaves on the next pass of <see cref="Send"/>.
    /// </summary>
    /// <param name="arpReply">The ARP reply.</param>
    /// <remarks>Called by the receive path, under the stack's lock.</remarks>
    internal static void UpdateARPCache(ArpReplyEthernet arpReply)
    {
        for (int e = 0; e < s_queue.Count; e++)
        {
            BufferEntry entry = s_queue[e];
            if (entry.Status == BufferEntry.EntryStatus.ArpSent)
            {
                if (entry.Packet.DestinationIP.CompareTo(arpReply.SenderIP) == 0)
                {
                    entry.Packet.DestinationMac = arpReply.SenderMac;
                    entry.Status = BufferEntry.EntryStatus.JustSend;
                }
            }
            else if (entry.Status == BufferEntry.EntryStatus.RouteArpSent)
            {
                if (entry.NextHop?.CompareTo(arpReply.SenderIP) == 0)
                {
                    entry.Packet.DestinationMac = arpReply.SenderMac;
                    entry.Status = BufferEntry.EntryStatus.JustSend;
                }
            }
        }
    }
}
