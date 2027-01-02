// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network.Protocols;
using Cosmos.Kernel.System.Network.Protocols.Arp;
using Cosmos.Kernel.System.Network.Protocols.IPv4;
using Cosmos.Kernel.System.Network.Protocols.IPv6;

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// Manages the Cosmos networking stack.
/// </summary>
public static class NetworkStack
{
    /// <summary>
    /// How long a thread that sends waits for its packet's next hop to
    /// answer ARP or Neighbor Discovery, which a host on the link does
    /// within a millisecond.
    /// </summary>
    private const int SendWaitMs = 25;

    /// <summary>
    /// Whether a pass over the outgoing queue runs. A device that hands a
    /// frame to the stack from its own send would start another one inside
    /// it. Under the stack's lock.
    /// </summary>
    private static bool s_sending;

    /// <summary>Whether <see cref="Update"/> was called from inside a pass, which is then followed by another. Under the stack's lock.</summary>
    private static bool s_sendAgain;

    /// <summary>How many calls of <see cref="Update"/> made a pass, which numbers them from 1. Under the stack's lock.</summary>
    private static long s_pumps;

    /// <summary>
    /// Maps IP (Internet Protocol) addresses to network devices.
    /// </summary>
    internal static Dictionary<Address, INetworkDevice> AddressMap { get; } = [];

    /// <summary>
    /// Maps MAC addresses to network devices.
    /// </summary>
    internal static Dictionary<uint, INetworkDevice> MACMap { get; } = [];

    /// <summary>
    /// Configures an IP address on the given network device, together with
    /// the link-local IPv6 address derived from the device's MAC address.
    /// </summary>
    /// <param name="device">The target network device.</param>
    /// <param name="ipAddress">The IP address to assign to the device.</param>
    internal static void ConfigIP(INetworkDevice device, Address ipAddress)
    {
        MacAddress mac = device.MacAddress;

        using (NetworkStackLock.Enter())
        {
            if (MACMap.Remove(mac.Hash))
            {
                RemoveAddresses(device);
            }

            // The link-local IPv6 address needs nothing from the caller: it is
            // derived from the MAC, so it comes up with the first configuration.
            AddressMap.Add(ipAddress, device);
            AddressMap[Address6.LinkLocalFor(mac)] = device;
            MACMap.Add(mac.Hash, device);
        }

        Listen(device);

        Serial.WriteString("[NetworkStack] Configured IP ");
        Serial.WriteString(ipAddress.ToString());
        Serial.WriteString(" on device ");
        Serial.WriteString(device.Name);
        Serial.WriteString("\n");
    }

    /// <summary>
    /// Configures an IP address on the given network device using IPConfig.
    /// </summary>
    /// <param name="device">The target network device.</param>
    /// <param name="config">The IP configuration to apply.</param>
    /// <remarks>
    /// Internal: a kernel configures the primary device through
    /// <see cref="IPConfig.Enable(Address, Address, Address)"/>,
    /// which is the public form of this and always was.
    /// </remarks>
    internal static void ConfigIP(INetworkDevice device, IPConfig config)
    {
        using (NetworkStackLock.Enter())
        {
            ConfigIP(device, config.Address);
            IPConfig.Set(device, config);
        }
    }

    /// <summary>
    /// Routes the frames a device receives into the stack. Configuring an
    /// address does this; the DHCP client does it ahead of any address, so
    /// the server's offer can reach it.
    /// </summary>
    /// <param name="device">The device to receive from.</param>
    internal static void Listen(INetworkDevice device)
    {
        device.OnPacketReceived = HandlePacket;
    }

    /// <summary>
    /// Forgets one device's IP configuration: its addresses, its MAC and its
    /// routing entry. Every other device keeps its own. The counterpart of
    /// <see cref="IPConfig.Enable(NetworkAdapter, Address, Address, Address)"/>.
    /// </summary>
    /// <param name="device">The device to leave unconfigured.</param>
    internal static void RemoveConfigIP(INetworkDevice device)
    {
        using (NetworkStackLock.Enter())
        {
            MACMap.Remove(device.MacAddress.Hash);
            RemoveAddresses(device);
            IPConfig.Remove(device);
        }
    }

    /// <summary>
    /// Forgets every address mapped to a device. Under the stack's lock.
    /// </summary>
    /// <param name="device">The device being reconfigured.</param>
    private static void RemoveAddresses(INetworkDevice device)
    {
        List<Address> stale = [];
        foreach (KeyValuePair<Address, INetworkDevice> pair in AddressMap)
        {
            if (pair.Value == device)
            {
                stale.Add(pair.Key);
            }
        }

        foreach (Address address in stale)
        {
            AddressMap.Remove(address);
        }
    }

