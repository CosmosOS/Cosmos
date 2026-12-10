// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Bridge.Interop;
using Cosmos.Kernel.System.Network.Protocols.Udp;

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// Optional IPv4 UDP implementation for the Core native socket descriptor
/// bridge. No TCP, IPv6, event polling or unsupported options are advertised.
/// The owning NativeSocketDescriptors entry ensures the socket is disposed
/// exactly once on close; all calls use the network stack's ordinary clients.
/// </summary>
internal sealed class NativeUdpSocketBackend : INativeDatagramSocketFactory
{
    public int Open(out INativeDatagramSocket? socket)
    {
        socket = new DatagramSocket();
        return NativeSocketDescriptors.Success;
    }

    private sealed class DatagramSocket : INativeDatagramSocket
    {
        private UdpClient? _client;
        private ushort _localPort;
        private uint _localAddress;
        private uint _remoteAddress;
        private ushort _remotePort;
        private bool _closed;

        public int Bind(uint localAddress, ushort localPort)
        {
            if (_closed || _client is not null)
            {
                return NativeSocketDescriptors.InvalidArgument;
            }
            // Cosmos's UDP stack binds ports, not interfaces. Do not silently
            // accept a local address restriction that it cannot enforce.
            if (localAddress != 0)
            {
                return NativeSocketDescriptors.AddressNotAvailable;
            }
            using (NetworkStackLock.Enter())
            {
                ushort port = localPort == 0 ? UdpClient.GetDynamicPort() : localPort;
                if (port == 0)
                {
                    return NativeSocketDescriptors.AddressInUse;
                }
                if (UdpClient.GetClient(port) is not null)
                {
                    return NativeSocketDescriptors.AddressInUse;
                }
                _client = new UdpClient(port);
                _localPort = port;
                _localAddress = localAddress;
                return NativeSocketDescriptors.Success;
            }
        }

        public int Connect(uint remoteAddress, ushort remotePort)
        {
            if (_closed || remotePort == 0 || remoteAddress == 0)
            {
                return NativeSocketDescriptors.InvalidArgument;
            }
            if (_client is null)
            {
                int error = Bind(0, 0);
                if (error != NativeSocketDescriptors.Success)
                {
                    return error;
                }
            }
            _remoteAddress = remoteAddress;
            _remotePort = remotePort;
            _client!.Connect(new Address4(remoteAddress), remotePort);
            return NativeSocketDescriptors.Success;
        }

        public int Send(ReadOnlySpan<byte> data, out int sent)
        {
            sent = 0;
            if (_closed)
            {
                return NativeSocketDescriptors.BadDescriptor;
            }
            if (_remotePort == 0 || _client is null)
            {
                return NativeSocketDescriptors.NotConnected;
            }
            // IPv4's largest legal UDP payload is 65,507 bytes. The
            // packet builder stores its on-wire length in a 16-bit field.
            if (data.Length > 65507)
            {
                return NativeSocketDescriptors.MessageTooLong;
            }
            try
            {
                _client.Send(data.ToArray());
                sent = data.Length;
                return NativeSocketDescriptors.Success;
            }
            catch (InvalidOperationException)
            {
                return NativeSocketDescriptors.NetworkUnreachable;
            }
        }

        public int Receive(Span<byte> buffer, out int received)
        {
            received = 0;
            if (_closed)
            {
                return NativeSocketDescriptors.BadDescriptor;
            }
            if (_client is null)
            {
                return NativeSocketDescriptors.NotConnected;
            }
            // Connected UDP sockets only deliver datagrams from the selected
            // peer. Discard nonmatching datagrams already queued; this loops
            // over queued messages only, without a polling/sleep loop.
            while (true)
            {
                EndPoint source = new(Address4.Zero, 0);
                byte[]? packet = _client.Receive(ref source, timeoutMs: 0);
                if (packet is null)
                {
                    return NativeSocketDescriptors.Again;
                }
                if (_remotePort != 0 &&
                    (source.Port != _remotePort || source.Address is not Address4 ip || ip.Segment1 != _remoteAddress))
                {
                    continue;
                }
                received = Math.Min(packet.Length, buffer.Length);
                packet.AsSpan(0, received).CopyTo(buffer);
                return NativeSocketDescriptors.Success;
            }
        }

        public int GetBytesAvailable(out int available)
        {
            available = 0;
            if (_closed)
            {
                return NativeSocketDescriptors.BadDescriptor;
            }
            if (_client is null)
            {
                return NativeSocketDescriptors.Success;
            }
            using (NetworkStackLock.Enter())
            {
                // On connected UDP sockets, unrelated source datagrams are
                // ignored by Receive; report only bytes it can actually read.
                foreach (UdpPacket packet in _client._rxBuffer)
                {
                    if (_remotePort == 0 ||
                        (packet.SourcePort == _remotePort && packet.SourceIP is Address4 ip && ip.Segment1 == _remoteAddress))
                    {
                        available = packet.UdpDataLength;
                        break;
                    }
                }
                return NativeSocketDescriptors.Success;
            }
        }

        public int GetLocalAddress(out uint address, out ushort port)
        {
            address = _localAddress;
            port = _localPort;
            return _closed ? NativeSocketDescriptors.BadDescriptor : NativeSocketDescriptors.Success;
        }

        public int GetRemoteAddress(out uint address, out ushort port)
        {
            address = _remoteAddress;
            port = _remotePort;
            if (_closed)
            {
                return NativeSocketDescriptors.BadDescriptor;
            }
            return _remotePort == 0 ? NativeSocketDescriptors.NotConnected : NativeSocketDescriptors.Success;
        }

        public void Dispose()
        {
            if (_closed)
            {
                return;
            }
            _closed = true;
            _client?.Dispose();
            _client = null;
        }
    }
}
