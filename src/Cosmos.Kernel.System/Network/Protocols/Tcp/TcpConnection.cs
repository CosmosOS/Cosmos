// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

/*
* PROJECT:          Cosmos OS Development
* CONTENT:          TCP Connection
* PROGRAMMERS:      Valentin Charbonnier <valentinbreiz@gmail.com>
*                   Port of Cosmos Code.
*/

using System.Net.Sockets;
using System.Security.Cryptography;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// Used to manage the TCP state machine.
/// Handle received packets according to current TCP connection Status. Also contains TCB (Transmission Control Block) information.
/// </summary>
/// <remarks>
/// See <a href="https://datatracker.ietf.org/doc/html/rfc793">RFC 793</a> for more information.
/// </remarks>
internal partial class TcpConnection : IDisposable
{
    // A plain counter, not the clock-driven initial sequence number generator
    // RFC 793 describes. It starts at a random number (DrawFirstSequence),
    // and each connection that leaves the table moves it past its own numbers
    // (RemoveAt).
    private static uint s_sequenceCounter;

    private static bool s_sequenceDrawn;

    /// <summary>
    /// String / enum correspondence (used for debugging)
    /// </summary>
    public static readonly string[] Table =
    [
        "LISTEN",
        "SYN_SENT",
        "SYN_RECEIVED",
        "ESTABLISHED",
        "FIN_WAIT1",
        "FIN_WAIT2",
        "CLOSE_WAIT",
        "CLOSING",
        "LAST_ACK",
        "TIME_WAIT",
        "CLOSED"
    ];

    /// <summary>
    /// The local end-point.
    /// </summary>
    public EndPoint LocalEndPoint { get; }

    /// <summary>
    /// The remote end-point.
    /// </summary>
    public EndPoint RemoteEndPoint { get; }

    /// <summary>
    /// The connection Transmission Control Block.
    /// </summary>
    public TransmissionControlBlock TCB { get; }

    /// <summary>
    /// The connection status.
    /// </summary>
    public Status Status { get; set; }

    /// <summary>
    /// Whether the connection has been detached from its owning socket:
    /// Close() already returned but the peer has not finished the FIN
    /// handshake yet. A detached state machine keeps processing packets in
    /// the background and is removed from <see cref="Connections"/> as soon
    /// as it reaches <see cref="Status.CLOSED"/>, which its timer brings
    /// when the peer goes silent. A handshake a listening port started that
    /// failed is detached too: no socket will own it.
    /// </summary>
    public bool Detached { get; private set; }

    /// <summary>
    /// Why the connection ended, when it failed rather than closed: the peer
    /// reset or refused it (<see cref="SocketError.ConnectionReset"/>,
    /// <see cref="SocketError.ConnectionRefused"/>), or stopped
    /// acknowledging (<see cref="SocketError.TimedOut"/>).
    /// <see cref="SocketError.Success"/> otherwise.
    /// </summary>
    public SocketError Error { get; private set; } = SocketError.Success;

