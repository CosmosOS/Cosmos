// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Bridge.Interop;
using Cosmos.Kernel.System.Network.Protocols.Tcp;

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// Optional IPv4 TCP client implementation for the NativeAOT descriptor PAL.
/// Connect initiates a SYN and reports EINPROGRESS without polling. A second
/// Connect or SO_ERROR query observes the state after network interrupts.
/// The event-port integration and TCP listening/accept are not implemented.
/// </summary>
internal sealed class NativeTcpSocketBackend : INativeTcpSocketFactory
{
    public int Open(out INativeTcpSocket? socket)
    {
        socket = new StreamSocket();
        return NativeSocketDescriptors.Success;
    }

    private sealed class StreamSocket : INativeTcpSocket
    {
        private static readonly HashSet<ushort> s_reservedPorts = [];
        private static uint s_initialSequence = 100000;

        private TcpConnection? _connection;
        private ushort _localPort;
        private uint _localAddress;
        private uint _remoteAddress;
        private ushort _remotePort;
        private bool _closed;

        public int Bind(uint localAddress, ushort localPort)
        {
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            if (_connection is not null || _localPort != 0)
            {
                return NativeSocketDescriptors.InvalidArgument;
            }
            Address4? configured = NetworkManager.Primary.IPConfig?.Address as Address4;
            if (localAddress != 0 && (configured is null || configured.Segment1 != localAddress))
            {
                return NativeSocketDescriptors.AddressNotAvailable;
            }
            using (NetworkStackLock.Enter())
            {
                ushort chosen = localPort;
                if (chosen == 0)
                {
                    for (int attempt = 0; attempt < 100; attempt++)
                    {
                        ushort candidate = TcpConnection.GetDynamicPort();
                        if (candidate != 0 && !s_reservedPorts.Contains(candidate))
                        {
                            chosen = candidate;
                            break;
                        }
                    }
                }
                if (chosen == 0 || !s_reservedPorts.Add(chosen))
                {
                    return NativeSocketDescriptors.AddressInUse;
                }
                _localPort = chosen;
                _localAddress = localAddress;
                return NativeSocketDescriptors.Success;
            }
        }

        public int Connect(uint remoteAddress, ushort remotePort)
        {
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            if (remoteAddress == 0 || remotePort == 0)
            {
                return NativeSocketDescriptors.InvalidArgument;
            }
            if (_connection is not null)
            {
                if (remoteAddress != _remoteAddress || remotePort != _remotePort)
                {
                    return NativeSocketDescriptors.InvalidArgument;
                }
                return _connection.Status switch
                {
                    Status.ESTABLISHED => NativeSocketDescriptors.Success,
                    Status.SYN_SENT or Status.SYN_RECEIVED => NativeSocketDescriptors.InProgress,
                    _ => NativeSocketDescriptors.ConnectionRefused,
                };
            }
            // C# IDE0019: express the checked reference conversion as a type pattern.
            if (NetworkManager.Primary.IPConfig?.Address is not Address4 configured)
            {
                return NativeSocketDescriptors.NetworkUnreachable;
            }
            if (_localAddress != 0 && _localAddress != configured.Segment1)
            {
                return NativeSocketDescriptors.AddressNotAvailable;
            }
            if (_localPort == 0)
            {
                int error = Bind(0, 0);
                if (error != NativeSocketDescriptors.Success) { return error; }
            }

            _remoteAddress = remoteAddress;
            _remotePort = remotePort;
            TcpConnection connection;
            using (NetworkStackLock.Enter())
            {
                connection = TcpConnection.CreateConnection(
                    _localPort, remotePort, configured, new Address4(remoteAddress));
                uint iss = s_initialSequence++;
                connection.TCB.SndUna = iss;
                connection.TCB.SndNxt = iss;
                connection.TCB.SndWnd = TcpConnection.TcpWindowSize;
                connection.TCB.SndUp = 0;
                connection.TCB.SndWl1 = 0;
                connection.TCB.SndWl2 = 0;
                connection.TCB.ISS = iss;
                connection.TCB.RcvNxt = 0;
                connection.TCB.RcvWnd = TcpConnection.TcpWindowSize;
                connection.TCB.RcvUp = 0;
                connection.TCB.IRS = 0;
                // Publish the connection before any SYN response can arrive.
                connection.Status = Status.SYN_SENT;
                _connection = connection;
                _localAddress = configured.Segment1;
            }
            connection.SendEmptyPacket(TcpFlags.SYN);
            // Nonblocking socket: never spin/poll for the remote ACK.
            return connection.Status == Status.ESTABLISHED
                ? NativeSocketDescriptors.Success : NativeSocketDescriptors.InProgress;
        }

