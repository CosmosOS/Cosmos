// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Bridge.Interop;

/// <summary>
/// A deliberately small bridge between native Unix socket descriptors and
/// optional kernel networking. Core never takes a dependency on System.
/// Implementations are registered by the networking service, if enabled.
/// </summary>
internal interface INativeDatagramSocketFactory
{
    int Open(out INativeDatagramSocket? socket);
}

/// <summary>One native IPv4 UDP socket. Operations return .NET PAL error codes.</summary>
internal interface INativeDatagramSocket : IDisposable
{
    int Bind(uint localAddress, ushort localPort);
    int Connect(uint remoteAddress, ushort remotePort);
    int Send(ReadOnlySpan<byte> data, out int sent);
    int Receive(Span<byte> buffer, out int received);
    int GetBytesAvailable(out int available);
    int GetLocalAddress(out uint address, out ushort port);
    int GetRemoteAddress(out uint address, out ushort port);
}

/// <summary>
/// Native descriptors are separate from managed Socket plug IDs. A large
/// starting value avoids accidental confusion with early file descriptors;
/// registry lookup (not the number) establishes validity. The registry owns
/// every socket until Close, serialising an operation against disposal.
/// </summary>
internal static class NativeSocketDescriptors
{
    internal const int Success = 0;
    internal const int AddressInUse = 0x10003;
    internal const int Again = 0x10006;
    internal const int InProgress = 0x1001A;
    internal const int ConnectionRefused = 0x1000E;
    internal const int BadDescriptor = 0x10008;
    internal const int InvalidArgument = 0x1001C;
    internal const int NetworkUnreachable = 0x10028;
    internal const int MessageTooLong = 0x10023;
    internal const int NotConnected = 0x10038;
    internal const int NotSupported = 0x1003D;
    internal const int AddressNotAvailable = 0x10004;

    private sealed class Entry(INativeDatagramSocket socket)
    {
        internal readonly INativeDatagramSocket Socket = socket;
        internal int DescriptorFlags;
    }

    private static readonly object s_gate = new();
    private static readonly Dictionary<nint, Entry> s_entries = [];
    private static nint s_nextDescriptor = 0x10000;
    private static INativeDatagramSocketFactory? s_factory;

    internal static void RegisterFactory(INativeDatagramSocketFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (s_gate)
        {
            s_factory = factory;
        }
    }

    internal static int Open(out nint descriptor)
    {
        descriptor = -1;
        lock (s_gate)
        {
            if (s_factory is null)
            {
                return NotSupported;
            }

            int error = s_factory.Open(out INativeDatagramSocket? socket);
            if (error != Success)
            {
                socket?.Dispose();
                return error;
            }
            if (socket is null)
            {
                return NotSupported;
            }

            // Never reuse an existing live descriptor. A wrap will eventually
            // exhaust this address space and report an error, not alias data.
            if (s_nextDescriptor <= 0 || s_nextDescriptor >= 0x20000000 ||
                s_entries.ContainsKey(s_nextDescriptor))
            {
                socket.Dispose();
                return InvalidArgument;
            }

            descriptor = s_nextDescriptor++;
            s_entries.Add(descriptor, new Entry(socket));
            return Success;
        }
    }

    internal static int Close(nint descriptor)
    {
        lock (s_gate)
        {
            if (!s_entries.Remove(descriptor, out Entry? entry))
            {
                return BadDescriptor;
            }

            entry.Socket.Dispose();
            return Success;
        }
    }

    internal static int Bind(nint descriptor, uint address, ushort port)
    {
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Bind(address, port) : BadDescriptor;
        }
    }

    internal static int Connect(nint descriptor, uint address, ushort port)
    {
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Connect(address, port) : BadDescriptor;
        }
    }

    internal static int Send(nint descriptor, ReadOnlySpan<byte> data, out int sent)
    {
        sent = 0;
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Send(data, out sent) : BadDescriptor;
        }
    }

    internal static int Receive(nint descriptor, Span<byte> buffer, out int received)
    {
        received = 0;
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.Receive(buffer, out received) : BadDescriptor;
        }
    }

    internal static int GetBytesAvailable(nint descriptor, out int available)
    {
        available = 0;
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.Socket.GetBytesAvailable(out available) : BadDescriptor;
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
                return BadDescriptor;
            }

            return peer ? entry.Socket.GetRemoteAddress(out address, out port)
                        : entry.Socket.GetLocalAddress(out address, out port);
        }
    }

    internal static int GetIsNonBlocking(nint descriptor, out int value)
    {
        value = 0;
        lock (s_gate)
        {
            if (!s_entries.ContainsKey(descriptor))
            {
                return BadDescriptor;
            }
            // The native UDP backend has a nonblocking receive queue only.
            // Reporting blocking mode would promise a wait that cannot occur.
            value = 1;
            return Success;
        }
    }

    internal static int SetIsNonBlocking(nint descriptor, int value)
    {
        if (value != 0 && value != 1)
        {
            return InvalidArgument;
        }
        lock (s_gate)
        {
            if (!s_entries.ContainsKey(descriptor))
            {
                return BadDescriptor;
            }
            // Reject requests for blocking mode until an event-driven wait
            // is available. Do not acknowledge a mode the backend ignores.
            return value == 1 ? Success : NotSupported;
        }
    }

    internal static int GetDescriptorFlags(nint descriptor)
    {
        lock (s_gate)
        {
            return s_entries.TryGetValue(descriptor, out Entry? entry)
                ? entry.DescriptorFlags : -1;
        }
    }

    internal static int SetDescriptorFlags(nint descriptor, int flags)
    {
        if (flags < 0)
        {
            return -1;
        }
        lock (s_gate)
        {
            if (!s_entries.TryGetValue(descriptor, out Entry? entry))
            {
                return -1;
            }
            entry.DescriptorFlags = flags;
            return 0;
        }
    }

    internal static bool Contains(nint descriptor)
    {
        lock (s_gate)
        {
            return s_entries.ContainsKey(descriptor);
        }
    }
}
