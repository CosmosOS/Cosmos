// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The connection table: every live connection, the lookup of the one a
/// segment's four-tuple names, the delivery of a received segment to it or
/// the reset that answers one nothing takes, the removal of a connection, and
/// the dynamic ports.
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// The first port of the dynamic range <see cref="GetDynamicPort"/> hands out.
    /// </summary>
    public const ushort DynamicPortStart = 49152;

    /// <summary>Where the dynamic range ends: the first port past the ones handed out.</summary>
    private const ushort DynamicPortEnd = 65535;

    /// <summary>
    /// How far past the last number of a connection that left the table the
    /// next one starts. Past the window its peer held for it: a SYN within
    /// that window gets a reset from some stacks. A window ends within
    /// 64 KiB, since this end announces no scaling, but QEMU's user network
    /// tests a SYN against its whole receive buffer, 128 KiB rounded up to
    /// the next segment.
    /// </summary>
    private const uint SequenceMargin = 256 * 1024;

    private static ushort s_nextPort = DynamicPortStart;

    /// <summary>
    /// A list of currently active connections.
    /// </summary>
    private static List<TcpConnection> Connections { get; } = [];

    /// <summary>
    /// Gets a port of the dynamic range that no connection in the table uses
    /// locally, the first past the last one given. A socket bound to its
    /// port that does not listen yet is not in the table: the port is given
    /// again only once the rest of the range was.
    /// </summary>
    /// <returns>The port, or 0 when every port of the range is taken.</returns>
    public static ushort GetDynamicPort()
    {
        using (NetworkStackLock.Enter())
        {
            for (int i = DynamicPortStart; i < DynamicPortEnd; i++)
            {
                ushort port = s_nextPort++;
                if (s_nextPort >= DynamicPortEnd)
                {
                    s_nextPort = DynamicPortStart;
                }

                if (!IsLocalPortInUse(port))
                {
                    return port;
                }
            }

            return 0;
        }
    }

    /// <summary>
    /// Whether a connection in the table uses <paramref name="port"/> locally.
    /// Under the stack's lock: the kit worker removes closed connections from
    /// the table, which would skip an entry or break an enumerator mid-scan.
    /// </summary>
    private static bool IsLocalPortInUse(ushort port)
    {
        for (int i = 0; i < Connections.Count; i++)
        {
            if (Connections[i].LocalEndPoint.Port == port)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the connection between the specified local and remote ports and
    /// addresses, or the port's listener when there is none. One in CLOSED,
    /// which its socket still holds, comes second to a live one: a peer may
    /// open a new connection between the same ends before that socket closes.
    /// Called by the receive path, under the stack's lock.
    /// </summary>
    internal static TcpConnection? GetConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        TcpConnection? closed = null;
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.Equals(localPort, remotePort, localIp, remoteIp))
            {
                if (connection.Status != Status.CLOSED)
                {
                    return connection;
                }

                closed ??= connection;
            }
        }

        // A listener answers for any remote end, so it is only picked once no
        // connection between the two ends matched.
        return closed ?? GetListener(localIp, localPort);
    }

    /// <summary>
    /// Gets the connection in LISTEN on a local port: when several are, the
    /// one whose address is the closest to <paramref name="localIp"/>. Under
    /// the stack's lock.
    /// </summary>
    private static TcpConnection? GetListener(Address localIp, ushort localPort)
    {
        TcpConnection? closest = null;
        int best = -1;
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.LocalEndPoint.Port == localPort && connection.Status == Status.LISTEN)
            {
                int closeness = LocalBinding.Closeness(connection.LocalEndPoint.Address, localIp);
                if (closeness > best)
                {
                    best = closeness;
                    closest = connection;
                }
            }
        }

        return closest;
    }

    /// <summary>
    /// Whether a connection in LISTEN holds a port at an address that
    /// conflicts with <paramref name="localIp"/>. The connections a listener
    /// accepted do not count, in TIME_WAIT or not: a server that stopped
    /// starts again beside them, as .NET's does (SO_REUSEADDR). Any thread.
    /// </summary>
    internal static bool IsListening(Address localIp, ushort localPort)
    {
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < Connections.Count; i++)
            {
                TcpConnection connection = Connections[i];
                if (connection.LocalEndPoint.Port == localPort && connection.Status == Status.LISTEN
                    && LocalBinding.Conflicts(connection.LocalEndPoint.Address, localIp))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Hands a received segment to the connection its four-tuple names. A
    /// SYN that opens a new connection between the ends of one in TIME_WAIT,
    /// past that one's sequence numbers, ends it and goes to the listener,
    /// and the new connection's sequence numbers start past the old one's
    /// (RFC 1122, section 4.2.2.13). A segment that no connection and no
    /// listener takes gets a reset (<see cref="SendReset"/>). Under the
    /// stack's lock.
    /// </summary>
    internal static void Deliver(TcpPacket packet)
    {
        // The IP handlers also hand over what was sent to a broadcast address
        // or to a solicited-node group. A segment sent to more than one host,
        // or from an address that is not one host's, is dropped without an
        // answer, on a port that listens too (RFC 9293, section 3.9.2.3).
        if (!NetworkStack.AddressMap.ContainsKey(packet.DestinationIP) || !IsHostAddress(packet.SourceIP))
        {
            return;
        }

        TcpConnection? connection = GetConnection(packet.DestinationPort, packet.SourcePort, packet.DestinationIP, packet.SourceIP);
        if (connection is { Status: Status.TIME_WAIT } && packet._syn && !packet._ack
            && !SequenceBefore(packet.SequenceNumber, connection.TCB.RcvNxt))
        {
            connection.GiveWay();
            connection = GetConnection(packet.DestinationPort, packet.SourcePort, packet.DestinationIP, packet.SourceIP);
        }

        if (connection is { Status: Status.CLOSED })
        {
            // The connection ended, and its socket holds it for what it
            // received before. The peer has none any more: its segment is
            // the listener's, if the port has one, a SYN that opens a new
            // connection between the same ends included.
            connection = GetListener(packet.DestinationIP, packet.DestinationPort);
        }

        if (connection is null)
        {
            SendReset(packet);
            return;
        }

        connection.ReceiveData(packet);
    }

    /// <summary>
    /// Ends a connection this end closed before its wait is over, in
    /// FIN_WAIT2 or TIME_WAIT, for a new one between the same ends. Under the
    /// stack's lock.
    /// </summary>
    private void GiveWay()
    {
        Status = Status.CLOSED;
        _timerDeadline = 0;
        RemoveConnection(this);
    }

    /// <summary>
    /// Takes the connection at <paramref name="index"/> out of the table. The
    /// next one this end opens or accepts starts past the last number this
    /// one sent, by <see cref="SequenceMargin"/>: a late segment of this one
    /// then falls before the new one's window, and a peer that closed first,
    /// and keeps this one in TIME_WAIT, takes a SYN between the same ends
    /// only past its numbers (RFC 1122, section 4.2.2.13). Under the stack's
    /// lock.
    /// </summary>
    private static void RemoveAt(int index)
    {
        TcpConnection connection = Connections[index];
        uint firstSequence = connection.TCB.SndNxt + SequenceMargin;
        bool sent = connection.TCB.SndNxt != connection.TCB.ISS;
        if (sent && SequenceBefore(s_sequenceCounter, firstSequence))
        {
            s_sequenceCounter = firstSequence;
        }

        connection.Dispose();
        Connections.RemoveAt(index);
    }

    /// <summary>
    /// Whether an address can be the one of a single host: not the
    /// unspecified address, a multicast group or the limited broadcast
    /// address.
    /// </summary>
    private static bool IsHostAddress(Address address)
    {
        return address switch
        {
            Address4 address4 => !address4.IsZero && !address4.IsBroadcastAddress && !address4.IsMulticast,
            Address6 address6 => !address6.IsZero && !address6.IsMulticast,
            _ => false,
        };
    }

    /// <summary>
    /// Removes a TCP connection object that matches the specified local and remote ports and addresses.
    /// </summary>
    /// <returns>True when a connection was removed, false when none matched.</returns>
    public static bool RemoveConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        // Locked from the search to the removal, for the same reason as the
        // overload below.
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < Connections.Count; i++)
            {
                TcpConnection conn = Connections[i];
                if (conn.Equals(localPort, remotePort, localIp, remoteIp))
                {
                    RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Removes a TCP connection object by reference.
    /// </summary>
    /// <returns>True when the connection was removed, false when it was not registered.</returns>
    public static bool RemoveConnection(TcpConnection connection)
    {
        // Locked from the search to the removal: the kit worker reaps closed
        // connections from the same table, and an index found before it
        // removed an earlier entry would take out the next connection
        // instead.
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < Connections.Count; i++)
            {
                TcpConnection conn = Connections[i];
                if (ReferenceEquals(conn, connection))
                {
                    RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    internal bool Equals(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        return LocalEndPoint.Port.Equals(localPort) && RemoteEndPoint.Port.Equals(remotePort) &&
               LocalEndPoint.Address.Equals(localIp) && RemoteEndPoint.Address.Equals(remoteIp);
    }
}