        public int Send(ReadOnlySpan<byte> data, out int sent)
        {
            sent = 0;
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            TcpConnection? connection = _connection;
            if (connection is null) { return NativeSocketDescriptors.NotConnected; }
            if (connection.Status is Status.SYN_SENT or Status.SYN_RECEIVED)
            {
                return NativeSocketDescriptors.Again;
            }
            if (connection.Status != Status.ESTABLISHED)
            {
                return NativeSocketDescriptors.NotConnected;
            }
            if (data.Length == 0) { return NativeSocketDescriptors.Success; }
            // The existing TCP packet seam uses 536-byte data segments. Limit
            // each native write to one segment and return a legal partial send.
            int count;
            using (NetworkStackLock.Enter())
            {
                if (connection.Status != Status.ESTABLISHED)
                {
                    return NativeSocketDescriptors.NotConnected;
                }
                uint outstanding = connection.TCB.SndNxt - connection.TCB.SndUna;
                if (outstanding >= connection.TCB.SndWnd)
                {
                    return NativeSocketDescriptors.Again;
                }
                count = (int)Math.Min(536u,
                    Math.Min((uint)data.Length, connection.TCB.SndWnd - outstanding));
                byte[] payload = data.Slice(0, count).ToArray();
                TcpPacket packet = new(connection.LocalEndPoint.Address,
                    connection.RemoteEndPoint.Address,
                    connection.LocalEndPoint.Port, connection.RemoteEndPoint.Port,
                    connection.TCB.SndNxt, connection.TCB.RcvNxt,
                    20, (byte)(TcpFlags.PSH | TcpFlags.ACK),
                    (ushort)connection.TCB.RcvWnd, 0, payload);
                packet.Network.Enqueue();
                connection.TCB.SndNxt += (uint)count;
            }
            NetworkStack.Update();
            sent = count;
            return NativeSocketDescriptors.Success;
        }

        public int Receive(Span<byte> buffer, out int received)
        {
            received = 0;
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            TcpConnection? connection = _connection;
            if (connection is null) { return NativeSocketDescriptors.NotConnected; }
            if (connection.Status is Status.SYN_SENT or Status.SYN_RECEIVED)
            {
                return NativeSocketDescriptors.Again;
            }
            // A zero-length TCP read succeeds without consuming stream data.
            if (buffer.Length == 0) { return NativeSocketDescriptors.Success; }
            received = connection.ReadData(buffer);
            if (received > 0) { return NativeSocketDescriptors.Success; }
            return connection.Status is Status.CLOSE_WAIT or Status.LAST_ACK or
                Status.CLOSING or Status.TIME_WAIT or Status.CLOSED
                ? NativeSocketDescriptors.Success : NativeSocketDescriptors.Again;
        }

        public int GetBytesAvailable(out int available)
        {
            // An invalid descriptor must not expose data from its former connection.
            available = 0;
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            available = _connection?.DataLength ?? 0;
            return NativeSocketDescriptors.Success;
        }

        public int GetLocalAddress(out uint address, out ushort port)
        {
            address = 0;
            port = 0;
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            address = _localAddress;
            port = _localPort;
            return NativeSocketDescriptors.Success;
        }

        public int GetRemoteAddress(out uint address, out ushort port)
        {
            address = 0;
            port = 0;
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            if (_connection is null) { return NativeSocketDescriptors.NotConnected; }
            address = _remoteAddress;
            port = _remotePort;
            return NativeSocketDescriptors.Success;
        }

        public int GetConnectionError(out int error)
        {
            error = 0;
            if (_closed) { return NativeSocketDescriptors.BadDescriptor; }
            TcpConnection? connection = _connection;
            if (connection is null) { return NativeSocketDescriptors.NotConnected; }
            if (connection.Status is Status.SYN_SENT or Status.SYN_RECEIVED)
            {
                error = NativeSocketDescriptors.InProgress;
            }
            else if (connection.Status == Status.CLOSED)
            {
                error = NativeSocketDescriptors.ConnectionRefused;
            }
            return NativeSocketDescriptors.Success;
        }

        public void Dispose()
        {
            if (_closed) { return; }
            _closed = true;
            TcpConnection? connection = _connection;
            _connection = null;
            if (connection is not null)
            {
                bool sendFin = false;
                bool remove = false;
                using (NetworkStackLock.Enter())
                {
                    if (connection.Status == Status.ESTABLISHED)
                    {
                        connection.Status = Status.FIN_WAIT1;
                        connection.Detached = true;
                        sendFin = true;
                    }
                    else if (connection.Status == Status.CLOSE_WAIT)
                    {
                        connection.Status = Status.LAST_ACK;
                        connection.Detached = true;
                        sendFin = true;
                    }
                    else if (connection.Status is Status.SYN_SENT or Status.SYN_RECEIVED or Status.CLOSED)
                    {
                        remove = true;
                    }
                    else
                    {
                        connection.Detached = true;
                    }
                }
                if (sendFin) { connection.SendEmptyPacket(TcpFlags.FIN | TcpFlags.ACK); }
                if (remove) { TcpConnection.RemoveConnection(connection); }
            }
            if (_localPort != 0)
            {
                using (NetworkStackLock.Enter()) { s_reservedPorts.Remove(_localPort); }
                _localPort = 0;
            }
        }
    }
}
