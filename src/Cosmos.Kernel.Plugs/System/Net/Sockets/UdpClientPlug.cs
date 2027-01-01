using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Cosmos.Build.API.Attributes;


namespace Cosmos.Kernel.Plugs.System.Net.Sockets;

[Plug(typeof(UdpClient))]
public static class UdpClientPlug
{
    // Store client socket per instance
    internal static readonly PlugTable<Socket> s_clientSockets = new();
    internal static readonly PlugTable<bool> s_active = new();

    // Use object memory address as unique ID (RuntimeHelpers.GetHashCode not available in bare metal)
    public static unsafe int GetId(UdpClient aThis) => (int)*(nint*)Unsafe.AsPointer(ref aThis);

    // NOTE: UdpClient() and UdpClient(int port) are NOT plugged because they chain to
    // UdpClient(AddressFamily) and UdpClient(int port, AddressFamily) respectively.
    // The terminal constructors handle all the work.

    [PlugMember(".ctor")]
    public static void Ctor(UdpClient aThis, IPEndPoint localEP)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        int id = GetId(aThis);
        s_clientSockets[id] = socket;
        s_active[id] = false;

        BindOrClose(aThis, socket, localEP);
    }

    [PlugMember(".ctor")]
    public static void Ctor(UdpClient aThis, AddressFamily family)
    {
        var socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
        int id = GetId(aThis);
        s_clientSockets[id] = socket;
        s_active[id] = false;
    }

    [PlugMember(".ctor")]
    public static void Ctor(UdpClient aThis, int port, AddressFamily family)
    {
        var socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
        int id = GetId(aThis);
        s_clientSockets[id] = socket;
        s_active[id] = false;

        // Bind to the specified port
        var localEP = family == AddressFamily.InterNetwork
            ? new IPEndPoint(IPAddress.Any, port)
            : new IPEndPoint(IPAddress.IPv6Any, port);
        BindOrClose(aThis, socket, localEP);
    }

    // The constructors' bind. When it fails, on a port another client holds,
    // nobody gets the client, so its socket is closed here. Not in the
    // constructors' plugs: the patcher copies no try block into a constructor.
    private static void BindOrClose(UdpClient client, Socket socket, IPEndPoint localEP)
    {
        try
        {
            socket.Bind(localEP);
        }
        catch
        {
            Dispose(client, true);
            throw;
        }
    }

    [PlugMember(".ctor")]
    public static void Ctor(UdpClient aThis, string hostname, int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        int id = GetId(aThis);
        s_clientSockets[id] = socket;
        s_active[id] = false;

        ConnectOrClose(aThis, hostname, port);
    }

    // The constructor's connect. When it fails nobody gets the client, so its
    // socket is closed here, as .NET's constructor closes it. Not in the
    // constructor's plug: the patcher copies no try block into a constructor.
    private static void ConnectOrClose(UdpClient client, string hostname, int port)
    {
        try
        {
            Connect(client, hostname, port);
        }
        catch
        {
            Dispose(client, true);
            throw;
        }
    }

    // The first address of a host name, or the address hostname already is.
    // The others are not tried: a UDP socket waits for no answer when it
    // connects or sends, so a host that is not there fails neither.
    private static IPAddress Resolve(string hostname)
    {
        return Dns.GetHostAddresses(hostname)[0];
    }

    [PlugMember("get_Client")]
    public static Socket? get_Client(UdpClient aThis)
    {
        int id = GetId(aThis);
        return s_clientSockets.TryGetValue(id, out var socket) ? socket : null;
    }

    [PlugMember("set_Client")]
    public static void set_Client(UdpClient aThis, Socket value)
    {
        int id = GetId(aThis);
        s_clientSockets[id] = value;
    }

    [PlugMember("get_Available")]
    public static int get_Available(UdpClient aThis)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            return 0;
        }

        return socket.Available;
    }

    [PlugMember]
    public static void Connect(UdpClient aThis, string hostname, int port)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            return;
        }

        socket.Connect(Resolve(hostname), port);
        s_active[id] = true;
    }

    [PlugMember]
    public static void Connect(UdpClient aThis, IPAddress addr, int port)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            return;
        }

        socket.Connect(addr, port);
        s_active[id] = true;
    }

    [PlugMember]
    public static void Connect(UdpClient aThis, IPEndPoint endPoint)
    {
        Connect(aThis, endPoint.Address, endPoint.Port);
    }

    [PlugMember]
    public static int Send(UdpClient aThis, byte[] dgram, int bytes)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            throw new InvalidOperationException("UdpClient socket not initialized");
        }
        if (!s_active.TryGetValue(id, out bool active) || !active)
        {
            throw new InvalidOperationException("UdpClient not connected - use Send with endpoint");
        }

        return socket.Send(dgram, 0, bytes, SocketFlags.None);
    }

    [PlugMember]
    public static int Send(UdpClient aThis, byte[] dgram, int bytes, IPEndPoint endPoint)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            throw new InvalidOperationException("UdpClient socket not initialized");
        }

        return socket.SendTo(dgram, 0, bytes, SocketFlags.None, endPoint);
    }

    [PlugMember]
    public static int Send(UdpClient aThis, byte[] dgram, int bytes, string hostname, int port)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            throw new InvalidOperationException("UdpClient socket not initialized");
        }

        return socket.SendTo(dgram, 0, bytes, SocketFlags.None, new IPEndPoint(Resolve(hostname), port));
    }

    [PlugMember]
    public static byte[] Receive(UdpClient aThis, ref IPEndPoint remoteEP)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            throw new InvalidOperationException("UdpClient socket not initialized");
        }

        // Create buffer for receiving
        byte[] buffer = new byte[65536];
        EndPoint ep = remoteEP ?? new IPEndPoint(IPAddress.Any, 0);

        int received = socket.ReceiveFrom(buffer, ref ep);

        remoteEP = (IPEndPoint)ep;

        // Return only the received data
        byte[] result = new byte[received];
        for (int i = 0; i < received; i++)
        {
            result[i] = buffer[i];
        }

        return result;
    }

    [PlugMember]
    public static void Close(UdpClient aThis)
    {
        Dispose(aThis, true);
    }

    [PlugMember]
    public static void Dispose(UdpClient aThis)
    {
        Dispose(aThis, true);
    }

    [PlugMember]
    public static void Dispose(UdpClient aThis, bool disposing)
    {
        int id = GetId(aThis);
        if (s_clientSockets.TryGetValue(id, out var socket))
        {
            s_clientSockets.Remove(id);
            socket.Close();
        }
        s_active.Remove(id);
    }
}
