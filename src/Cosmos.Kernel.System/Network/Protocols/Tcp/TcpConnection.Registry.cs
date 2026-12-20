// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The connection table: every live connection, the lookup of the one a
/// segment's four-tuple names, the delivery of a received segment to it, the
/// removal of a connection, and the dynamic ports.
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// The first port of the dynamic range <see cref="GetDynamicPort"/> hands out.
    /// </summary>
    public const ushort DynamicPortStart = 49152;

    private static ushort s_nextPort = DynamicPortStart;

    /// <summary>
    /// A list of currently active connections.
    /// </summary>
    private static List<TcpConnection> Connections { get; } = [];

    /// <summary>
    /// Gets a dynamic port (simple incrementing approach for AOT compatibility).
    /// </summary>
    /// <returns>A port no registered connection uses locally, or 0 when all <paramref name="tries"/> ports tried are in use.</returns>
    public static ushort GetDynamicPort(int tries = 10)
    {
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < tries; i++)
            {
                ushort port = s_nextPort++;
                if (s_nextPort >= 65535)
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
    /// Gets a TCP connection object that matches the specified local and remote ports and addresses.
    /// Called by the receive path, under the stack's lock.
    /// </summary>
    internal static TcpConnection? GetConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.Equals(localPort, remotePort, localIp, remoteIp))
            {
                return connection;
            }
        }

        // A listener answers for any remote end, so it is only picked once no
        // established connection matched.
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.LocalEndPoint.Port == localPort && connection.Status == Status.LISTEN)
            {
                return connection;
            }
        }

        return null;
    }

    /// <summary>
    /// Hands a received segment to the connection its four-tuple names. A
    /// SYN that opens a new connection between the ends of one in TIME_WAIT,
    /// past that one's sequence numbers, ends it and goes to the listener,
    /// and the new connection's sequence numbers start past the old one's
    /// (RFC 1122, section 4.2.2.13). Under the stack's lock.
    /// </summary>
    internal static void Deliver(TcpPacket packet)
    {
        TcpConnection? connection = GetConnection(packet.DestinationPort, packet.SourcePort, packet.DestinationIP, packet.SourceIP);
        if (connection is { Status: Status.TIME_WAIT } && packet._syn && !packet._ack
            && !SequenceBefore(packet.SequenceNumber, connection.TCB.RcvNxt))
        {
            // Past the last number the old connection sent, with the margin
            // Linux adds (tcp_timewait_state_process): a late segment of the
            // old connection then falls before the new one's window.
            uint firstSequence = connection.TCB.SndNxt + ushort.MaxValue + 2;
            if (SequenceBefore(s_sequenceCounter, firstSequence))
            {
                s_sequenceCounter = firstSequence;
            }

            connection.Status = Status.CLOSED;
            connection._timerDeadline = 0;
            RemoveConnection(connection);
            connection = GetConnection(packet.DestinationPort, packet.SourcePort, packet.DestinationIP, packet.SourceIP);
        }

        connection?.ReceiveData(packet);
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
                    conn.Dispose();
                    Connections.RemoveAt(i);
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
                    conn.Dispose();
                    Connections.RemoveAt(i);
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
