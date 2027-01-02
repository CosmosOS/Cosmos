// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Kernel.HAL.Devices.Network;

namespace Cosmos.Kernel.System.Network.Protocols;

/// <summary>
/// A packet in <see cref="OutgoingQueue"/>. IPv4 and IPv6 each have their
/// own, which knows how to resolve its next hop.
/// </summary>
internal abstract class OutgoingPacket
{
    /// <summary>The packet itself.</summary>
    internal abstract InternetPacket Packet { get; }

    /// <summary>The device the packet leaves by.</summary>
    internal INetworkDevice Nic { get; }

    /// <summary>
    /// For an answer to a received frame, the MAC address the frame came
    /// from: where the packet goes when its next hop is not resolved. Any
    /// host can ask for such an answer, and must not fill the queue with
    /// packets for next hops that never reply.
    /// </summary>
    internal MacAddress? ReturnMac { get; }

    /// <summary>When the packet stops waiting for its next hop, a <see cref="Stopwatch"/> timestamp.</summary>
    internal long Deadline { get; } = Stopwatch.GetTimestamp() + (OutgoingQueue.ResolutionTimeoutMs * Stopwatch.Frequency / 1000);

    /// <summary>
    /// The first call of <see cref="NetworkStack.Update"/> that found the
    /// packet waiting, the only one that waits for it; 0 before.
    /// </summary>
    internal long Pump { get; set; }

    /// <summary>Wraps a packet for the queue.</summary>
    /// <param name="nic">The device the packet leaves by.</param>
    /// <param name="returnMac">For an answer to a received frame, the MAC address the frame came from.</param>
    private protected OutgoingPacket(INetworkDevice nic, MacAddress? returnMac)
    {
        Nic = nic;
        ReturnMac = returnMac;
    }

    /// <summary>
    /// Moves the packet on: sends it once its next hop's MAC address is
    /// known, asks for the address otherwise. Under the stack's lock.
    /// </summary>
    internal abstract PassOutcome Advance();
}
