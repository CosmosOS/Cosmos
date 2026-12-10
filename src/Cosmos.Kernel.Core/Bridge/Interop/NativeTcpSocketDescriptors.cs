// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Bridge.Interop;

/// <summary>
/// Optional TCP implementation supplied by System, never by Core. The native
/// entry points work with opaque handles, not managed Socket objects.
/// </summary>
internal interface INativeTcpSocketFactory
{
    int Open(out INativeTcpSocket? socket);
}

/// <summary>Nonblocking IPv4 TCP stream and connection lifecycle.</summary>
internal interface INativeTcpSocket : IDisposable
{
    int Bind(uint localAddress, ushort localPort);
    int Connect(uint remoteAddress, ushort remotePort);
    int Send(ReadOnlySpan<byte> data, out int sent);
    int Receive(Span<byte> buffer, out int received);
    int GetBytesAvailable(out int available);
    int GetLocalAddress(out uint address, out ushort port);
    int GetRemoteAddress(out uint address, out ushort port);
    int GetConnectionError(out int error);
}

/// <summary>
/// TCP-only native descriptors. Kept separate from the existing working UDP
/// registry until the socket event port and unified fd table are implemented.
/// Every operation is serialized against Dispose to prevent use-after-close.
/// A distinct descriptor range cannot alias an existing UDP socket in normal
/// kernel operation; lookups, not raw descriptor values, establish validity.
/// </summary>
internal static class NativeTcpSocketDescriptors
{
    private sealed class Entry(INativeTcpSocket socket)
    {
        internal readonly INativeTcpSocket Socket = socket;
        internal int DescriptorFlags;
    }

    private static readonly object s_gate = new();
    private static readonly Dictionary<nint, Entry> s_entries = [];
    private static INativeTcpSocketFactory? s_factory;
    private static nint s_nextDescriptor = 0x20000000;

    internal static void RegisterFactory(INativeTcpSocketFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (s_gate) { s_factory = factory; }
    }

    internal static int Open(out nint descriptor)
    {
        descriptor = -1;
        lock (s_gate)
        {
            if (s_factory is null) { return NativeSocketDescriptors.NotSupported; }
            int result = s_factory.Open(out INativeTcpSocket? socket);
            if (result != NativeSocketDescriptors.Success)
            {
                socket?.Dispose();
                return result;
            }
            if (socket is null) { return NativeSocketDescriptors.NotSupported; }
            // Avoid wraparound and existing live TCP or UDP handles.
            if (s_nextDescriptor <= 0 || s_entries.ContainsKey(s_nextDescriptor) ||
                NativeSocketDescriptors.Contains(s_nextDescriptor))
            {
                socket.Dispose();
                return NativeSocketDescriptors.InvalidArgument;
            }
            descriptor = s_nextDescriptor++;
            s_entries.Add(descriptor, new Entry(socket));
            return NativeSocketDescriptors.Success;
        }
    }

    internal static bool Contains(nint descriptor)
    {
        lock (s_gate) { return s_entries.ContainsKey(descriptor); }
    }

    internal static int Close(nint descriptor)
    {
        lock (s_gate)
        {
            if (!s_entries.Remove(descriptor, out Entry? entry))
            {
                return NativeSocketDescriptors.BadDescriptor;
            }
            entry.Socket.Dispose();
            return NativeSocketDescriptors.Success;
        }
    }

    internal static int Bind(nint descriptor, uint address, ushort port)
    {
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Bind(address, port) : NativeSocketDescriptors.BadDescriptor;
        }
    }

    internal static int Connect(nint descriptor, uint address, ushort port)
    {
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Connect(address, port) : NativeSocketDescriptors.BadDescriptor;
        }
    }

    internal static int Send(nint descriptor, ReadOnlySpan<byte> data, out int sent)
    {
        sent = 0;
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Send(data, out sent) : NativeSocketDescriptors.BadDescriptor;
        }
    }

    internal static int Receive(nint descriptor, Span<byte> buffer, out int received)
    {
        received = 0;
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Receive(buffer, out received) : NativeSocketDescriptors.BadDescriptor;
        }
    }

    internal static int GetBytesAvailable(nint descriptor, out int available)
    {
        available = 0;
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.GetBytesAvailable(out available) : NativeSocketDescriptors.BadDescriptor;
        }
    }

    internal static int GetAddress(nint descriptor, bool peer, out uint address, out ushort port)
    {
        address = 0;
        port = 0;
        lock (s_gate)
        {
            if (!s_entries.TryGetValue(descriptor, out Entry? entry))
            {
                return NativeSocketDescriptors.BadDescriptor;
            }
            return peer ? entry.Socket.GetRemoteAddress(out address, out port)
                        : entry.Socket.GetLocalAddress(out address, out port);
        }
    }

    internal static int GetConnectionError(nint descriptor, out int socketError)
    {
        socketError = 0;
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.GetConnectionError(out socketError) : NativeSocketDescriptors.BadDescriptor;
        }
    }

    internal static int GetIsNonBlocking(nint descriptor, out int value)
    {
        value = 0;
        lock (s_gate)
        {
            if (!s_entries.ContainsKey(descriptor)) { return NativeSocketDescriptors.BadDescriptor; }
            value = 1;
            return NativeSocketDescriptors.Success;
        }
    }

    internal static int SetIsNonBlocking(nint descriptor, int value)
    {
        if (value != 0 && value != 1) { return NativeSocketDescriptors.InvalidArgument; }
        lock (s_gate)
        {
            if (!s_entries.ContainsKey(descriptor)) { return NativeSocketDescriptors.BadDescriptor; }
            return value == 1 ? NativeSocketDescriptors.Success : NativeSocketDescriptors.NotSupported;
        }
    }

    internal static int GetDescriptorFlags(nint descriptor)
    {
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry) ? entry.DescriptorFlags : -1;
        }
    }

    internal static int SetDescriptorFlags(nint descriptor, int flags)
    {
        if (flags < 0) { return -1; }
        lock (s_gate)
        {
            if (!s_entries.TryGetValue(descriptor, out Entry? entry)) { return -1; }
            entry.DescriptorFlags = flags;
            return 0;
        }
    }
}
