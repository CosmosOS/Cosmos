using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using Cosmos.Kernel.System.Timers;
using AddressFamily = System.Net.Sockets.AddressFamily;
using KernelEndPoint = Cosmos.Kernel.System.Network.EndPoint;
using KernelUdpClient = Cosmos.Kernel.System.Network.UdpClient;

namespace Cosmos.Kernel.Plugs.System.Net.Sockets;

[Plug(typeof(Socket))]
public static class SocketPlug
{
    // Receive timeout for the UDP socket paths. Zero: these poll once and leave
    // the waiting to the caller, which is what the counter spin they replaced
    // effectively did, without burning the cycles. ReceiveTimeout bounds the
    // TCP receive only.
    private const int UdpPollTimeoutMs = 0;

    // Linger allowed for a TCP close that has to wait for the peer's FIN.
    private const int DefaultCloseTimeoutMs = 5000;

    // How long a TCP receive or a Poll waits between two looks at the
    // connection, the slice of the kernel's other network waits
    // (TcpConnection.WaitStatus, UdpClient.Receive).
    private const int WaitSliceMs = 10;

    // Store protocol type per socket (public for cross-assembly access when patched)
    public static readonly Dictionary<int, ProtocolType> _protocolTypes = [];
    // Store TCP state machine per socket instance
    internal static readonly Dictionary<int, TcpConnection> s_tcpStateMachines = [];
    // Store UDP client per socket instance
    public static readonly Dictionary<int, KernelUdpClient> _udpClients = [];
    // Store bound endpoint per socket instance
    public static readonly Dictionary<int, IPEndPoint> _endpoints = [];
    // Store local endpoint per socket instance
    public static readonly Dictionary<int, IPEndPoint> _localEndPoints = [];
    // Store remote endpoint per socket instance
    public static readonly Dictionary<int, IPEndPoint> _remoteEndPoints = [];
    // Sockets Listen() was called on: each holds a listening connection, which
    // a completed handshake turns into the connection Accept() hands out
    internal static readonly HashSet<int> s_listeningSockets = [];
    // ReceiveTimeout and SendTimeout per socket, in milliseconds, 0 for none
    // as in .NET; a socket without an entry has none
    internal static readonly Dictionary<int, int> s_receiveTimeouts = [];
    internal static readonly Dictionary<int, int> s_sendTimeouts = [];

    // Use object memory address as unique ID (RuntimeHelpers.GetHashCode not available in bare metal)
    public static unsafe int GetId(Socket aThis) => (int)*(nint*)Unsafe.AsPointer(ref aThis);

    [PlugMember(".ctor")]
    public static void Ctor(Socket aThis, SocketType socketType, ProtocolType protocolType)
    {
        CheckSocket(aThis, socketType, protocolType);
    }

    [PlugMember(".ctor")]
    public static void Ctor(Socket aThis, AddressFamily addressFamily, SocketType socketType, ProtocolType protocolType)
    {
        CheckSocket(aThis, socketType, protocolType);
    }

    public static void CheckSocket(Socket aThis, SocketType socketType, ProtocolType protocolType)
    {
        Log.WriteString("[SocketPlug] CheckSocket called\n");
        int id = GetId(aThis);
        Log.WriteString("[SocketPlug] GetId returned: ");
        Log.WriteNumber(id);
        Log.WriteString("\n");

        if (protocolType == ProtocolType.Udp)
        {
            if (socketType != SocketType.Dgram)
            {
                Log.WriteString("[SocketPlug] UDP requires Dgram socket type.\n");
                throw new NotSupportedException("UDP requires Dgram socket type.");
            }
            _protocolTypes[id] = ProtocolType.Udp;
            Log.WriteString("[SocketPlug] Created UDP socket\n");
        }
        else if (protocolType == ProtocolType.Tcp)
        {
            if (socketType != SocketType.Stream)
            {
                Log.WriteString("[SocketPlug] TCP requires Stream socket type.\n");
                throw new NotSupportedException("TCP requires Stream socket type.");
            }
            _protocolTypes[id] = ProtocolType.Tcp;
            Log.WriteString("[SocketPlug] Created TCP socket\n");
        }
        else
        {
            Log.WriteString("[SocketPlug] Only TCP and UDP sockets supported.\n");
            throw new NotImplementedException("Only TCP and UDP sockets supported.");
        }
    }

