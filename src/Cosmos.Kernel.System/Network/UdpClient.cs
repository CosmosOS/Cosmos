// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Security.Cryptography;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.System.Network.Protocols.Udp;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// Used to manage the UDP connection to a client.
/// </summary>
public class UdpClient : IDisposable
{
    private const ushort DynamicPortStart = 49152;

    /// <summary>Where the dynamic range ends: the first port past the ones handed out.</summary>
    private const ushort DynamicPortEnd = 65535;

    private static ushort s_nextPort = DynamicPortStart;

    /// <summary>
    /// The clients bound to each port: one, or several whose addresses do not
    /// conflict. Under the stack's lock.
    /// </summary>
    private static readonly Dictionary<uint, List<UdpClient>> s_clients = [];

    private Address _localAddress = Address4.Zero;
    private int _localPort;
    private int _destinationPort;
    internal Address? _destination;
    internal readonly Queue<UdpPacket> _rxBuffer;
    private bool _disposed;

    /// <summary>
    /// The port the client's datagrams leave from and come back to, 0 when it is bound to none.
    /// </summary>
    private protected ushort LocalPort => (ushort)_localPort;

    /// <summary>
    /// Initializes a new instance of the <see cref="UdpClient"/> class, on a
    /// free port its first <see cref="Send(byte[])"/> takes and
    /// <see cref="Close"/> gives back.
    /// </summary>
    public UdpClient()
        : this(0)
    { }

