using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Cosmos.Build.API.Attributes;

namespace Cosmos.Kernel.Plugs.System.Net.Sockets;

[Plug(typeof(TcpClient))]
public static class TcpClientPlug
{
    // Store client socket and data stream per instance
    internal static readonly PlugTable<Socket> s_clientSockets = new();
    internal static readonly PlugTable<NetworkStream> s_dataStreams = new();

    // Use object memory address as unique ID (RuntimeHelpers.GetHashCode not available in bare metal)
    public static unsafe int GetId(TcpClient aThis) => (int)*(nint*)Unsafe.AsPointer(ref aThis);

    [PlugMember(".ctor")]
    public static void Ctor(TcpClient aThis)
    {
        // Default constructor - socket will be created on connect
    }

    [PlugMember(".ctor")]
    public static void Ctor(TcpClient aThis, string hostname, int port)
    {
        ConnectOrClose(aThis, hostname, port);
    }

    // The constructor's connect. When it fails nobody gets the client, so its
    // socket is closed here, as .NET's constructor closes it. Not in the
    // constructor's plug: the patcher copies no try block into a constructor.
    private static void ConnectOrClose(TcpClient client, string hostname, int port)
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

    [PlugMember(".ctor")]
    public static void Ctor(TcpClient aThis, AddressFamily family)
    {
        // Create socket with specified address family
        var socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp);
        int id = GetId(aThis);
        s_clientSockets[id] = socket;
    }

    [PlugMember("set_Client")]
    public static void set_Client(TcpClient aThis, Socket value)
    {
        int id = GetId(aThis);
        s_clientSockets[id] = value;
    }

    [PlugMember("get_Client")]
    public static Socket? get_Client(TcpClient aThis)
    {
        int id = GetId(aThis);
        return s_clientSockets.TryGetValue(id, out var socket) ? socket : null;
    }

    [PlugMember("get_Connected")]
    public static bool get_Connected(TcpClient aThis)
    {
        int id = GetId(aThis);
        if (!s_clientSockets.TryGetValue(id, out var socket))
        {
            return false;
        }

        return socket.Connected;
    }

    [PlugMember("get_ReceiveBufferSize")]
    public static int get_ReceiveBufferSize(TcpClient aThis)
    {
        return Kernel.System.Network.Protocols.Tcp.TcpConnection.TcpWindowSize;
    }

    [PlugMember("set_ReceiveBufferSize")]
    public static void set_ReceiveBufferSize(TcpClient aThis, int value)
    {
        // Not implemented - using fixed window size
    }

    [PlugMember("get_SendBufferSize")]
    public static int get_SendBufferSize(TcpClient aThis)
    {
        return Kernel.System.Network.Protocols.Tcp.TcpConnection.TcpWindowSize;
    }

    [PlugMember("set_SendBufferSize")]
    public static void set_SendBufferSize(TcpClient aThis, int value)
    {
        // Not implemented - using fixed window size
    }

    [PlugMember]
    public static void Connect(TcpClient aThis, string hostname, int port)
    {
        // The socket comes before the lookup, which can take seconds: when
        // another thread closes the client meanwhile, the connect throws
        // instead of opening a new socket.
        Socket socket = GetOrCreateSocket(aThis);
        if (IPAddress.TryParse(hostname, out IPAddress? address))
        {
            socket.Connect(address, port);
        }
        else
        {
            ConnectToAny(socket, Dns.GetHostAddresses(hostname), port);
        }
    }

    // Tries the addresses of a name in turn until one connects, as .NET's
    // Socket.Connect does, and throws the last one's error when none does.
    private static void ConnectToAny(Socket socket, IPAddress[] addresses, int port)
    {
        SocketException? error = null;
        foreach (IPAddress address in addresses)
        {
            try
            {
                socket.Connect(address, port);
                return;
            }
            catch (SocketException ex)
            {
                error = ex;
            }
        }

        throw error ?? new SocketException((int)SocketError.HostNotFound);
    }

    [PlugMember]
    public static void Connect(TcpClient aThis, IPAddress address, int port)
    {
        GetOrCreateSocket(aThis).Connect(address, port);
    }

    private static Socket GetOrCreateSocket(TcpClient client)
    {
        int id = GetId(client);
        if (!s_clientSockets.TryGetValue(id, out Socket? socket))
        {
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            s_clientSockets[id] = socket;
        }

        return socket;
    }

    [PlugMember]
    public static void Connect(TcpClient aThis, IPEndPoint remoteEP)
    {
        Connect(aThis, remoteEP.Address, remoteEP.Port);
    }

    [PlugMember]
    public static NetworkStream GetStream(TcpClient aThis)
    {
        int id = GetId(aThis);

        if (!s_clientSockets.TryGetValue(id, out Socket? socket))
        {
            throw new InvalidOperationException("TcpClient is not connected");
        }

        if (s_dataStreams.TryGetValue(id, out NetworkStream? stream))
        {
            return stream;
        }

        // Create stream
        stream = new NetworkStream(socket, true);
        s_dataStreams[id] = stream;

        return stream;
    }

    [PlugMember]
    public static void Close(TcpClient aThis)
    {
        Dispose(aThis, true);
    }

    [PlugMember]
    public static void Dispose(TcpClient aThis)
    {
        Dispose(aThis, true);
    }

    [PlugMember]
    public static void Dispose(TcpClient aThis, bool disposing)
    {
        int id = GetId(aThis);
        NetworkStream? stream = null;
        Socket? socket = null;

        if (s_dataStreams.TryGetValue(id, out stream))
        {
            s_dataStreams.Remove(id);
        }
        else if (s_clientSockets.TryGetValue(id, out socket))
        {
            // Only get socket if no stream (stream owns socket)
        }
        s_clientSockets.Remove(id);

        if (stream is not null)
        {
            stream.Dispose();
        }
        else
        {
            socket?.Close();
        }
    }
}
