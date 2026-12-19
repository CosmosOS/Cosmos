// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.HAL.Devices.Network;

namespace Cosmos.Kernel.System.Network.Protocols.IPv6;

/// <summary>
/// The outgoing IPv6 queue: a packet to a multicast group leaves at once, a
/// packet to a unicast neighbor waits for Neighbor Discovery to resolve its
/// MAC address, one solicitation per packet.
/// </summary>
internal static class IPv6OutgoingBuffer
{
    private sealed class Entry
    {
        internal INetworkDevice Nic { get; }

        internal IPv6Packet Packet { get; }

        internal bool SolicitationSent { get; set; }

        internal Entry(INetworkDevice nic, IPv6Packet packet)
        {
            Nic = nic;
            Packet = packet;
        }
    }

    /// <summary>Spins of the send loop before the queue is abandoned.</summary>
    private const int MaxIterations = 10_000;

    /// <summary>
    /// The queue. Initialized eagerly, as the IPv4 queue is, so no class
    /// constructor runs from interrupt context.
    /// </summary>
    private static readonly List<Entry> s_queue = [];

    /// <summary>
    /// Queues a packet, resolving the sending device from the packet's source
    /// address. A packet it refuses never enters the queue, so it hands back
    /// here the frame a connection's segment was lent.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <returns>False when no configured interface carries the packet's source address.</returns>
    internal static bool AddPacket(IPv6Packet packet)
    {
        using (NetworkStackLock.Enter())
        {
            if (!NetworkStack.AddressMap.TryGetValue(packet.SourceIP, out INetworkDevice? device))
            {
                packet.ReleaseFrame();
                return false;
            }

            packet.SourceMac = device.MacAddress;
            s_queue.Add(new Entry(device, packet));
            return true;
        }
    }

    /// <summary>
    /// Sends what the queue holds, soliciting the neighbors it has no MAC
    /// address for and spinning until every packet left or the iteration
    /// cap is reached. Each pass runs under the stack's lock; the wait
    /// between two passes does not, since the advertisements a pass asked
    /// for come in on the kit worker, which needs the lock to deliver them.
    /// A caller that holds the lock already (the receive path, which answers
    /// a segment) keeps it through the wait: a frame the device refused
    /// still leaves as soon as the device sent the one before it, which both
    /// drivers see without the kit worker, but an advertisement does not
    /// come in meanwhile. Past the cap it drops what is still queued and
    /// hands back the frames lent to its segments.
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
                    Serial.WriteString("[IPv6] Queue abandoned: no neighbor advertisement, or the device kept refusing frames\n");
                    foreach (Entry entry in s_queue)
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

            // Spin to let the receive path take the neighbor advertisements,
            // and the device send what its transmit ring holds.
            Thread.SpinWait(10_000);
        }
    }

    /// <summary>
    /// One pass over the queue, oldest packet first, so the segments of a
    /// burst leave in the order they were queued: sends every packet whose
    /// neighbor resolved and solicits the others once. A frame the device
    /// refuses (its transmit ring is full) stays queued and ends the pass,
    /// so nothing queued behind it overtakes it; the next pass hands it to
    /// the device again. A packet the device took hands back the frame a
    /// connection's segment was lent. Under the stack's lock.
    /// </summary>
    private static void SendPass()
    {
        int e = 0;
        while (e < s_queue.Count)
        {
            Entry entry = s_queue[e];
            IPv6Packet packet = entry.Packet;

            MacAddress? neighborMac = packet.DestinationIP.IsMulticast ? null : NeighborCache.Resolve(packet.DestinationIP);
            if (packet.DestinationIP.IsMulticast || neighborMac is not null)
            {
                if (neighborMac is not null)
                {
                    packet.DestinationMac = neighborMac;
                }

                if (!entry.Nic.Send(packet.RawData, packet.RawData.Length))
                {
                    return;
                }

                packet.ReleaseFrame();
                s_queue.RemoveAt(e);
                continue;
            }

            if (!entry.SolicitationSent)
            {
                Serial.WriteString("[IPv6] Sending neighbor solicitation for ");
                Serial.WriteString(packet.DestinationIP.ToString());
                Serial.WriteString("\n");

                // A solicitation the device refuses is sent again on the next pass.
                NeighborSolicitation solicitation = new(packet.SourceIP, packet.DestinationIP, entry.Nic.MacAddress);
                entry.SolicitationSent = entry.Nic.Send(solicitation.RawData, solicitation.RawData.Length);
            }

            e++;
        }
    }
}
