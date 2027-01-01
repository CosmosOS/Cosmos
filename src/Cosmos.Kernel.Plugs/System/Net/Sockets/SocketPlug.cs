using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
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

    // The longest a wait sleeps between two looks at the socket. A TCP wait
    // ends on the segment, the timer or the close that changes the
    // connection, and looks again after a slice when none comes; a UDP Poll
    // looks again every slice.
    private const int WaitSliceMs = 10;

    // Store protocol type per socket, from its constructor to its close: a
    // socket without an entry is closed
    internal static readonly PlugTable<ProtocolType> s_protocolTypes = new();
    // Store address family per socket, over the same time. In a table, not in
    // .NET's own field: the members without a plug that read the field, Ttl
    // and DontFragment among them, throw while it is empty. Past that they
    // read the native handle, which a socket does not have here: a fault that
    // halts the kernel.
    internal static readonly PlugTable<AddressFamily> s_addressFamilies = new();
    // Store TCP state machine per socket instance
    internal static readonly PlugTable<TcpConnection> s_tcpStateMachines = new();
    // Store UDP client per socket instance
    internal static readonly PlugTable<KernelUdpClient> s_udpClients = new();
    // Store bound endpoint per socket instance
    internal static readonly PlugTable<IPEndPoint> s_endpoints = new();
    // Store local endpoint per socket instance
    internal static readonly PlugTable<IPEndPoint> s_localEndPoints = new();
    // Store remote endpoint per socket instance
    internal static readonly PlugTable<IPEndPoint> s_remoteEndPoints = new();
    // ReceiveTimeout and SendTimeout per socket, in milliseconds, 0 for none
    // as in .NET; a socket without an entry has none
    internal static readonly PlugTable<int> s_receiveTimeouts = new();
    internal static readonly PlugTable<int> s_sendTimeouts = new();

    // Use object memory address as unique ID (RuntimeHelpers.GetHashCode not available in bare metal)
    public static unsafe int GetId(Socket aThis) => (int)*(nint*)Unsafe.AsPointer(ref aThis);

    [PlugMember(".ctor")]
    public static void Ctor(Socket aThis, SocketType socketType, ProtocolType protocolType)
    {
        // The family .NET picks where the system has no IPv6.
        CheckSocket(aThis, AddressFamily.InterNetwork, socketType, protocolType);
    }

    [PlugMember(".ctor")]
    public static void Ctor(Socket aThis, AddressFamily addressFamily, SocketType socketType, ProtocolType protocolType)
    {
        CheckSocket(aThis, addressFamily, socketType, protocolType);
    }

    public static void CheckSocket(Socket aThis, AddressFamily addressFamily, SocketType socketType, ProtocolType protocolType)
    {
        int id = GetId(aThis);

        // An entry here is the one of a socket nobody closed, whose address
        // the collector gave to this one. What it held is closed first, as
        // .NET's finalizer closes it: this socket would start with that
        // connection, and its Connect would be refused.
        if (s_protocolTypes.ContainsKey(id))
        {
            Close(aThis, 0);
        }

        if (protocolType == ProtocolType.Udp)
        {
            if (socketType != SocketType.Dgram)
            {
                Log.WriteString("[SocketPlug] UDP requires Dgram socket type.\n");
                throw new NotSupportedException("UDP requires Dgram socket type.");
            }
            s_protocolTypes[id] = ProtocolType.Udp;
        }
        else if (protocolType == ProtocolType.Tcp)
        {
            if (socketType != SocketType.Stream)
            {
                Log.WriteString("[SocketPlug] TCP requires Stream socket type.\n");
                throw new NotSupportedException("TCP requires Stream socket type.");
            }
            s_protocolTypes[id] = ProtocolType.Tcp;
        }
        else
        {
            Log.WriteString("[SocketPlug] Only TCP and UDP sockets supported.\n");
            throw new NotImplementedException("Only TCP and UDP sockets supported.");
        }

        s_addressFamilies[id] = addressFamily;
    }

    /// <summary>
    /// The protocol of <paramref name="socket"/>, which only a socket not
    /// closed yet has. Every plugged member but Connected and Close checks
    /// it before anything else, where .NET's calls its ThrowIfDisposed.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The socket is closed, or another thread is closing it.</exception>
    private static ProtocolType GetProtocol(Socket socket)
    {
        bool open = s_protocolTypes.TryGetValue(GetId(socket), out ProtocolType protocol);
        ObjectDisposedException.ThrowIf(!open, socket);
        return protocol;
    }

    private static void ThrowIfDisposed(Socket socket)
    {
        GetProtocol(socket);
    }

    // What the socket was constructed with. Once it is closed these throw,
    // where .NET's still answer: the tables forget a closed socket.
    [PlugMember("get_AddressFamily")]
    public static AddressFamily get_AddressFamily(Socket aThis)
    {
        bool open = s_addressFamilies.TryGetValue(GetId(aThis), out AddressFamily addressFamily);
        ObjectDisposedException.ThrowIf(!open, aThis);
        return addressFamily;
    }

    [PlugMember("get_SocketType")]
    public static SocketType get_SocketType(Socket aThis)
    {
        // The constructor takes no other type for either protocol.
        return GetProtocol(aThis) == ProtocolType.Tcp ? SocketType.Stream : SocketType.Dgram;
    }

    [PlugMember("get_ProtocolType")]
    public static ProtocolType get_ProtocolType(Socket aThis)
    {
        return GetProtocol(aThis);
    }

    [PlugMember("get_Connected")]
    public static bool get_Connected(Socket aThis)
    {
        int id = GetId(aThis);
        if (s_protocolTypes.TryGetValue(id, out ProtocolType proto))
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
                return s_remoteEndPoints.ContainsKey(id);
            }
        }
        return false;
    }

    [PlugMember("get_Available")]
    public static int get_Available(Socket aThis)
    {
        int id = GetId(aThis);
        ProtocolType proto = GetProtocol(aThis);
        if (proto == ProtocolType.Tcp)
        {
            if (s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
            {
                return sm.DataLength;
            }
        }
        else if (proto == ProtocolType.Udp)
        {
            if (s_udpClients.TryGetValue(id, out KernelUdpClient? client))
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
        ThrowIfDisposed(aThis);
        int id = GetId(aThis);
        if (s_localEndPoints.TryGetValue(id, out var ep))
        {
            return ep;
        }

        return null;
    }

    [PlugMember("get_RemoteEndPoint")]
    public static global::System.Net.EndPoint? get_RemoteEndPoint(Socket aThis)
    {
        ThrowIfDisposed(aThis);
        int id = GetId(aThis);
        if (s_remoteEndPoints.TryGetValue(id, out var ep))
        {
            return ep;
        }

        return null;
    }

    // The timeouts are .NET's SO_RCVTIMEO and SO_SNDTIMEO: 0 for none, and
    // -1 is taken for 0. ReceiveTimeout bounds a TCP receive, SendTimeout a
    // TCP send's wait for room in the connection's send buffer.
    [PlugMember("get_ReceiveTimeout")]
    public static int get_ReceiveTimeout(Socket aThis)
    {
        ThrowIfDisposed(aThis);
        return s_receiveTimeouts.TryGetValue(GetId(aThis), out int timeout) ? timeout : 0;
    }

    [PlugMember("set_ReceiveTimeout")]
    public static void set_ReceiveTimeout(Socket aThis, int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
        ThrowIfDisposed(aThis);
        s_receiveTimeouts[GetId(aThis)] = value == -1 ? 0 : value;
    }

    [PlugMember("get_SendTimeout")]
    public static int get_SendTimeout(Socket aThis)
    {
        ThrowIfDisposed(aThis);
        return s_sendTimeouts.TryGetValue(GetId(aThis), out int timeout) ? timeout : 0;
    }

    [PlugMember("set_SendTimeout")]
    public static void set_SendTimeout(Socket aThis, int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
        ThrowIfDisposed(aThis);
        s_sendTimeouts[GetId(aThis)] = value == -1 ? 0 : value;
    }

    [PlugMember]
    public static bool Poll(Socket aThis, int microSeconds, SelectMode mode)
    {
        // Waits for the socket to be ready, -1 for as long as it takes. In
        // whole milliseconds, as .NET's on Unix, which hands them to poll(2):
        // less than one is a look without waiting.
        int timeoutMs = microSeconds == -1 ? -1 : microSeconds / 1000;
        long deadline = Stopwatch.GetTimestamp() + (Math.Max(timeoutMs, 0) * Stopwatch.Frequency / 1000);

        // A TCP socket's wait ends on the segment or the timer that changes
        // its connection; a UDP socket looks again every slice.
        s_tcpStateMachines.TryGetValue(GetId(aThis), out TcpConnection? sm);
        int seen = sm?.ChangeCount ?? 0;
        while (!IsReady(aThis, mode))
        {
            if (timeoutMs >= 0 && Stopwatch.GetTimestamp() - deadline >= 0)
            {
                return false;
            }

            uint slice = timeoutMs < 0 ? WaitSliceMs : TcpConnection.SliceBefore(deadline);
            if (sm is not null)
            {
                sm.WaitChanged(seen, slice);
                seen = sm.ChangeCount;
            }
            else
            {
                // A sleep, not TimerManager.Wait, which halts and keeps
                // the CPU from the kit worker that would bring the
                // datagram.
                TcpConnection.PollTimers();
                Thread.Sleep((int)slice);
            }
        }

        return true;
    }

    // Whether the socket is ready for mode. Throws once the socket is closed,
    // as .NET's Poll does for a disposed socket: Close forgets the socket,
    // which would never be ready again.
    private static bool IsReady(Socket socket, SelectMode mode)
    {
        int id = GetId(socket);
        ProtocolType proto = GetProtocol(socket);
        if (proto == ProtocolType.Tcp)
        {
            if (s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
            {
                return mode switch
                {
                    // A listener is readable once a connection waits to be
                    // accepted, a connected socket once a read would not
                    // block: data waits, or the peer closed its side and
                    // the read returns 0. A socket is writable while its
                    // send buffer has room.
                    SelectMode.SelectRead => sm.Status == Status.LISTEN
                        ? sm.HasPendingAccept
                        : sm.DataLength > 0 || HasPeerClosed(sm),
                    SelectMode.SelectWrite => (sm.Status is Status.ESTABLISHED or Status.CLOSE_WAIT) && sm.SendSpace > 0,
                    _ => false,
                };
            }
        }
        else if (proto == ProtocolType.Udp)
        {
            if (s_udpClients.TryGetValue(id, out KernelUdpClient? client))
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
        return s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm)
            && sm.Status is not (Status.LISTEN or Status.SYN_SENT or Status.SYN_RECEIVED);
    }

    private static bool HasPeerClosed(TcpConnection sm) =>
        sm.Status is Status.CLOSE_WAIT or Status.LAST_ACK or Status.CLOSING or Status.TIME_WAIT or Status.CLOSED;

    // Refuses what bind(2) refuses, before the socket keeps anything: one
    // whose bind was refused may bind again once the port is free. Port 0
    // gets a free one here, which LocalEndPoint gives from then on.
    [PlugMember]
    public static void Bind(Socket aThis, global::System.Net.EndPoint localEP)
    {
        int id = GetId(aThis);
        ProtocolType proto = GetProtocol(aThis);
        IPEndPoint ipep = (IPEndPoint)localEP;

        // Bound already, by a Bind or by the Connect or the SendTo that took
        // a free port. A second client would leave the first one's port held
        // with nothing to close it.
        if (s_localEndPoints.ContainsKey(id))
        {
            throw new SocketException((int)SocketError.InvalidArgument);
        }

        Address address = ToKernelAddress(ipep.Address);
        int port = ipep.Port;
        if (proto == ProtocolType.Udp)
        {
            KernelUdpClient client = new();
            port = client.Bind(address, port);
            s_udpClients[id] = client;
        }
        else
        {
            if (port == 0)
            {
                port = TcpConnection.GetDynamicPort();
            }

            // Still 0 when no port is free.
            if (port == 0 || TcpConnection.IsListening(address, (ushort)port))
            {
                throw new SocketException((int)SocketError.AddressAlreadyInUse);
            }
        }

        IPEndPoint bound = new(ipep.Address, port);
        s_endpoints[id] = bound;
        s_localEndPoints[id] = bound;
    }

    private static Address ToKernelAddress(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork ? new Address4(bytes) : new Address6(bytes);
    }

    [PlugMember]
    public static void Listen(Socket aThis, int backlog)
    {
        int id = GetId(aThis);
        if (GetProtocol(aThis) == ProtocolType.Tcp)
        {
            // A second Listen sets the backlog of the same listening
            // connection, and a socket that connected cannot listen, its
            // connection ended or not, as with listen(2).
            if (!s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
            {
                StartListening(id, backlog);
                return;
            }

            if (sm.Status != Status.LISTEN)
            {
                throw new SocketException((int)SocketError.InvalidArgument);
            }

            sm.Listen(backlog);
        }
    }

    // The port was free when the socket bound it, but a bound socket does not
    // hold it: another one may listen there since.
    private static void StartListening(int id, int backlog)
    {
        if (!s_endpoints.TryGetValue(id, out IPEndPoint? ep))
        {
            Log.WriteString("[SocketPlug] Socket not bound\n");
            throw new InvalidOperationException("Socket not bound");
        }

        s_tcpStateMachines[id] = TcpConnection.TryOpenListener(ToKernelAddress(ep.Address), (ushort)ep.Port, backlog)
            ?? throw new SocketException((int)SocketError.AddressAlreadyInUse);
    }

    /// <summary>
    /// The connection in LISTEN on <paramref name="socket"/>'s port, or
    /// <see langword="null"/> when the socket does not listen: Listen was
    /// not called, or the socket is an end of a connection.
    /// </summary>
    internal static TcpConnection? FindListener(Socket socket)
    {
        return s_tcpStateMachines.TryGetValue(GetId(socket), out TcpConnection? sm) && sm.Status == Status.LISTEN ? sm : null;
    }

    // Checks what .NET's Accept checks, in its order and with its messages.
    // Only Listen opens the port to peers.
    [PlugMember]
    public static Socket Accept(Socket aThis)
    {
        ThrowIfDisposed(aThis);
        if (!s_localEndPoints.ContainsKey(GetId(aThis)))
        {
            throw new InvalidOperationException("You must call the Bind method before performing this operation.");
        }

        TcpConnection listener = FindListener(aThis)
            ?? throw new InvalidOperationException("You must call the Listen method before performing this operation.");

        // The connection goes to a new socket. The listening connection stays
        // in LISTEN, so the port answers the next peers while this one is
        // served, up to the backlog. Its family is the listening socket's,
        // read before the wait: a close may come right after it.
        AddressFamily addressFamily = get_AddressFamily(aThis);
        TcpConnection sm = WaitAccept(listener);
        Socket accepted = new(addressFamily, SocketType.Stream, ProtocolType.Tcp);
        int acceptedId = GetId(accepted);
        s_tcpStateMachines[acceptedId] = sm;
        s_remoteEndPoints[acceptedId] = new IPEndPoint(new IPAddress(sm.RemoteEndPoint.Address.ToBytes()), sm.RemoteEndPoint.Port);
        s_localEndPoints[acceptedId] = new IPEndPoint(new IPAddress(sm.LocalEndPoint.Address.ToBytes()), sm.LocalEndPoint.Port);
        return accepted;
    }

    // Blocks as .NET's Accept does, until a connection completed its
    // handshake on the listening connection's port. Once another thread
    // closed the socket it throws Interrupted, as .NET's synchronous Accept
    // does on every platform (OperationAborted is what AcceptAsync throws).
    private static TcpConnection WaitAccept(TcpConnection listener)
    {
        TcpConnection? connection;
        int seen = listener.ChangeCount;
        while ((connection = listener.TryAccept()) is null)
        {
            if (listener.Status != Status.LISTEN)
            {
                throw new SocketException((int)SocketError.Interrupted);
            }

            listener.WaitChanged(seen, WaitSliceMs);
            seen = listener.ChangeCount;
        }

        return connection;
    }

    [PlugMember]
    public static void Connect(Socket aThis, IPAddress address, int port)
    {
        if (GetProtocol(aThis) == ProtocolType.Udp)
        {
            ConnectUdp(aThis, address, port);
        }
        else
        {
            ConnectTcp(aThis, address, port);
        }
    }

    [PlugMember]
    public static void Connect(Socket aThis, string host, int port)
    {
        ThrowIfDisposed(aThis);
        ArgumentNullException.ThrowIfNull(host);
        ThrowIfPortInvalid(port);

        if (IPAddress.TryParse(host, out IPAddress? address))
        {
            Connect(aThis, address, port);
        }
        else
        {
            Connect(aThis, Dns.GetHostAddresses(host), port);
        }
    }

    // Tries the addresses in turn until one connects, and throws the last
    // one's error when none does. Checks what .NET's checks, in its order: the
    // IPv6 addresses are passed over, and a list without an IPv4 one is
    // refused.
    [PlugMember]
    public static void Connect(Socket aThis, IPAddress[] addresses, int port)
    {
        ThrowIfDisposed(aThis);
        ArgumentNullException.ThrowIfNull(addresses);
        if (addresses.Length == 0)
        {
            throw new ArgumentException("The number of specified IP addresses has to be greater than 0.", nameof(addresses));
        }

        ThrowIfPortInvalid(port);

        SocketException? error = null;
        foreach (IPAddress address in addresses)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork)
            {
                continue;
            }

            try
            {
                Connect(aThis, address, port);
                return;
            }
            catch (SocketException ex)
            {
                error = ex;
            }
        }

        if (error is not null)
        {
            throw error;
        }

        throw new ArgumentException("None of the discovered or specified addresses match the socket address family.", nameof(addresses));
    }

    private static void ThrowIfPortInvalid(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, IPEndPoint.MinPort);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, IPEndPoint.MaxPort);
    }

    public static void ConnectUdp(Socket aThis, IPAddress address, int port)
    {
        int id = GetId(aThis);
        Address4 destination = ToConnectAddress(address);

        // Create UDP client if not exists
        if (!s_udpClients.TryGetValue(id, out var client))
        {
            client = BindDynamicPort(id);
        }

        client.Connect(destination, port);

        s_remoteEndPoints[id] = new IPEndPoint(address, port);
    }

    // Binds a UDP socket that connects or sends before a Bind to a free port.
    private static KernelUdpClient BindDynamicPort(int id)
    {
        KernelUdpClient client = new();
        int localPort = client.Bind(Address4.Zero, 0);
        s_udpClients[id] = client;
        s_localEndPoints[id] = new IPEndPoint(IPAddress.Any, localPort);
        return client;
    }

    // The address a socket connects to, an IPv4 one: an IPv6 one throws what
    // .NET's TcpClient and UdpClient throw where the system has no IPv6. Taken
    // before the connect changes anything, so a refused one leaves no port
    // bound and no connection in the stack's table.
    private static Address4 ToConnectAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new SocketException((int)SocketError.AddressFamilyNotSupported);
        }

        return new Address4(address.GetAddressBytes());
    }

    public static void ConnectTcp(Socket aThis, IPAddress address, int port)
    {
        int id = GetId(aThis);

        // Refused as .NET's Connect refuses it: the new connection would take
        // the place of the one the socket holds, which nothing could close
        // any more. A connect that fails takes its own off the socket, so the
        // application may try again.
        if (s_tcpStateMachines.TryGetValue(id, out TcpConnection? held))
        {
            Status status = held.Status;
            if (status == Status.LISTEN)
            {
                throw new InvalidOperationException("You may not perform this operation after calling the Listen method.");
            }

            // Another thread's connect is under way; .NET's waits with it.
            bool connecting = status is Status.SYN_SENT or Status.SYN_RECEIVED;
            throw new SocketException((int)(connecting ? SocketError.AlreadyInProgress : SocketError.IsConnected));
        }

        // Both addresses are read before the socket holds a connection: an
        // exception after that would leave it one, and the next try refused.
        Address4 remoteAddress = ToConnectAddress(address);
        Address localAddress = NetworkManager.Primary.IPConfig?.Address
            ?? throw new InvalidOperationException("No IPv4 configuration on the primary network device");

        // Simple sequence number generation
        uint sequenceNumber = (uint)(1000 + id);

        // Under the stack's lock until the connection has its status: one in
        // LISTEN, which a new one starts in, would hold a port meanwhile, and
        // the kit worker may deliver the SYN|ACK as soon as the SYN leaves.
        TcpConnection sm;
        using (NetworkStackLock.Enter())
        {
            ushort localPort = TcpConnection.GetDynamicPort();
            if (localPort == 0)
            {
                throw new SocketException((int)SocketError.AddressNotAvailable);
            }

            sm = TcpConnection.CreateConnection(localPort, (ushort)port, localAddress, remoteAddress);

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

            sm.Status = Status.SYN_SENT;
        }

        s_tcpStateMachines[id] = sm;
        s_remoteEndPoints[id] = new IPEndPoint(address, sm.RemoteEndPoint.Port);
        s_localEndPoints[id] = new IPEndPoint(new IPAddress(sm.LocalEndPoint.Address.ToBytes()), sm.LocalEndPoint.Port);

        sm.SendEmptyPacket(TcpFlags.SYN);

        // The wait is for the handshake to end, not for ESTABLISHED: a peer
        // that speaks first and closes (a banner, a short reply) sends its
        // data and its FIN right behind the handshake, and the kit worker
        // takes them to CLOSE_WAIT while this thread sleeps between looks.
        if (!sm.WaitLeaveStatus(Status.SYN_SENT, 5000))
        {
            // The connection leaves the table: it would go on sending its
            // SYN, and a late answer would establish it with no owner.
            ForgetTcp(id, sm);
            throw new SocketException((int)SocketError.TimedOut);
        }

        if (sm.Status == Status.CLOSED)
        {
            // The peer answered the SYN with a reset.
            ForgetTcp(id, sm);
            throw new SocketException((int)(sm.Error == SocketError.Success ? SocketError.ConnectionRefused : sm.Error));
        }
    }

    // Takes a connection a failed connect left out of the stack's table and
    // off the socket, with the end points the connect stored, so the
    // socket's close finds nothing to close and its end points read null.
    private static void ForgetTcp(int id, TcpConnection sm)
    {
        TcpConnection.RemoveConnection(sm);
        s_tcpStateMachines.Remove(id);
        s_endpoints.Remove(id);
        s_localEndPoints.Remove(id);
        s_remoteEndPoints.Remove(id);
    }

    [PlugMember]
    public static void Connect(Socket aThis, global::System.Net.EndPoint remoteEP)
    {
        ThrowIfDisposed(aThis);
        if (remoteEP is IPEndPoint ipep)
        {
            Connect(aThis, ipep.Address, ipep.Port);
        }
        else if (remoteEP is DnsEndPoint { AddressFamily: AddressFamily.Unspecified or AddressFamily.InterNetwork } dnsEndPoint)
        {
            Connect(aThis, dnsEndPoint.Host, dnsEndPoint.Port);
        }
        else
        {
            throw new NotSupportedException("Only IPEndPoint and DnsEndPoint supported, over IPv4");
        }
    }

    [PlugMember]
    public static int Send(Socket aThis, ReadOnlySpan<byte> buffer, SocketFlags socketFlags)
    {
        // TCP copies the bytes into the connection's send buffer, so it
        // needs no array of its own; UDP sends one.
        if (GetProtocol(aThis) == ProtocolType.Tcp)
        {
            return SendTcp(aThis, buffer);
        }

        return Send(aThis, buffer.ToArray(), 0, buffer.Length, socketFlags);
    }

    [PlugMember]
    public static int Send(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags)
    {
        if (GetProtocol(aThis) == ProtocolType.Udp)
        {
            return SendUdp(aThis, buffer, offset, size);
        }
        else
        {
            ThrowIfRangeInvalid(buffer, offset, size);
            return SendTcp(aThis, buffer.AsSpan(offset, size));
        }
    }

    public static int SendUdp(Socket aThis, byte[] buffer, int offset, int size)
    {
        int id = GetId(aThis);
        if (!s_udpClients.TryGetValue(id, out var client))
        {
            throw new InvalidOperationException("UDP socket not connected");
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        byte[] data = new byte[size];
        Buffer.BlockCopy(buffer, offset, data, 0, size);

        client.Send(data);
        return size;
    }

    /// <summary>
    /// Queues every byte of <paramref name="data"/> on the connection, as a
    /// blocking BSD send does: the bytes go to the connection's send buffer,
    /// and the call waits while the buffer is full, until the peer's
    /// acknowledgments make room. It returns once the last byte is queued,
    /// not acknowledged; the connection sends the rest, and sends again what
    /// the network loses. SendTimeout bounds the wait.
    /// </summary>
    /// <exception cref="SocketException">The connection failed before every byte was queued: the peer reset it or stopped acknowledging (<see cref="TcpConnection.Error"/>); another thread closed the socket meanwhile (<see cref="SocketError.ConnectionAborted"/>, as .NET's throws there); or SendTimeout passed.</exception>
    internal static int SendTcp(Socket aThis, ReadOnlySpan<byte> data)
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
            // A connection that failed says why, as a send already waiting
            // on it hears below.
            if (sm.Error != SocketError.Success)
            {
                throw new SocketException((int)sm.Error);
            }

            Log.WriteString("[SocketPlug] Client must be connected before sending data.\n");
            throw new Exception("Client must be connected before sending data.");
        }

        int timeout = s_sendTimeouts.TryGetValue(id, out int sendTimeout) ? sendTimeout : 0;
        long deadline = Stopwatch.GetTimestamp() + (timeout * Stopwatch.Frequency / 1000);
        int queued = 0;
        while (queued < data.Length)
        {
            // The count is read before the look, so the wait below ends on
            // an acknowledgment that comes after it.
            int seen = sm.ChangeCount;
            int taken = sm.QueueSend(data[queued..]);
            if (taken < 0)
            {
                // Without an error of its own, only a close of the socket
                // ends the sending side: the peer's FIN leaves it open.
                throw new SocketException((int)(sm.Error == SocketError.Success ? SocketError.ConnectionAborted : sm.Error));
            }

            queued += taken;
            if (queued == data.Length)
            {
                break;
            }

            if (timeout > 0 && Stopwatch.GetTimestamp() - deadline >= 0)
            {
                throw new SocketException((int)SocketError.TimedOut);
            }

            sm.WaitChanged(seen, WaitSliceMs);
        }

        return data.Length;
    }

    [PlugMember]
    public static int SendTo(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags, global::System.Net.EndPoint remoteEP)
    {
        int id = GetId(aThis);
        if (GetProtocol(aThis) != ProtocolType.Udp)
        {
            throw new InvalidOperationException("SendTo only supported for UDP sockets");
        }

        if (!s_udpClients.TryGetValue(id, out var client))
        {
            client = BindDynamicPort(id);
        }

        ThrowIfRangeInvalid(buffer, offset, size);

        if (remoteEP is not IPEndPoint ipep)
        {
            throw new NotSupportedException("Only IPEndPoint supported");
        }

        byte[] data = new byte[size];
        Buffer.BlockCopy(buffer, offset, data, 0, size);

        // An IPv6 address too, which Connect refuses: the stack hands a socket
        // the datagrams of both versions that reach its port, and a server
        // answers at the address ReceiveFrom gave it.
        client.Send(data, ToKernelAddress(ipep.Address), ipep.Port);
        NetworkStack.Update();

        return size;
    }

    // The bytes go straight into the caller's span: ReadData copies and
    // consumes them in one step, so no array of the span's length stands
    // between the connection's buffer and the caller.
    [PlugMember]
    public static int Receive(Socket aThis, Span<byte> buffer, SocketFlags socketFlags)
    {
        if (GetProtocol(aThis) == ProtocolType.Udp)
        {
            return ReceiveUdp(aThis, buffer);
        }
        else
        {
            return ReceiveTcp(aThis, buffer);
        }
    }

    [PlugMember]
    public static int Receive(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags)
    {
        ThrowIfDisposed(aThis);
        ThrowIfRangeInvalid(buffer, offset, size);
        return Receive(aThis, buffer.AsSpan(offset, size), socketFlags);
    }

    public static int ReceiveUdp(Socket aThis, Span<byte> target)
    {
        int id = GetId(aThis);
        if (!s_udpClients.TryGetValue(id, out var client))
        {
            throw new InvalidOperationException("UDP socket not initialized");
        }

        KernelEndPoint ep = new(Address4.Zero, 0);
        byte[]? data = client.Receive(ref ep, UdpPollTimeoutMs);

        if (data is null)
        {
            return 0;
        }

        int bytesToCopy = Math.Min(data.Length, target.Length);
        data.AsSpan(0, bytesToCopy).CopyTo(target);

        return bytesToCopy;
    }

    public static int ReceiveTcp(Socket aThis, Span<byte> target)
    {
        int id = GetId(aThis);
        if (!s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
        {
            Log.WriteString("[SocketPlug] Must establish a connection before receiving data.\n");
            throw new InvalidOperationException("Must establish a connection before receiving data.");
        }

        // The bytes are taken through ReadData, which copies and consumes
        // them in one step under the stack's lock: the kit worker appends to
        // the same buffer under it.
        if (target.Length == 0)
        {
            return 0;
        }

        // Blocks as .NET's Receive does, until bytes arrive or none can any
        // more: every caller takes a zero read for the end of the stream, so
        // it never stands for "nothing yet". ReceiveTimeout bounds the wait,
        // which ends on the segment that brings the bytes or the FIN.
        int timeout = s_receiveTimeouts.TryGetValue(id, out int receiveTimeout) ? receiveTimeout : 0;
        long deadline = Stopwatch.GetTimestamp() + (timeout * Stopwatch.Frequency / 1000);
        // The status is read before the bytes: the receive path appends a
        // segment's bytes before it moves the status on for the FIN that
        // came with them, so a status that says the peer closed its side
        // comes with everything it sent. A zero read here means nothing
        // arrived yet, or another reader on this socket took the bytes.
        int seen = sm.ChangeCount;
        Status status = sm.Status;
        int read = sm.ReadData(target);
        while (read == 0 && status == Status.ESTABLISHED)
        {
            if (timeout > 0 && Stopwatch.GetTimestamp() - deadline >= 0)
            {
                throw new SocketException((int)SocketError.TimedOut);
            }

            sm.WaitChanged(seen, WaitSliceMs);
            seen = sm.ChangeCount;
            status = sm.Status;
            read = sm.ReadData(target);
        }

        if (read > 0)
        {
            return read;
        }

        if (status is Status.LISTEN or Status.SYN_SENT or Status.SYN_RECEIVED)
        {
            throw new SocketException((int)SocketError.NotConnected);
        }

        // No more bytes will come: the peer closed its side, or the
        // connection failed, which .NET reports as an error rather than as
        // the end of the stream.
        if (sm.Error != SocketError.Success)
        {
            throw new SocketException((int)sm.Error);
        }

        // This end sent its FIN, which only a close of the socket does here:
        // a receive the close ended on another thread throws, as .NET's
        // does for a socket disposed under it.
        if (status is Status.FIN_WAIT1 or Status.FIN_WAIT2 or Status.CLOSING or Status.TIME_WAIT)
        {
            throw new SocketException((int)SocketError.ConnectionAborted);
        }

        return 0;
    }

    [PlugMember]
    public static int ReceiveFrom(Socket aThis, byte[] buffer, int offset, int size, SocketFlags socketFlags, ref global::System.Net.EndPoint remoteEP)
    {
        int id = GetId(aThis);
        if (GetProtocol(aThis) != ProtocolType.Udp)
        {
            throw new InvalidOperationException("ReceiveFrom only supported for UDP sockets");
        }

        if (!s_udpClients.TryGetValue(id, out var client))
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

        if (s_protocolTypes.TryGetValue(id, out var proto))
        {
            // The socket is closed from here, not from the end of CloseTcp's
            // wait for the peer: a member called meanwhile throws. A call
            // already blocked on the connection ends through it.
            s_protocolTypes.Remove(id);
            s_addressFamilies.Remove(id);
            if (proto == ProtocolType.Udp)
            {
                CloseUdp(aThis);
            }
            else
            {
                CloseTcp(aThis, timeout);
            }

            // Also those of a TCP socket that was only bound: a new socket at
            // its address would read as bound. A socket with any end point
            // has a local one.
            if (s_localEndPoints.Remove(id))
            {
                s_endpoints.Remove(id);
                s_remoteEndPoints.Remove(id);
            }
        }

        s_receiveTimeouts.Remove(id);
        s_sendTimeouts.Remove(id);
    }

    public static void CloseUdp(Socket aThis)
    {
        int id = GetId(aThis);
        if (s_udpClients.TryGetValue(id, out var client))
        {
            client.Close();
            s_udpClients.Remove(id);
        }
    }

    public static void CloseTcp(Socket aThis, int timeout)
    {
        int id = GetId(aThis);
        if (!s_tcpStateMachines.TryGetValue(id, out TcpConnection? sm))
        {
            return;
        }

        if (sm.Status == Status.CLOSED)
        {
            TcpConnection.RemoveConnection(sm);
            s_tcpStateMachines.Remove(id);
            return;
        }
        else if (sm.Status == Status.CLOSING)
        {
            // Both FINs crossed: the acknowledgment of ours moves on to
            // TIME_WAIT, which the connection then spends on its own.
            sm.WaitLeaveStatus(Status.CLOSING, timeout);

            // Unless CLOSED already, detached: in TIME_WAIT, or still
            // waiting for the acknowledgment of our FIN, the connection
            // goes on, and TcpConnection reaps it once it reaches CLOSED.
            RemoveOrDetach(sm);

            s_tcpStateMachines.Remove(id);
            return;
        }

        if (sm.Status == Status.LISTEN)
        {
            // The connections the port holds that no socket accepted get a
            // reset, and a thread blocked accepting on it throws.
            sm.CloseListener();
            s_tcpStateMachines.Remove(id);
        }
        else if (sm.Status is Status.ESTABLISHED or Status.CLOSE_WAIT)
        {
            // Our FIN follows the bytes still in the send buffer.
            // ESTABLISHED moves to FIN_WAIT1, and the wait is for the
            // acknowledgment of our FIN: once it is acknowledged the close
            // has succeeded from the caller's point of view, as the peer may
            // hold its half of the connection open for as long as it wants
            // (issue #369). CLOSE_WAIT, where the peer closed first (an HTTP
            // server answering Connection: close, a client done with its
            // request), moves to LAST_ACK, and the acknowledgment of our FIN
            // ends the connection. The move and the check are one step under
            // the stack's lock: a FIN the kit worker takes meanwhile moves
            // ESTABLISHED to CLOSE_WAIT, which the close then follows.
            Status closing = sm.BeginClose();
            if (closing is Status.FIN_WAIT1 or Status.LAST_ACK)
            {
                sm.WaitLeaveStatus(closing, timeout);
            }

            // Unless CLOSED already, detached: when the peer has not
            // acknowledged our FIN yet, or holds its half open, the
            // connection finishes in the background, its FIN sent again
            // until acknowledged and the peer's awaited for a minute, and
            // TcpConnection reaps it on CLOSED.
            RemoveOrDetach(sm);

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
                sm.Detach();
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

    // Every Send and Receive shape takes (buffer, offset, size); the BCL
    // throws ArgumentOutOfRangeException for a range outside the buffer.
    private static void ThrowIfRangeInvalid(byte[] buffer, int offset, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, buffer.Length - offset, nameof(size));
    }
}