    /// <summary>
    /// Initializes a new instance of the <see cref="UdpClient"/> class.
    /// </summary>
    /// <param name="localPort">Local port, or 0 for a free one, which the first <see cref="Send(byte[])"/> takes.</param>
    /// <exception cref="SocketException">Another client holds the port (<see cref="SocketError.AddressAlreadyInUse"/>).</exception>
    public UdpClient(int localPort)
    {
        _rxBuffer = new Queue<UdpPacket>(8);

        if (localPort > 0)
        {
            Bind(Address4.Zero, localPort);
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UdpClient"/> class, on a
    /// free port its first <see cref="Send(byte[])"/> takes and
    /// <see cref="Close"/> gives back.
    /// </summary>
    /// <param name="dest">Destination address.</param>
    /// <param name="destPort">Destination port.</param>
    public UdpClient(Address dest, int destPort)
        : this(0)
    {
        _destination = dest;
        _destinationPort = destPort;
    }

    /// <summary>
    /// Binds a client created without a port, or closed since, to
    /// <paramref name="localPort"/> at <paramref name="localAddress"/>, or at
    /// every address of its IP version when that is the unspecified one. Port
    /// 0 asks for a free one, and is for a client never bound.
    /// </summary>
    /// <returns>The port the client is bound to.</returns>
    /// <exception cref="SocketException">Another client holds the port at a conflicting address, or none is free (<see cref="SocketError.AddressAlreadyInUse"/>).</exception>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    internal int Bind(Address localAddress, int localPort)
    {
        ThrowIfDisposed();

        bool bound = localPort == 0 ? TryBindFreePort(localAddress) : TryBind(localAddress, localPort);
        if (!bound)
        {
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }

        return _localPort;
    }

    private bool TryBind(Address localAddress, int localPort)
    {
        using (NetworkStackLock.Enter())
        {
            if (!s_clients.TryGetValue((uint)localPort, out List<UdpClient>? clients))
            {
                clients = [];
                s_clients.Add((uint)localPort, clients);
            }

            foreach (UdpClient client in clients)
            {
                if (LocalBinding.Conflicts(client._localAddress, localAddress))
                {
                    return false;
                }
            }

            clients.Add(this);
            _localAddress = localAddress;
            _localPort = localPort;

            // What came before the client was closed is not for what it does
            // with the port next.
            _rxBuffer.Clear();
            return true;
        }
    }

    /// <summary>
    /// Binds a client never bound to a free port of the dynamic range: the
    /// first no client is on, at any address, from a random port on. Nobody
    /// who does not see the client's datagrams knows the port, which an
    /// answer forged for it has to name (RFC 5452, section 9.2). The port is
    /// found and taken in one hold of the stack's lock, so two clients never
    /// get the same one.
    /// </summary>
    /// <returns>False when every port of the range is taken.</returns>
    private protected bool TryBindFreePort(Address localAddress)
    {
        // Drawn before the lock is taken: the generator's first use seeds
        // it, which takes a few milliseconds.
        int port = RandomNumberGenerator.GetInt32(DynamicPortStart, DynamicPortEnd);

        using (NetworkStackLock.Enter())
        {
            // Another thread's Send on the same client bound it meanwhile.
            if (_localPort > 0)
            {
                return true;
            }

            for (int i = DynamicPortStart; i < DynamicPortEnd; i++)
            {
                if (!s_clients.ContainsKey((uint)port))
                {
                    return TryBind(localAddress, port);
                }

                port++;
                if (port >= DynamicPortEnd)
                {
                    port = DynamicPortStart;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Gets a dynamic port (simple incrementing approach for AOT compatibility).
    /// </summary>
    /// <param name="tries">How many consecutive ports to try before giving up.</param>
    /// <returns>A port no live client is bound to, or 0 when
    /// <paramref name="tries"/> consecutive candidates were all taken. Zero is
    /// not a usable port, but it is also what an unbound client reports, so a
    /// caller that keeps the value must not later read it back as a binding.</returns>
    public static ushort GetDynamicPort(int tries = 10)
    {
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < tries; i++)
            {
                ushort port = s_nextPort++;
                if (s_nextPort >= DynamicPortEnd)
                {
                    s_nextPort = DynamicPortStart;
                }
                if (!s_clients.ContainsKey(port))
                {
                    return port;
                }
            }

            return 0;
        }
    }

    /// <summary>
    /// Throws once <see cref="Dispose"/> has run. <see cref="Close"/> does not
    /// arm this: closing only stops delivery to this client, and a DHCP client
    /// binds its port again for its next exchange.
    /// </summary>
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    /// <summary>
    /// Gets the client a datagram is for: of the ones bound to its
    /// destination port, the one whose address is the closest to the
    /// datagram's. Under the stack's lock.
    /// </summary>
    /// <param name="destination">Destination address.</param>
    /// <param name="destPort">Destination port.</param>
    /// <returns>The <see cref="UdpClient"/>, or <see langword="null"/> when none is bound to the port.</returns>
    internal static UdpClient? GetClient(Address destination, ushort destPort)
    {
        UdpClient? closest = null;
        if (s_clients.TryGetValue(destPort, out List<UdpClient>? clients))
        {
            int best = -1;
            foreach (UdpClient client in clients)
            {
                int closeness = LocalBinding.Closeness(client._localAddress, destination);
                if (closeness > best)
                {
                    best = closeness;
                    closest = client;
                }
            }
        }

        return closest;
    }

    /// <summary>
    /// Connects to the given client.
    /// </summary>
    /// <param name="dest">Destination address.</param>
    /// <param name="destPort">Destination port.</param>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    public void Connect(Address dest, int destPort)
    {
        ThrowIfDisposed();

        _destination = dest;
        _destinationPort = destPort;
    }

    /// <summary>
    /// Closes the active connection. A client bound to the same port since
    /// keeps it.
    /// </summary>
    public void Close()
    {
        using (NetworkStackLock.Enter())
        {
            if (s_clients.TryGetValue((uint)_localPort, out List<UdpClient>? clients) && clients.Remove(this) && clients.Count == 0)
            {
                s_clients.Remove((uint)_localPort);
            }
        }
    }

    /// <summary>
    /// Sends data to the client.
    /// </summary>
    /// <param name="data">The data to send.</param>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    /// <exception cref="InvalidOperationException">No default remote host has
    /// been set, or no configured interface can reach it.</exception>
    /// <exception cref="SocketException">The client was created without a port and none is free (<see cref="SocketError.AddressAlreadyInUse"/>).</exception>
    public void Send(byte[] data)
    {
        ThrowIfDisposed();

        if (_destination is null || _destinationPort == 0)
        {
            throw new InvalidOperationException("Call Connect before using the Send overload that takes only the data.");
        }

        Send(data, _destination, _destinationPort);
        NetworkStack.Update();
    }

    /// <summary>
    /// Sends data to a remote host.
    /// </summary>
    /// <param name="data">The data to send.</param>
    /// <param name="dest">Destination address.</param>
    /// <param name="destPort">Destination port.</param>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    /// <exception cref="InvalidOperationException">No configured interface can
    /// reach <paramref name="dest"/>.</exception>
    /// <exception cref="SocketException">The client was created without a port and none is free (<see cref="SocketError.AddressAlreadyInUse"/>).</exception>
    public void Send(byte[] data, Address dest, int destPort)
    {
        ThrowIfDisposed();

        Address? source = IPConfig.FindNetwork(dest);
        if (source is null)
        {
            Serial.WriteString("[UdpClient] ERROR: IPConfig.FindNetwork returned null!\n");
            throw new InvalidOperationException("No configured interface can reach the destination address.");
        }

        // Created without a port: an answer has to have one to come back to.
        if (_localPort == 0)
        {
            Bind(Address4.Zero, 0);
        }

        UdpPacket packet = new(source, dest, (ushort)_localPort, (ushort)destPort, data);
        packet.Network.Enqueue();
    }

    /// <summary>
    /// Transmits a prebuilt UDP packet through the stack's outgoing queue, including ARP
    /// resolution of the destination MAC address when it is not already known.
    /// </summary>
    /// <param name="packet">The packet to transmit.</param>
    /// <returns><see langword="true"/> when the packet was queued for transmission;
    /// <see langword="false"/> when no configured network interface matches the packet's
    /// source address.</returns>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    [Experimental(Experimentals.PacketSeamDiagId)]
    public bool Send(UdpPacket packet)
    {
        ThrowIfDisposed();

        return NetworkStack.Send(packet.Network);
    }

    /// <summary>
    /// Receives a datagram, waiting up to <paramref name="timeoutMs"/> for one
    /// to arrive.
    /// </summary>
    /// <param name="source">Carries the sender's end point back when a datagram arrives.</param>
    /// <param name="timeoutMs">How long to wait, in milliseconds; 0 polls and returns at once.</param>
    /// <returns>The datagram payload, or <see langword="null"/> when none arrived in time.</returns>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    public byte[]? Receive(ref EndPoint source, int timeoutMs = 5000)
    {
        ThrowIfDisposed();

        int waited = 0;
        while (_rxBuffer.Count < 1 && waited < timeoutMs)
        {
            TimerManager.Wait(10);
            waited += 10;
        }

        if (!TryDequeue(out UdpPacket? packet))
        {
            return null;
        }

        source.Address = packet.SourceIP;
        source.Port = packet.SourcePort;

        return packet.GetUdpData();
    }

    /// <summary>
    /// Waits for a datagram to arrive on this client's local port and returns the parsed
    /// <see cref="UdpPacket"/> itself, without re-parsing. Unlike
    /// <see cref="Receive"/>, which returns the payload
    /// bytes alone, the returned packet exposes the ports, the source and destination
    /// addresses, and the payload. Polls the receive buffer in 10 millisecond slices.
    /// </summary>
    /// <param name="timeoutMs">Maximum time to wait in milliseconds; a non-positive value
    /// checks the receive buffer once without waiting.</param>
    /// <returns>The dequeued packet, or <see langword="null"/> when the timeout elapses with
    /// no datagram queued.</returns>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    [Experimental(Experimentals.PacketSeamDiagId)]
    public UdpPacket? ReceivePacket(int timeoutMs = 5000)
    {
        ThrowIfDisposed();

        int waited = 0;
        while (_rxBuffer.Count < 1 && waited < timeoutMs)
        {
            TimerManager.Wait(10);
            waited += 10;
        }

        return TryDequeue(out UdpPacket? packet) ? packet : null;
    }

    /// <summary>
    /// Takes the oldest queued datagram, under the stack's lock: the receive
    /// path queues datagrams from the kit worker under the same lock, so the
    /// two never see the queue half-updated.
    /// </summary>
    /// <param name="packet">The datagram, when one was queued.</param>
    /// <returns>True when a datagram was taken.</returns>
    internal bool TryDequeue([NotNullWhen(true)] out UdpPacket? packet)
    {
        using (NetworkStackLock.Enter())
        {
            return _rxBuffer.TryDequeue(out packet);
        }
    }

    /// <summary>
    /// Receives data from the given packet.
    /// </summary>
    /// <param name="packet">Packet to receive.</param>
    /// <remarks>Called by the receive path, under the stack's lock.</remarks>
    internal void ReceiveData(UdpPacket packet)
    {
        _rxBuffer.Enqueue(packet);
    }

    /// <summary>
    /// Closes the client and retires it. Unlike <see cref="Close"/>, which a
    /// client reopens by connecting again, disposal is final: every other
    /// member throws <see cref="ObjectDisposedException"/> afterwards.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
    }
}