    private TcpConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        LocalEndPoint = new EndPoint(localIp, localPort);
        RemoteEndPoint = new EndPoint(remoteIp, remotePort);
        TCB = new TransmissionControlBlock();
    }

    /// <summary>
    /// Creates a TCP connection object.
    /// </summary>
    /// <returns>The new <see cref="TcpConnection"/>, registered in the connection table.</returns>
    internal static TcpConnection CreateNewConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        return CreateConnection(localPort, remotePort, localIp, remoteIp);
    }

    /// <summary>
    /// Creates a connection and adds it to the table, under the stack's lock:
    /// the kit worker looks connections up in the same table, and
    /// <see cref="List{T}.Add"/> counts the new slot before it stores into it.
    /// A caller that sets the connection up further before the worker may
    /// see it (its status, its end points) holds the lock around both.
    /// </summary>
    /// <returns>The new <see cref="TcpConnection"/>, registered in the connection table.</returns>
    public static TcpConnection CreateConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        TcpConnection tcp = new(localPort, remotePort, localIp, remoteIp);
        using (NetworkStackLock.Enter())
        {
            Connections.Add(tcp);
        }

        return tcp;
    }

    /// <summary>
    /// Adds the connection of a socket that connects to the table, in
    /// SYN_SENT, its SYN not sent yet: from <paramref name="localPort"/>,
    /// or from a free port when that is 0. An open connection between the
    /// same ends keeps them, since a segment carries nothing else to tell
    /// two apart. One this end closed, in FIN_WAIT2 or TIME_WAIT, makes
    /// way, as on Linux for a bound port: no socket reads it any more.
    /// Looked up and added in one hold of the stack's lock: a new connection
    /// is in LISTEN until it has its status, and would hold the port
    /// meanwhile. Any thread.
    /// </summary>
    /// <returns>The connection, or <see langword="null"/> when no port is free or an open connection has the same ends.</returns>
    internal static TcpConnection? TryOpenActive(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        DrawFirstSequence();

        using (NetworkStackLock.Enter())
        {
            if (localPort == 0)
            {
                localPort = GetDynamicPort();
                if (localPort == 0)
                {
                    return null;
                }
            }

            TcpConnection? held = GetConnection(localPort, remotePort, localIp, remoteIp);
            if (held is { Status: Status.FIN_WAIT2 or Status.TIME_WAIT })
            {
                held.GiveWay();
            }
            else if (held is not (null or { Status: Status.LISTEN or Status.CLOSED }))
            {
                return null;
            }

            uint sequenceNumber = s_sequenceCounter++;
            TcpConnection connection = CreateConnection(localPort, remotePort, localIp, remoteIp);
            connection.TCB.SndUna = sequenceNumber;
            connection.TCB.SndNxt = sequenceNumber;
            connection.TCB.SndWnd = TcpWindowSize;
            connection.TCB.ISS = sequenceNumber;
            connection.TCB.RcvWnd = TcpWindowSize;
            connection.Status = Status.SYN_SENT;
            return connection;
        }
    }

    /// <summary>
    /// Starts the sequence counter at a random number, once, before the
    /// kernel's first connection. A kernel that restarted would otherwise
    /// open again from the same port with the same number. A peer that still
    /// holds the connection from before, if this end had sent nothing on it,
    /// answers that SYN with an acknowledgment of the same number: nothing
    /// resets the old connection, and the connect never ends. Any thread,
    /// without the stack's lock: the generator's first use seeds it, which
    /// takes a few milliseconds.
    /// </summary>
    private static void DrawFirstSequence()
    {
        if (Volatile.Read(ref s_sequenceDrawn))
        {
            return;
        }

        uint first = (uint)RandomNumberGenerator.GetInt32(int.MinValue, int.MaxValue);
        using (NetworkStackLock.Enter())
        {
            if (!s_sequenceDrawn)
            {
                s_sequenceCounter = first;
                Volatile.Write(ref s_sequenceDrawn, true);
            }
        }
    }

    /// <summary>
    /// Leaves the connection to the stack once its socket closed
    /// (<see cref="Detached"/>). One that waits in FIN_WAIT2 already gets
    /// the bound of that wait now. Under the stack's lock.
    /// </summary>
    internal void Detach()
    {
        Detached = true;
        ArmFinWait2Timer();
    }

    /// <summary>
    /// Whether <paramref name="a"/> comes before <paramref name="b"/> in the
    /// sequence space, which wraps at 2^32 (RFC 9293, section 3.4).
    /// </summary>
    private static bool SequenceBefore(uint a, uint b)
    {
        return (int)(a - b) < 0;
    }

    /// <summary>
    /// Gives the receive and send buffers back.
    /// </summary>
    public void Dispose()
    {
        // The buffers are dropped under the stack's lock: the kit worker
        // appends and acknowledges under it, and between the stores it would
        // find an empty array with the old offset and length.
        using (NetworkStackLock.Enter())
        {
            ReleaseBuffers();
        }
    }

    /// <summary>Gives the receive and send buffers back. Under the stack's lock.</summary>
    private void ReleaseBuffers()
    {
        DropHeld();
        ReturnReceiveBuffer();
        ReturnSendBuffer();
    }
}