    [PlugMember("get_Connected")]
    public static bool get_Connected(Socket aThis)
    {
        int id = GetId(aThis);
        if (_protocolTypes.TryGetValue(id, out ProtocolType proto))
        {
            if (proto == ProtocolType.Tcp)
            {
                if (s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
                {
                    return sm.Status == Status.ESTABLISHED;
                }
            }
            else if (proto == ProtocolType.Udp)
            {
                // UDP is connectionless, return true if we have a destination
                return _remoteEndPoints.ContainsKey(id);
            }
        }
        return false;
    }

    [PlugMember("get_Available")]
    public static int get_Available(Socket aThis)
    {
        int id = GetId(aThis);
        if (!_protocolTypes.TryGetValue(id, out ProtocolType proto))
        {
            return 0;
        }

        if (proto == ProtocolType.Tcp)
        {
            if (s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
            {
                return sm.DataLength;
            }
        }
        else if (proto == ProtocolType.Udp)
        {
            if (_udpClients.TryGetValue(id, out KernelUdpClient? client))
            {
                // Return approximate bytes available (count of packets in buffer)
                return client._rxBuffer.Count > 0 ? client._rxBuffer.Count : 0;
            }
        }

        return 0;
    }

    [PlugMember("get_LocalEndPoint")]
    public static global::System.Net.EndPoint? get_LocalEndPoint(Socket aThis)
    {
        int id = GetId(aThis);
        if (_localEndPoints.TryGetValue(id, out var ep))
        {
            return ep;
        }

        return null;
    }

    [PlugMember("get_RemoteEndPoint")]
    public static global::System.Net.EndPoint? get_RemoteEndPoint(Socket aThis)
    {
        int id = GetId(aThis);
        if (_remoteEndPoints.TryGetValue(id, out var ep))
        {
            return ep;
        }

        return null;
    }

    // The timeouts are .NET's SO_RCVTIMEO and SO_SNDTIMEO: 0 for none, and
    // -1 is taken for 0. ReceiveTimeout bounds a TCP receive; SendTimeout is
    // kept for reading back only, as a send waits for nothing longer than
    // the acknowledgement of each segment.
    [PlugMember("get_ReceiveTimeout")]
    public static int get_ReceiveTimeout(Socket aThis)
    {
        return s_receiveTimeouts.TryGetValue(GetId(aThis), out int timeout) ? timeout : 0;
    }

    [PlugMember("set_ReceiveTimeout")]
    public static void set_ReceiveTimeout(Socket aThis, int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
        s_receiveTimeouts[GetId(aThis)] = value == -1 ? 0 : value;
    }

    [PlugMember("get_SendTimeout")]
    public static int get_SendTimeout(Socket aThis)
    {
        return s_sendTimeouts.TryGetValue(GetId(aThis), out int timeout) ? timeout : 0;
    }

    [PlugMember("set_SendTimeout")]
    public static void set_SendTimeout(Socket aThis, int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
        s_sendTimeouts[GetId(aThis)] = value == -1 ? 0 : value;
    }

    [PlugMember]
    public static bool Poll(Socket aThis, int microSeconds, SelectMode mode)
    {
        // Waits for the socket to be ready, -1 for as long as it takes. In
        // whole milliseconds, as .NET's on Unix, which hands them to poll(2):
        // less than one is a look without waiting.
        int timeoutMs = microSeconds == -1 ? -1 : microSeconds / 1000;
        int waited = 0;
        while (!IsReady(aThis, mode))
        {
            if (timeoutMs >= 0 && waited >= timeoutMs)
            {
                return false;
            }

            int slice = timeoutMs < 0 ? WaitSliceMs : Math.Min(WaitSliceMs, timeoutMs - waited);
            TimerManager.Wait((uint)slice);
            waited += slice;
        }

        return true;
    }

    // Whether the socket is ready for mode. Throws once the socket is closed,
    // as .NET's Poll does for a disposed socket: Close forgets the socket,
    // which would never be ready again.
    private static bool IsReady(Socket socket, SelectMode mode)
    {
        int id = GetId(socket);
        if (!_protocolTypes.TryGetValue(id, out ProtocolType proto))
        {
            throw new ObjectDisposedException(nameof(Socket));
        }

        if (proto == ProtocolType.Tcp)
        {
            if (s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
            {
                return mode switch
                {
                    // A listener is readable once a connection waits to be
                    // accepted, a connected socket once a read would not
                    // block: data waits, or the peer closed its side and
                    // the read returns 0.
                    SelectMode.SelectRead => s_listeningSockets.Contains(id)
                        ? HasPendingConnection(sm)
                        : sm.DataLength > 0 || HasPeerClosed(sm),
                    SelectMode.SelectWrite => sm.Status is Status.ESTABLISHED or Status.CLOSE_WAIT,
                    _ => false,
                };
            }
        }
        else if (proto == ProtocolType.Udp)
        {
            if (_udpClients.TryGetValue(id, out KernelUdpClient? client))
            {
                return client._rxBuffer.Count > 0;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the socket holds a TCP connection that was established and
    /// that it has not closed: what .NET's Connected says, which stays true
    /// once the peer has closed its side, where <see cref="get_Connected"/>
    /// turns false. What the peer sent before closing is still to be read.
    /// </summary>
    internal static bool HoldsConnection(Socket socket)
    {
        int id = GetId(socket);
        return !s_listeningSockets.Contains(id)
            && s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm)
            && sm.Status is not (Status.LISTEN or Status.SYN_SENT or Status.SYN_RECEIVED);
    }

    // Whether a listening connection completed a handshake, which Accept()
    // hands out even if it has closed since: a listening connection only
    // reaches CLOSED through ESTABLISHED, and what the peer sent before
    // closing is still to be read.
    private static bool HasPendingConnection(TcpConnection sm) =>
        sm.Status is not (Status.LISTEN or Status.SYN_RECEIVED);

    private static bool HasPeerClosed(TcpConnection sm) =>
        sm.Status is Status.CLOSE_WAIT or Status.LAST_ACK or Status.CLOSING or Status.TIME_WAIT or Status.CLOSED;

    [PlugMember]
    public static void Bind(Socket aThis, global::System.Net.EndPoint localEP)
    {
        int id = GetId(aThis);
        var ipep = (IPEndPoint)localEP;
        _endpoints[id] = ipep;
        _localEndPoints[id] = ipep;

        if (_protocolTypes.TryGetValue(id, out var proto) && proto == ProtocolType.Udp)
        {
            // Create UDP client with the bound port
            var client = new KernelUdpClient(ipep.Port);
            _udpClients[id] = client;
            Log.WriteString("[SocketPlug] UDP socket bound to port ");
            Log.WriteNumber((ulong)ipep.Port);
            Log.WriteString("\n");
        }
    }

    [PlugMember]
    public static void Listen(Socket aThis, int backlog)
    {
        int id = GetId(aThis);
        if (_protocolTypes.TryGetValue(id, out var proto) && proto == ProtocolType.Tcp)
        {
            StartTcp(aThis);
            s_listeningSockets.Add(id);
        }
    }

    public static void StartTcp(Socket aThis)
    {
        int id = GetId(aThis);
        if (!_endpoints.TryGetValue(id, out IPEndPoint? ep))
        {
            Log.WriteString("[SocketPlug] Socket not bound\n");
            throw new InvalidOperationException("Socket not bound");
        }

        // Under the stack's lock while the connection joins the table: the
        // kit worker looks connections up in it, and must not find this one
        // before it listens.
        TcpConnection sm;
        using (NetworkStackLock.Enter())
        {
            sm = TcpConnection.CreateConnection((ushort)ep.Port, 0, Address4.Zero, Address4.Zero);
            sm.LocalEndPoint.Port = (ushort)ep.Port;
            sm.Status = Status.LISTEN;
        }

        s_tcpStateMachines[id] = sm;
    }

    [PlugMember]
    public static Socket Accept(Socket aThis)
    {
        int id = GetId(aThis);

        if (!s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
        {
            Log.WriteString("[SocketPlug] TcpListener not started, starting...\n");
            StartTcp(aThis);
            sm = s_tcpStateMachines[id];
        }

        while (!HasPendingConnection(sm))
        {
            sm.WaitStatus(Status.ESTABLISHED, 10);
        }

        // The connection goes to a new socket and the listener listens afresh
        // on a connection of its own, as accept() leaves a BSD listener: the
        // next peer can connect while this one is served.
        Socket accepted = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        int acceptedId = GetId(accepted);
        s_tcpStateMachines[acceptedId] = sm;
        _remoteEndPoints[acceptedId] = new IPEndPoint(new IPAddress(sm.RemoteEndPoint.Address.ToBytes()), sm.RemoteEndPoint.Port);
        _localEndPoints[acceptedId] = new IPEndPoint(new IPAddress(sm.LocalEndPoint.Address.ToBytes()), sm.LocalEndPoint.Port);

        StartTcp(aThis);
        return accepted;
    }

    [PlugMember]
    public static void Connect(Socket aThis, IPAddress address, int port)
    {
        int id = GetId(aThis);
        if (!_protocolTypes.TryGetValue(id, out var proto))
        {
            throw new InvalidOperationException("Socket not initialized");
        }

        if (proto == ProtocolType.Udp)
        {
            ConnectUdp(aThis, address, port);
        }
        else
        {
            ConnectTcp(aThis, address, port);
        }
    }

    public static void ConnectUdp(Socket aThis, IPAddress address, int port)
    {
        int id = GetId(aThis);

        // Create UDP client if not exists
        if (!_udpClients.TryGetValue(id, out var client))
        {
            int localPort = KernelUdpClient.GetDynamicPort();
            client = new KernelUdpClient(localPort);
            _udpClients[id] = client;
            _localEndPoints[id] = new IPEndPoint(IPAddress.Any, localPort);
        }

        // Use GetAddressBytes directly to avoid string parsing (byte.Parse can trigger resource loading)
        byte[] destBytes = address.GetAddressBytes();
        Address4 destAddr = new(destBytes[0], destBytes[1], destBytes[2], destBytes[3]);
        client.Connect(destAddr, port);

        _remoteEndPoints[id] = new IPEndPoint(address, port);
        Log.WriteString("[SocketPlug] UDP connected to ");
        Log.WriteString(destAddr.ToString());
        Log.WriteString(":");
        Log.WriteNumber((ulong)port);
        Log.WriteString("\n");
    }

    public static void ConnectTcp(Socket aThis, IPAddress address, int port)
    {
        int id = GetId(aThis);

        // Create endpoint if not bound
        _endpoints.TryAdd(id, new IPEndPoint(address, port));

        StartTcp(aThis);
        TcpConnection sm = s_tcpStateMachines[id];

        if (sm.Status == Status.ESTABLISHED)
        {
            Log.WriteString("[SocketPlug] Client must be closed before setting a new connection.\n");
            throw new Exception("Client must be closed before setting a new connection.");
        }

        // Use GetAddressBytes directly to avoid string parsing (byte.Parse can trigger resource loading)
        byte[] remoteBytes = address.GetAddressBytes();
        sm.RemoteEndPoint.Address = new Address4(remoteBytes[0], remoteBytes[1], remoteBytes[2], remoteBytes[3]);
        sm.RemoteEndPoint.Port = (ushort)port;
        sm.LocalEndPoint.Address = NetworkManager.Primary.IPConfig?.Address
            ?? throw new InvalidOperationException("No IPv4 configuration on the primary network device");
        sm.LocalEndPoint.Port = TcpConnection.GetDynamicPort();

        _remoteEndPoints[id] = new IPEndPoint(address, sm.RemoteEndPoint.Port);
        _localEndPoints[id] = new IPEndPoint(new IPAddress(sm.LocalEndPoint.Address.ToBytes()), sm.LocalEndPoint.Port);

        // Simple sequence number generation
        uint sequenceNumber = (uint)(1000 + id);

        // Fill TCB
        sm.TCB.SndUna = sequenceNumber;
        sm.TCB.SndNxt = sequenceNumber;
        sm.TCB.SndWnd = TcpConnection.TcpWindowSize;
        sm.TCB.SndUp = 0;
        sm.TCB.SndWl1 = 0;
        sm.TCB.SndWl2 = 0;
        sm.TCB.ISS = sequenceNumber;

        sm.TCB.RcvNxt = 0;
        sm.TCB.RcvWnd = TcpConnection.TcpWindowSize;
        sm.TCB.RcvUp = 0;
        sm.TCB.IRS = 0;

        // Set status BEFORE sending packet to avoid race condition
        // (SendEmptyPacket calls NetworkStack.Update which can process incoming packets)
        sm.Status = Status.SYN_SENT;
        sm.SendEmptyPacket(TcpFlags.SYN);

        // The wait is for the handshake to end, not for ESTABLISHED: a peer
        // that speaks first and closes (a banner, a short reply) sends its
        // data and its FIN right behind the handshake, and the kit worker
        // takes them to CLOSE_WAIT while this thread sleeps between looks.
        if (!sm.WaitLeaveStatus(Status.SYN_SENT, 5000))
        {
            throw new SocketException((int)SocketError.TimedOut);
        }

        if (sm.Status == Status.CLOSED)
        {
            // The peer answered the SYN with a reset.
            throw new SocketException((int)SocketError.ConnectionRefused);
        }
    }

    [PlugMember]
    public static void Connect(Socket aThis, global::System.Net.EndPoint remoteEP)
    {
        if (remoteEP is IPEndPoint ipep)
        {
            Connect(aThis, ipep.Address, ipep.Port);
        }
        else
        {
            throw new NotSupportedException("Only IPEndPoint supported");
        }
    }

    [PlugMember]
    public static int Send(Socket aThis, ReadOnlySpan<byte> buffer, SocketFlags socketFlags)
    {
        return Send(aThis, buffer.ToArray(), 0, buffer.Length, socketFlags);
    }

    [PlugMember]
    public static int Send(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags)
    {
        int id = GetId(aThis);
        if (!_protocolTypes.TryGetValue(id, out var proto))
        {
            throw new InvalidOperationException("Socket not initialized");
        }

        if (proto == ProtocolType.Udp)
        {
            return SendUdp(aThis, buffer, offset, size);
        }
        else
        {
            return SendTcp(aThis, buffer, offset, size);
        }
    }

    public static int SendUdp(Socket aThis, byte[] buffer, int offset, int size)
    {
        int id = GetId(aThis);
        if (!_udpClients.TryGetValue(id, out var client))
        {
            throw new InvalidOperationException("UDP socket not connected");
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        byte[] data = new byte[size];
        Buffer.BlockCopy(buffer, offset, data, 0, size);

        client.Send(data);
        return size;
    }

    public static int SendTcp(Socket aThis, byte[] buffer, int offset, int size)
    {
        int id = GetId(aThis);
        if (!s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
        {
            Log.WriteString("[SocketPlug] Must establish a connection before sending data.\n");
            throw new InvalidOperationException("Must establish a connection before sending data.");
        }

        if (sm.RemoteEndPoint.Address is null || sm.RemoteEndPoint.Port == 0)
        {
            Log.WriteString("[SocketPlug] Must establish a default remote host by calling Connect().\n");
            throw new InvalidOperationException("Must establish a default remote host by calling Connect() before using this Send() overload");
        }
        // In CLOSE_WAIT the peer closed its sending side only and still
        // takes what this end sends, until the socket closes.
        if (sm.Status is not (Status.ESTABLISHED or Status.CLOSE_WAIT))
        {
            Log.WriteString("[SocketPlug] Client must be connected before sending data.\n");
            throw new Exception("Client must be connected before sending data.");
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        int bytesSent = 0;

        if (size > 536)
        {
            byte[] data = new byte[size];
            buffer.AsSpan(offset, size).CopyTo(data);

            byte[][] chunks = ArraySplit(data, 536);

            for (int i = 0; i < chunks.Length; i++)
            {
                // The segment is built from the TCB and queued under the
                // stack's lock, which the receive path updates the TCB under.
                using (NetworkStackLock.Enter())
                {
                    TcpPacket packet = new(sm.LocalEndPoint.Address, sm.RemoteEndPoint.Address, sm.LocalEndPoint.Port, sm.RemoteEndPoint.Port, sm.TCB.SndNxt, sm.TCB.RcvNxt, 20, i == chunks.Length - 1 ? (byte)(TcpFlags.PSH | TcpFlags.ACK) : (byte)TcpFlags.ACK, (ushort)sm.TCB.RcvWnd, 0, chunks[i]);
                    packet.Network.Enqueue();

                    // Increment SndNxt BEFORE NetworkStack.Update() so incoming packets see the correct value
                    sm.TCB.SndNxt += (uint)chunks[i].Length;
                }

                bytesSent += chunks[i].Length;

                NetworkStack.Update();

                WaitAck(sm);
            }

            bytesSent = size;
        }
        else
        {
            byte[] data = new byte[size];
            buffer.AsSpan(offset, size).CopyTo(data);

            // Built and queued under the stack's lock, as each chunk above is.
            using (NetworkStackLock.Enter())
            {
                TcpPacket packet = new(sm.LocalEndPoint.Address, sm.RemoteEndPoint.Address, sm.LocalEndPoint.Port, sm.RemoteEndPoint.Port, sm.TCB.SndNxt, sm.TCB.RcvNxt, 20, (byte)(TcpFlags.PSH | TcpFlags.ACK), (ushort)sm.TCB.RcvWnd, 0, data);
                packet.Network.Enqueue();

                // Increment SndNxt BEFORE NetworkStack.Update() so incoming packets see the correct value
                sm.TCB.SndNxt += (uint)size;
            }

            bytesSent = size;

            NetworkStack.Update();

            // Check if connection was closed during Update (e.g., by FIN from server)
            if (sm.Status == Status.CLOSED || sm.Status == Status.TIME_WAIT)
            {
                Log.WriteString("[SocketPlug] SendTcp: connection closed during send, returning early\n");
                return bytesSent;
            }

            WaitAck(sm);
        }

        return bytesSent;
    }

    internal static void WaitAck(TcpConnection sm)
    {
        bool ackReceived = false;
        uint expectedAckNumber = sm.TCB.SndNxt;
        int timeout = 0;

        while (!ackReceived && timeout < 100_000)
        {
            if (sm.TCB.SndUna >= expectedAckNumber)
            {
                ackReceived = true;
            }
            timeout++;
        }
    }

    [PlugMember]
    public static int SendTo(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags, global::System.Net.EndPoint remoteEP)
    {
        int id = GetId(aThis);
        if (!_protocolTypes.TryGetValue(id, out var proto) || proto != ProtocolType.Udp)
        {
            throw new InvalidOperationException("SendTo only supported for UDP sockets");
        }

        if (!_udpClients.TryGetValue(id, out var client))
        {
            // Create a UDP client if not exists
            int localPort = KernelUdpClient.GetDynamicPort();
            client = new KernelUdpClient(localPort);
            _udpClients[id] = client;
            _localEndPoints[id] = new IPEndPoint(IPAddress.Any, localPort);
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        if (remoteEP is not IPEndPoint ipep)
        {
            throw new NotSupportedException("Only IPEndPoint supported");
        }

        byte[] data = new byte[size];
        Buffer.BlockCopy(buffer, offset, data, 0, size);

        // Use GetAddressBytes directly to avoid string parsing (byte.Parse can trigger resource loading)
        byte[] addrBytes = ipep.Address.GetAddressBytes();
        var destAddr = new Address4(addrBytes[0], addrBytes[1], addrBytes[2], addrBytes[3]);

        Log.WriteString("[SocketPlug] SendTo destAddr=");
        Log.WriteNumber(addrBytes[0]); Log.WriteString(".");
        Log.WriteNumber(addrBytes[1]); Log.WriteString(".");
        Log.WriteNumber(addrBytes[2]); Log.WriteString(".");
        Log.WriteNumber(addrBytes[3]); Log.WriteString(" port=");
        Log.WriteNumber(ipep.Port);
        Log.WriteString("\n");

        client.Send(data, destAddr, ipep.Port);
        NetworkStack.Update();

        return size;
    }

    [PlugMember]
    public static int Receive(Socket aThis, Span<byte> buffer, SocketFlags socketFlags)
    {
        // The bytes land in an array first and are copied back: the read
        // consumes them, so a dropped copy would lose them.
        byte[] received = new byte[buffer.Length];
        int count = Receive(aThis, received, 0, received.Length, socketFlags);
        received.AsSpan(0, count).CopyTo(buffer);
        return count;
    }

    [PlugMember]
    public static int Receive(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags)
    {
        int id = GetId(aThis);
        if (!_protocolTypes.TryGetValue(id, out var proto))
        {
            throw new InvalidOperationException("Socket not initialized");
        }

        if (proto == ProtocolType.Udp)
        {
            return ReceiveUdp(aThis, buffer, offset, size);
        }
        else
        {
            return ReceiveTcp(aThis, buffer, offset, size);
        }
    }

    public static int ReceiveUdp(Socket aThis, byte[] buffer, int offset, int size)
    {
        int id = GetId(aThis);
        if (!_udpClients.TryGetValue(id, out var client))
        {
            throw new InvalidOperationException("UDP socket not initialized");
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        KernelEndPoint ep = new(Address4.Zero, 0);
        byte[]? data = client.Receive(ref ep, UdpPollTimeoutMs);

        if (data is null)
        {
            return 0;
        }

        int bytesToCopy = Math.Min(data.Length, size);
        Buffer.BlockCopy(data, 0, buffer, offset, bytesToCopy);

        return bytesToCopy;
    }

    public static int ReceiveTcp(Socket aThis, byte[] buffer, int offset, int size)
    {
        int id = GetId(aThis);
        if (!s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
        {
            Log.WriteString("[SocketPlug] Must establish a connection before receiving data.\n");
            throw new InvalidOperationException("Must establish a connection before receiving data.");
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        // The bytes are taken through ReadData, which copies and consumes
        // them in one step under the stack's lock: the kit worker appends to
        // the same buffer under it.
        Span<byte> target = buffer.AsSpan(offset, size);
        if (size == 0)
        {
            return 0;
        }

        // Blocks as .NET's Receive does, until bytes arrive or none can any
        // more: every caller takes a zero read for the end of the stream, so
        // it never stands for "nothing yet". ReceiveTimeout bounds the wait.
        int timeout = s_receiveTimeouts.TryGetValue(id, out int receiveTimeout) ? receiveTimeout : 0;
        int waited = 0;
        while (true)
        {
            // The status is read before the bytes: the receive path appends a
            // segment's bytes before it moves the status on for the FIN that
            // came with them, so a status that says the peer closed its side
            // comes with everything it sent. A zero read here means nothing
            // arrived yet, or another reader on this socket took the bytes.
            Status status = sm.Status;
            int read = sm.ReadData(target);
            if (read > 0)
            {
                return read;
            }

            if (status is Status.LISTEN or Status.SYN_SENT or Status.SYN_RECEIVED)
            {
                throw new SocketException((int)SocketError.NotConnected);
            }

            if (status != Status.ESTABLISHED)
            {
                // The peer closed its side or reset the connection, or this
                // socket was closed meanwhile: no more bytes will come.
                return 0;
            }

            if (timeout > 0 && waited >= timeout)
            {
                throw new SocketException((int)SocketError.TimedOut);
            }

            TimerManager.Wait(WaitSliceMs);
            waited += WaitSliceMs;
        }
    }

    [PlugMember]
    public static int ReceiveFrom(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags, ref global::System.Net.EndPoint remoteEP)
    {
        int id = GetId(aThis);
        if (!_protocolTypes.TryGetValue(id, out var proto) || proto != ProtocolType.Udp)
        {
            throw new InvalidOperationException("ReceiveFrom only supported for UDP sockets");
        }

        if (!_udpClients.TryGetValue(id, out var client))
        {
            throw new InvalidOperationException("UDP socket not initialized");
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        KernelEndPoint ep = new(Address4.Zero, 0);
        byte[]? data = client.Receive(ref ep, UdpPollTimeoutMs);

        if (data is null)
        {
            return 0;
        }

        // Update the remote endpoint (use byte array to avoid endianness issues)
        remoteEP = new IPEndPoint(new IPAddress(ep.Address.ToBytes()), ep.Port);

        int bytesToCopy = Math.Min(data.Length, size);
        Buffer.BlockCopy(data, 0, buffer, offset, bytesToCopy);

        return bytesToCopy;
    }

    [PlugMember]
    public static void Close(Socket aThis)
    {
        Close(aThis, DefaultCloseTimeoutMs);
    }

    [PlugMember]
    public static void Close(Socket aThis, int timeout)
    {
        int id = GetId(aThis);

        // -1 is .NET's default (Socket.DefaultCloseTimeout, which
        // NetworkStream passes), which closes as Close() does.
        if (timeout == -1)
        {
            timeout = DefaultCloseTimeoutMs;
        }

        if (_protocolTypes.TryGetValue(id, out var proto))
        {
            if (proto == ProtocolType.Udp)
            {
                CloseUdp(aThis);
            }
            else
            {
                CloseTcp(aThis, timeout);
                s_listeningSockets.Remove(id);
            }
            _protocolTypes.Remove(id);
        }

        s_receiveTimeouts.Remove(id);
        s_sendTimeouts.Remove(id);
    }

    public static void CloseUdp(Socket aThis)
    {
        int id = GetId(aThis);
        if (_udpClients.TryGetValue(id, out var client))
        {
            client.Close();
            _udpClients.Remove(id);
        }
        _endpoints.Remove(id);
        _localEndPoints.Remove(id);
        _remoteEndPoints.Remove(id);
    }

    public static void CloseTcp(Socket aThis, int timeout)
    {
        Log.WriteString("[SocketPlug] CloseTcp: entering\n");
        int id = GetId(aThis);
        if (!s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
        {
            Log.WriteString("[SocketPlug] CloseTcp: no state machine found, returning\n");
            return;
        }

        Log.WriteString("[SocketPlug] CloseTcp: status=");
        Log.WriteNumber((ulong)sm.Status);
        Log.WriteString("\n");

        if (sm.Status == Status.CLOSED)
        {
            Log.WriteString("[SocketPlug] CloseTcp: already closed, cleaning up\n");
            TcpConnection.RemoveConnection(sm);
            s_tcpStateMachines.Remove(id);
            _endpoints.Remove(id);
            _localEndPoints.Remove(id);
            _remoteEndPoints.Remove(id);
            Log.WriteString("[SocketPlug] CloseTcp: cleanup done\n");
            return;
        }
        else if (sm.Status == Status.CLOSING)
        {
            sm.WaitStatus(Status.CLOSED, timeout);
            if (!RemoveOrDetach(sm))
            {
                // The final ACK never arrived — detach instead of blocking
                // forever; TcpConnection reaps the connection once it reaches CLOSED.
                Log.WriteString("[SocketPlug] CloseTcp: passive close pending, detaching connection\n");
            }

            s_tcpStateMachines.Remove(id);
            _endpoints.Remove(id);
            _localEndPoints.Remove(id);
            _remoteEndPoints.Remove(id);
            return;
        }

        if (sm.Status == Status.LISTEN)
        {
            TcpConnection.RemoveConnection(sm);
            s_tcpStateMachines.Remove(id);
        }
        else if (sm.Status == Status.ESTABLISHED && TryChangeStatus(sm, Status.ESTABLISHED, Status.FIN_WAIT1))
        {
            // The status moves to FIN_WAIT1 before the FIN leaves, and the
            // check and the move are one step under the stack's lock: the
            // peer's FIN, taken by the kit worker between a check and a
            // write, moves the connection to CLOSE_WAIT, which the move
            // would overwrite. When it came first, the move fails and the
            // CLOSE_WAIT branch below closes the connection.
            sm.SendEmptyPacket(TcpFlags.FIN | TcpFlags.ACK);

            // Wait for the peer to ACK our FIN. Once it is ACKed the close has
            // succeeded from the caller's point of view — the peer may hold
            // its half of the connection open for as long as it wants
            // (issue #369), so Close() must not block on or throw for the
            // peer's own FIN.
            sm.WaitLeaveStatus(Status.FIN_WAIT1, timeout);

            if (!RemoveOrDetach(sm))
            {
                // Half-close: detach the state machine so it finishes the
                // handshake in the background; TcpConnection reaps it on CLOSED.
                Log.WriteString("[SocketPlug] CloseTcp: peer FIN pending, detaching connection\n");
            }

            s_tcpStateMachines.Remove(id);
        }
        else if (sm.Status == Status.CLOSE_WAIT)
        {
            // The peer closed first (an HTTP server answering Connection:
            // close, a client done with its request): our FIN answers its,
            // and the acknowledgment of ours ends the connection. Moved to
            // LAST_ACK before the send and under the stack's lock, as the
            // active close above is. The FIN carries the ACK flag: a peer
            // drops a segment without it once the connection is
            // synchronized (RFC 9293, section 3.10.7.4), which left the
            // connection in LAST_ACK for good, receive buffer included.
            if (TryChangeStatus(sm, Status.CLOSE_WAIT, Status.LAST_ACK))
            {
                sm.SendEmptyPacket(TcpFlags.FIN | TcpFlags.ACK);
            }

            sm.WaitLeaveStatus(Status.LAST_ACK, timeout);

            if (!RemoveOrDetach(sm))
            {
                // The acknowledgment of our FIN has not come: TcpConnection
                // reaps the connection once it does.
                Log.WriteString("[SocketPlug] CloseTcp: FIN not acknowledged yet, detaching connection\n");
            }

            s_tcpStateMachines.Remove(id);
        }
        else if (sm.Status is Status.SYN_SENT or Status.SYN_RECEIVED)
        {
            // A connect that did not complete: there is nothing to close with the peer.
            TcpConnection.RemoveConnection(sm);
            s_tcpStateMachines.Remove(id);
        }
        else
        {
            // Our FIN is out already: FIN_WAIT1, FIN_WAIT2, TIME_WAIT, or
            // LAST_ACK from another close of the same socket. The connection
            // finishes on its own and TcpConnection reaps it once CLOSED.
            RemoveOrDetach(sm);
            s_tcpStateMachines.Remove(id);
        }

        _endpoints.Remove(id);
        _localEndPoints.Remove(id);
        _remoteEndPoints.Remove(id);
    }

    // Moves the connection to status unless the kit worker moved it away from
    // expected first. One step under the stack's lock: the worker changes the
    // status from segments, under the same lock, and could otherwise do so
    // between the check and the write.
    private static bool TryChangeStatus(TcpConnection sm, Status expected, Status status)
    {
        using (NetworkStackLock.Enter())
        {
            bool changed = sm.Status == expected;
            if (changed)
            {
                sm.Status = status;
            }

            return changed;
        }
    }

    // Removes a closed connection, or detaches one still closing for TcpConnection to
    // reap once it reaches CLOSED; true when it was removed. One step under the
    // stack's lock: TcpConnection reaps only a detached connection, so a CLOSED the kit
    // worker reached between the check and the flag would leave the connection
    // in the table for good.
    private static bool RemoveOrDetach(TcpConnection sm)
    {
        using (NetworkStackLock.Enter())
        {
            bool closed = sm.Status == Status.CLOSED;
            if (closed)
            {
                TcpConnection.RemoveConnection(sm);
            }
            else
            {
                sm.Detached = true;
            }

            return closed;
        }
    }

    [PlugMember]
    public static void Dispose(Socket aThis)
    {
        Close(aThis, DefaultCloseTimeoutMs);
    }

    /// <summary>
    /// The BCL finalizer calls this with <paramref name="disposing"/> false, and
    /// the BCL body then lingers on the native handle: shutdown, socket options,
    /// pending-byte checks, every one a libSystem.Native import the kernel does
    /// not carry. The kernel-side state is released by <see cref="Dispose(Socket)"/>
    /// and <see cref="Close(Socket)"/>, so a finalizer pass has nothing to do.
    /// </summary>
    [PlugMember]
    public static void Dispose(Socket aThis, bool disposing)
    {
        if (disposing)
        {
            Close(aThis, DefaultCloseTimeoutMs);
        }
    }

    /// <summary>
    /// Splits an array into chunks of the specified size.
    /// </summary>
    public static byte[][] ArraySplit(byte[] data, int chunkSize)
    {
        int numChunks = (data.Length + chunkSize - 1) / chunkSize;
        byte[][] result = new byte[numChunks][];

        for (int i = 0; i < numChunks; i++)
        {
            int start = i * chunkSize;
            int length = Math.Min(chunkSize, data.Length - start);
            result[i] = new byte[length];
            Buffer.BlockCopy(data, start, result[i], 0, length);
        }

        return result;
    }

    // Every Send and Receive shape takes (buffer, offset, size); the BCL
    // throws ArgumentOutOfRangeException for a range outside the buffer.
    private static void ThrowIfRangeInvalid(byte[] buffer, int offset, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, buffer.Length - offset, nameof(size));
    }
}
