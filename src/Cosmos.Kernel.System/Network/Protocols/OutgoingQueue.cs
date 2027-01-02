// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Kernel.Core.IO;

namespace Cosmos.Kernel.System.Network.Protocols;

/// <summary>
/// The packets on their way out, IPv4 and IPv6, oldest first. One whose next
/// hop has no known MAC address waits here for ARP or Neighbor Discovery.
/// <see cref="NetworkStack.Update"/> makes the passes that send them, each
/// under the stack's lock, as every member here.
/// </summary>
internal static class OutgoingQueue
{
    /// <summary>
    /// How long a packet waits for its next hop's MAC address: the time a
    /// neighbor has to answer one solicitation (RFC 4861, section 10,
    /// RETRANS_TIMER).
    /// </summary>
    internal const int ResolutionTimeoutMs = 1000;

    /// <summary>
    /// The most packets that wait for a next hop; past it the oldest one is
    /// dropped (RFC 4861, section 7.2.2). One count for all the next hops,
    /// since every received frame makes a pass over them.
    /// </summary>
    private const int MaximumWaitingPackets = 64;

    /// <summary>
    /// How long a device may refuse one frame after the other, as a full
    /// transmit ring or a withdrawn device does, before the frames it refuses
    /// are dropped. Shorter than a call of <see cref="NetworkStack.Update"/>
    /// lasts, so that none returns with such a frame in front of the others.
    /// </summary>
    private const int RefusalTimeoutMs = 20;

    /// <summary>
    /// The queue. Initialized eagerly to avoid issues with interrupt context.
    /// </summary>
    private static readonly List<OutgoingPacket> s_queue = [];

    /// <summary>
    /// When a device began to refuse the frames it is handed, a
    /// <see cref="Stopwatch"/> timestamp; 0 once one took a frame or no
    /// refused frame is left.
    /// </summary>
    private static long s_refusedSince;

    /// <summary>Whether no packet is queued.</summary>
    internal static bool IsEmpty => s_queue.Count == 0;

    /// <summary>Queues a packet behind the others.</summary>
    internal static void Add(OutgoingPacket packet)
    {
        s_queue.Add(packet);
    }

    /// <summary>
    /// One pass over the queue, oldest packet first, so the segments of a
    /// burst leave in the order they were queued: sends every packet whose
    /// next hop resolved and asks for the address of the others. A frame the
    /// device refuses (its transmit ring is full) stays queued and ends the
    /// pass, so nothing queued behind it overtakes it; the next pass hands it
    /// to the device again, until <see cref="RefusalTimeoutMs"/>. A packet
    /// whose next hop does not answer in time is dropped alone, and so are
    /// the oldest ones past <see cref="MaximumWaitingPackets"/>.
    /// </summary>
    /// <param name="pump">The number of the call of <see cref="NetworkStack.Update"/> that makes the pass.</param>
    /// <returns><see cref="PassOutcome.Refused"/> when a device refused a frame, <see cref="PassOutcome.Waiting"/> while a packet this call found first waits for its next hop, <see cref="PassOutcome.Left"/> otherwise.</returns>
    internal static PassOutcome SendPass(long pump)
    {
        long now = Stopwatch.GetTimestamp();
        PassOutcome result = PassOutcome.Left;
        bool gaveUp = false;
        int i = 0;
        while (i < s_queue.Count)
        {
            OutgoingPacket packet = s_queue[i];
            bool expired = now - packet.Deadline >= 0;
            PassOutcome outcome = expired ? PassOutcome.Waiting : packet.Advance();
            if (outcome == PassOutcome.Left)
            {
                s_refusedSince = 0;
            }
            else if (outcome == PassOutcome.Refused)
            {
                if (s_refusedSince == 0)
                {
                    s_refusedSince = now;
                }

                if (now - s_refusedSince < RefusalTimeoutMs * Stopwatch.Frequency / 1000)
                {
                    return PassOutcome.Refused;
                }
            }

            if (outcome == PassOutcome.Waiting && !expired)
            {
                if (packet.Pump == 0)
                {
                    packet.Pump = pump;
                }

                if (packet.Pump == pump)
                {
                    result = PassOutcome.Waiting;
                }

                i++;
                continue;
            }

            gaveUp |= outcome != PassOutcome.Left;
            RemoveAt(i);
        }

        // Every packet still queued waits for its next hop, none for a device.
        s_refusedSince = 0;
        while (s_queue.Count > MaximumWaitingPackets)
        {
            RemoveAt(0);
        }

        if (gaveUp)
        {
            Serial.WriteString("[OutgoingQueue] Packets dropped: their next hop did not answer, or the device kept refusing frames\n");
        }

        return result;
    }

    /// <summary>Takes a packet out of the queue and hands back the frame a connection's segment was lent.</summary>
    private static void RemoveAt(int index)
    {
        s_queue[index].Packet.ReleaseFrame();
        s_queue.RemoveAt(index);
    }
}
