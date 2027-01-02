using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.System.Diagnostics;

namespace Cosmos.Kernel.Plugs.System.Net.Sockets;

[Plug(typeof(TcpListener))]
public static class TcpListenerPlug
{
    // Store listener state per instance. Stop removes the socket, and the next
    // Start or Server creates another. The end point stays, as the constructor
    // was given it: on port 0, each Start asks for a free port again.
    internal static readonly PlugTable<Socket> s_serverSockets = new();
    internal static readonly PlugTable<IPEndPoint> s_serverSocketEPs = new();

    // Use object memory address as unique ID
    public static unsafe int GetId(TcpListener aThis) => (int)*(nint*)Unsafe.AsPointer(ref aThis);

    [PlugMember(".ctor")]
    public static void Ctor(TcpListener aThis, IPEndPoint localEP)
    {
        ArgumentNullException.ThrowIfNull(localEP);

        int id = GetId(aThis);
        s_serverSocketEPs[id] = localEP;
        s_serverSockets[id] = new Socket(localEP.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
    }

    [PlugMember(".ctor")]
    public static void Ctor(TcpListener aThis, IPAddress localaddr, int port)
    {
        ArgumentNullException.ThrowIfNull(localaddr);

        int id = GetId(aThis);
        var ep = new IPEndPoint(localaddr, port);
        s_serverSocketEPs[id] = ep;
        s_serverSockets[id] = new Socket(ep.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
    }

    // The constructor .NET marks obsolete.
    [PlugMember(".ctor")]
    public static void Ctor(TcpListener aThis, int port)
    {
        Ctor(aThis, IPAddress.Any, port);
    }

    [PlugMember("get_Server")]
    public static Socket get_Server(TcpListener aThis)
    {
        return GetOrCreateSocket(aThis);
    }

    private static Socket GetOrCreateSocket(TcpListener listener)
    {
        int id = GetId(listener);
        if (!s_serverSockets.TryGetValue(id, out Socket? socket))
        {
            socket = new Socket(s_serverSocketEPs[id].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            s_serverSockets[id] = socket;
        }

        return socket;
    }

    [PlugMember("get_LocalEndpoint")]
    public static EndPoint get_LocalEndpoint(TcpListener aThis)
    {
        int id = GetId(aThis);
        if (s_serverSockets.TryGetValue(id, out Socket? socket) && socket.LocalEndPoint is not null)
        {
            return socket.LocalEndPoint;
        }
        return s_serverSocketEPs[id];
    }

    [PlugMember]
    public static void Start(TcpListener aThis)
    {
        Start(aThis, int.MaxValue);
    }

    [PlugMember]
    public static void Start(TcpListener aThis, int backlog)
    {
        Socket socket = GetOrCreateSocket(aThis);

        // Started already, which .NET's Start leaves as it is, the backlog
        // included.
        if (SocketPlug.FindListener(socket) is not null)
        {
            return;
        }

        // Bound already by a Start whose Listen was refused: another
        // listener took the port in between.
        if (socket.LocalEndPoint is not IPEndPoint bound)
        {
            socket.Bind(s_serverSocketEPs[GetId(aThis)]);
            bound = (IPEndPoint)socket.LocalEndPoint!;
        }

        socket.Listen(backlog);

        Log.WriteString("[TcpListenerPlug] Listening on port ");
        Log.WriteNumber((ulong)bound.Port);
        Log.WriteString("\n");
    }

    [PlugMember]
    public static void Stop(TcpListener aThis)
    {
        int id = GetId(aThis);
        if (s_serverSockets.TryGetValue(id, out var socket))
        {
            socket.Close();
            s_serverSockets.Remove(id);
        }
    }

    [PlugMember]
    public static bool Pending(TcpListener aThis)
    {
        int id = GetId(aThis);
        if (!s_serverSockets.TryGetValue(id, out var socket) || SocketPlug.FindListener(socket) is null)
        {
            throw new InvalidOperationException("Not listening. You must call the Start() method before calling this method.");
        }

        return socket.Poll(0, SelectMode.SelectRead);
    }

    [PlugMember]
    public static Socket AcceptSocket(TcpListener aThis)
    {
        int id = GetId(aThis);
        if (!s_serverSockets.TryGetValue(id, out var socket))
        {
            throw new InvalidOperationException("TcpListener not started");
        }

        return socket.Accept();
    }

    [PlugMember]
    public static TcpClient AcceptTcpClient(TcpListener aThis)
    {
        int id = GetId(aThis);
        if (!s_serverSockets.TryGetValue(id, out var socket))
        {
            throw new InvalidOperationException("TcpListener not started");
        }

        TcpClient client = new();
        Socket acceptedSocket = socket.Accept();
        client.Client = acceptedSocket;
        return client;
    }
}