    /// <summary>
    /// The link-local IPv6 address mapped to a device, or null while the
    /// device is unconfigured.
    /// </summary>
    /// <param name="device">The device to look up.</param>
    internal static Address6? LinkLocalOf(INetworkDevice device)
    {
        using (NetworkStackLock.Enter())
        {
            foreach (KeyValuePair<Address, INetworkDevice> pair in AddressMap)
            {
                if (pair.Value == device && pair.Key is Address6 address6)
                {
                    return address6;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Removes all IP configurations, clearing the stack's address and MAC
    /// maps with them. The counterpart of <see cref="IPConfig.Enable(Address, Address, Address)"/>.
    /// </summary>
    public static void RemoveAllConfigIP()
    {
        using (NetworkStackLock.Enter())
        {
            AddressMap.Clear();
            MACMap.Clear();
            IPConfig.RemoveAll();
        }
    }

    /// <summary>
    /// Updates the network stack (sends pending packets). Internal: every
    /// path that queues a packet pumps the queue itself, including
    /// <see cref="Send"/> and each protocol client. A packet whose next hop
    /// has no known MAC address stays queued, and <see cref="HandlePacket"/>
    /// sends it when the ARP reply or the neighbor advertisement comes in.
    /// <para>
    /// A thread that sends waits for that answer, up to
    /// <see cref="SendWaitMs"/>, so that it does not queue packets faster
    /// than they can leave; it does not wait for the packets another call
    /// found before it. It takes the stack's lock one pass at a time and
    /// waits without it, since the answer comes in on the kit worker, which
    /// needs the lock. A caller that holds the lock already, the receive
    /// path, never waits for an answer: it would keep it out. It does wait
    /// for a device that refused a frame, whose transmit ring empties
    /// without the kit worker.
    /// </para>
    /// </summary>
    /// <param name="waitForNextHop">False for a caller with no packet of its own to slow down for, the TCP timers.</param>
    internal static void Update(bool waitForNextHop = true)
    {
        bool mayWait = waitForNextHop && !NetworkStackLock.IsHeld;
        long deadline = Stopwatch.GetTimestamp() + (SendWaitMs * Stopwatch.Frequency / 1000);
        long pump = 0;
        bool lastPass;
        do
        {
            lastPass = Stopwatch.GetTimestamp() - deadline >= 0;
            using (NetworkStackLock.Enter())
            {
                if (s_sending)
                {
                    s_sendAgain = true;
                    return;
                }

                if (pump == 0)
                {
                    pump = ++s_pumps;
                }

                PassOutcome outcome;
                s_sending = true;
                s_sendAgain = false;
                try
                {
                    outcome = OutgoingQueue.SendPass(pump);
                }
                finally
                {
                    s_sending = false;
                }

                bool done = outcome == PassOutcome.Left || (outcome == PassOutcome.Waiting && !mayWait);
                if (done && !s_sendAgain)
                {
                    return;
                }
            }

            Thread.SpinWait(10_000);
        }
        while (!lastPass);
    }

    /// <summary>
    /// Transmits a packet through the stack's outgoing queue: the sending
    /// device is resolved from the packet's source address, the destination
    /// MAC address is resolved by ARP or by Neighbor Discovery depending on
    /// the packet's version, and the queue is pumped before returning. A
    /// packet whose next hop has not answered by then, after 25 ms, leaves
    /// when it does, and is dropped after a second without an answer.
    /// </summary>
    /// <param name="packet">A built packet, typically created through one of the
    /// packet type constructors. A transport packet passes its
    /// <c>Network</c> property here.</param>
    /// <returns>False when no configured interface matches the packet's source address; the packet is not queued in that case.</returns>
    [Experimental(Experimentals.PacketSeamDiagId)]
    public static bool Send(InternetPacket packet)
    {
        if (!packet.Enqueue())
        {
            return false;
        }

        Update();
        return true;
    }

    /// <summary>
    /// Injects a received Ethernet frame into the stack: the frame is
    /// dispatched to the ARP, IPv4 or IPv6 handler by EtherType, exactly as a
    /// frame arriving from a network device would be. This is the receive
    /// entry point registered on every configured device. The frame is
    /// handled under the stack's lock (<see cref="NetworkStackLock"/>), with
    /// interrupts on: on the kit worker, a contended lock anywhere below
    /// blocks it until the holder lets go. Packets queued for a MAC address
    /// the frame brought leave before it returns.
    /// </summary>
    /// <param name="packetData">Packet data array.</param>
    /// <param name="length">Packet length.</param>
    [Experimental(Experimentals.PacketSeamDiagId)]
    public static void HandlePacket(byte[] packetData, int length)
    {
        // No trace for a frame that is handled: the serial port takes about 90 µs a character,
        // and a line for every frame made it the bottleneck of every download.
        if (length < 14)
        {
            Serial.WriteString("[NetworkStack] Error: Invalid packet data\n");
            return;
        }

        ushort etherType = (ushort)((packetData[12] << 8) | packetData[13]);

        using (NetworkStackLock.Enter())
        {
            switch (etherType)
            {
                case 0x0806: // ARP
                    ArpPacket.ARPHandler(packetData);
                    break;
                case 0x0800: // IPv4
                    IPPacket.IPv4Handler(packetData);
                    break;
                case 0x86DD: // IPv6
                    IPv6Packet.IPv6Handler(packetData);
                    break;
                default:
                    // An EtherType the stack does not speak: dropped.
                    break;
            }

            if (!OutgoingQueue.IsEmpty)
            {
                Update();
            }
        }
    }

    /// <summary>
    /// Whether the stack may go on reading a received frame's array after
    /// <see cref="HandlePacket"/> returned. A UDP datagram and an ICMP or
    /// ICMPv6 echo reply wait in their client's queue as the packet parsed
    /// from the array, so any frame may be kept except a TCP segment's, over
    /// IPv4 or IPv6: the connection copies its bytes and its options, and the
    /// addresses parsed from it hold bytes of their own. Read from the
    /// EtherType and the protocol field. Any context.
    /// </summary>
    /// <param name="frame">The received frame, from its Ethernet header.</param>
    /// <returns>False for a TCP segment, true for any other frame.</returns>
    internal static bool MayKeepFrame(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 14)
        {
            return true;
        }

        ushort etherType = (ushort)((frame[12] << 8) | frame[13]);
        return etherType switch
        {
            // The IPv4 header's protocol field, the IPv6 header's next header.
            0x0800 => frame.Length <= 23 || frame[23] != InternetPacket.ProtocolTcp,
            0x86DD => frame.Length <= 20 || frame[20] != InternetPacket.ProtocolTcp,
            _ => true,
        };
    }
}
