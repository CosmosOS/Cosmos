// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The listening side: the connections a port's SYNs opened, held up to the
/// backlog until a socket accepts them, the passive open that answers a SYN,
/// and the end of a handshake that failed or of the listener itself.
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// The most connections a listening port holds for a socket to accept:
    /// handshakes in progress and connections no socket accepted yet, each
    /// keeping what its peer sent. A listen's backlog is cut to it; .NET's
    /// <c>TcpListener.Start()</c> and <c>Socket.Listen()</c> ask for
    /// <see cref="int.MaxValue"/>, which Linux cuts to somaxconn (4096).
    /// </summary>
    private const int MaximumBacklog = 64;

    /// <summary>
    /// The listening connection whose port a peer's SYN opened this one on,
    /// until a socket accepts it or its handshake fails. Under the stack's
    /// lock.
    /// </summary>
    private TcpConnection? _listener;

    /// <summary>
    /// On a listening connection, the connections the port's SYNs opened
    /// that no socket accepted yet, in the order the SYNs came: handshakes
    /// in progress, and connections <see cref="TryAccept"/> hands out.
    /// Created by the first SYN. Under the stack's lock.
    /// </summary>
    private List<TcpConnection>? _children;

    /// <summary>
    /// On a listening connection, how many connections
    /// <see cref="_children"/> holds at most.
    /// </summary>
    private int _backlog = MaximumBacklog;

    /// <summary>
    /// Adds a connection in LISTEN on a port to the table, unless another
    /// one listens there (<see cref="IsListening"/>): looked up and added in
    /// one hold of the stack's lock, so that one of two threads gets the
    /// port. Any thread.
    /// </summary>
    /// <returns>The listening connection, or <see langword="null"/> when the port is taken.</returns>
    internal static TcpConnection? TryOpenListener(Address localIp, ushort localPort, int backlog)
    {
        DrawFirstSequence();

        using (NetworkStackLock.Enter())
        {
            if (IsListening(localIp, localPort))
            {
                return null;
            }

            TcpConnection listener = CreateConnection(localPort, 0, localIp, Address4.Zero);
            listener.Listen(backlog);
            return listener;
        }
    }

    /// <summary>
    /// Puts the connection in LISTEN on its local port. The port holds up to
    /// <paramref name="backlog"/> connections for <see cref="TryAccept"/>,
    /// handshakes in progress included, cut to 1 to
    /// <see cref="MaximumBacklog"/>. Any thread.
    /// </summary>
    internal void Listen(int backlog)
    {
        using (NetworkStackLock.Enter())
        {
            _backlog = Math.Clamp(backlog, 1, MaximumBacklog);
            Status = Status.LISTEN;
        }
    }

    /// <summary>
    /// Whether a connection whose handshake completed waits on this
    /// listening connection for a socket to accept it. Any thread.
    /// </summary>
    internal bool HasPendingAccept
    {
        get
        {
            using (NetworkStackLock.Enter())
            {
                return FindAcceptable() >= 0;
            }
        }
    }

    /// <summary>
    /// Takes the oldest connection whose handshake completed off this
    /// listening connection, for a socket to own. One the peer closed or
    /// reset since is taken too: what it sent before is still to be read.
    /// Any thread.
    /// </summary>
    /// <returns>The connection, or <see langword="null"/> when none waits.</returns>
    internal TcpConnection? TryAccept()
    {
        using (NetworkStackLock.Enter())
        {
            int index = FindAcceptable();
            if (_children is null || index < 0)
            {
                return null;
            }

            TcpConnection connection = _children[index];
            _children.RemoveAt(index);
            connection._listener = null;
            return connection;
        }
    }

    /// <summary>
    /// The index in <see cref="_children"/> of the oldest connection past its
    /// handshake, -1 when none is. Under the stack's lock.
    /// </summary>
    private int FindAcceptable()
    {
        if (_children is null)
        {
            return -1;
        }

        for (int i = 0; i < _children.Count; i++)
        {
            if (_children[i].Status != Status.SYN_RECEIVED)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Ends a listening connection. The connections it holds that no socket
    /// accepted get a reset and leave the table, as Linux resets them when
    /// the listening socket closes, and a thread waiting to accept on it
    /// finds it CLOSED. Any thread.
    /// </summary>
    internal void CloseListener()
    {
        using (NetworkStackLock.Enter())
        {
            Status = Status.CLOSED;
            if (_children is not null)
            {
                for (int i = 0; i < _children.Count; i++)
                {
                    TcpConnection connection = _children[i];
                    connection._listener = null;
                    connection.TransmitControl(TcpFlags.RST, connection.TCB.SndNxt);
                    connection.Status = Status.CLOSED;
                    RemoveConnection(connection);
                }

                _children.Clear();
            }

            RemoveConnection(this);
            SignalChanged();
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// Opens the connection a peer's SYN asked a listening port for: takes
    /// the peer's sequence numbers, window and segment size, and answers with
    /// a SYN|ACK, sent again until the peer acknowledges it. The answer goes
    /// back to the MAC address the SYN came from when the stack has not
    /// resolved the peer. Under the stack's lock.
    /// </summary>
    private void OpenPassive(TcpPacket packet)
    {
        uint sequenceNumber = s_sequenceCounter++;

        TCB.SndUna = sequenceNumber;
        TCB.SndNxt = sequenceNumber;
        TCB.SndWnd = packet.WindowSize;
        TCB.SndUp = 0;
        TCB.SndWl1 = packet.SequenceNumber;
        TCB.SndWl2 = 0;
        TCB.ISS = sequenceNumber;

        TCB.RcvNxt = packet.SequenceNumber + 1;
        TCB.RcvWnd = TcpWindowSize;
        TCB.RcvUp = 0;
        TCB.IRS = packet.SequenceNumber;
        _receiveEdge = TCB.RcvNxt + TCB.RcvWnd;

        TakePeerSegmentSize(packet);
        Status = Status.SYN_RECEIVED;

        SendEmptyPacket(TcpFlags.SYN | TcpFlags.ACK, packet.Network.SourceMac);
    }

    /// <summary>
    /// Drops a connection a listening port's SYN opened, whose handshake the
    /// peer reset or never completed. The port's listener goes on listening,
    /// which is what RFC 9293 (section 3.10.7.4) asks of a connection a
    /// passive open started. This one leaves the listener's connections,
    /// and the path that ended it takes it out of the table, as it does a
    /// detached connection. Under the stack's lock.
    /// </summary>
    private void DropHandshake()
    {
        _listener?._children?.Remove(this);
        _listener = null;
        _timerDeadline = 0;
        Detached = true;
        Status = Status.CLOSED;
    }
}
