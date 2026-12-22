// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.HAL.DriverKit.Engine;

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// The network manager's consumer of the driver kit: every network
/// interface a kit driver publishes becomes a <see cref="KitNetworkDevice"/>
/// in the manager's table, and leaves it when withdrawn. A received frame
/// is copied into an array and handed to the stack's handler with interrupts
/// on: the stack serializes itself with <see cref="NetworkStackLock"/>, which
/// <see cref="NetworkStack.HandlePacket"/> takes, and a contended lock below
/// it blocks the worker as any wait does. A frame the stack's handler
/// throws on is dropped and logged here: the kit cancels a work item that
/// throws, which would stop the driver's receive path for good. Installed
/// by <see cref="NetworkManager.Initialize"/>, before the driver stage runs.
/// <para>
/// Contexts: <see cref="OnPublished"/> and <see cref="OnWithdrawn"/> run on
/// the kit worker in thread context; <see cref="OnReceive"/> needs thread
/// context too, since it allocates the copy or borrows it under the stack's
/// lock, which the kit's network drivers give it by delivering from a work
/// item; <see cref="OnLinkChanged"/>
/// runs in the driver's context and only writes a flag.
/// </para>
/// </summary>
internal sealed class KitNetworkConsumer : NetworkConsumer
{
    /// <summary>
    /// The arrays received TCP frames were copied into, kept for the next
    /// frame of the same length: four lengths, at most 6 KiB. A frame is out
    /// of them only while the stack handles it.
    /// </summary>
    private static readonly byte[]?[] s_keptFrames = new byte[4][];

    /// <summary>The slot <see cref="TakeBackFrame"/> fills next when every slot is taken.</summary>
    private static int s_nextReplaced;

    private KitNetworkDevice[] _adapters = [];

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The manager's table is full: the kit leaves the device unconsumed and the publishing probe fails, rather than binding an interface the ring never sees.</exception>
    public override void OnPublished(PublishedDevice device)
    {
        INetworkInterface network = (INetworkInterface)device.Device;
        KitNetworkDevice adapter = new(device, network);
        if (!NetworkManager.RegisterDevice(adapter))
        {
            throw new InvalidOperationException("the network manager's device table is full");
        }

        _adapters = [.. _adapters, adapter];
    }

    /// <inheritdoc/>
    public override void OnWithdrawn(PublishedDevice device)
    {
        KitNetworkDevice? adapter = Find(device);
        if (adapter is null)
        {
            return;
        }

        KitNetworkDevice[] current = _adapters;
        KitNetworkDevice[] adapters = new KitNetworkDevice[current.Length - 1];
        int kept = 0;
        for (int i = 0; i < current.Length; i++)
        {
            if (!ReferenceEquals(current[i], adapter))
            {
                adapters[kept++] = current[i];
            }
        }

        _adapters = adapters;
        NetworkManager.UnregisterDevice(adapter);
    }

    /// <inheritdoc/>
    public override void OnReceive(PublishedDevice device, ReadOnlySpan<byte> frame)
    {
        KitNetworkDevice? adapter = Find(device);
        if (adapter is null)
        {
            return;
        }

        // The stack installs its handler when an address is configured on
        // the device; until then the frame is dropped here, as the drivers
        // dropped it before.
        PacketReceivedHandler? handler = adapter.OnPacketReceived;
        if (handler is null)
        {
            return;
        }

        Deliver(frame, handler);
    }

    /// <summary>
    /// Copies a received frame into an array and hands it to the stack's
    /// handler. A TCP segment's frame is copied into a kept array of its
    /// exact length, taken back once the handler returned: the stack keeps
    /// no reference to a TCP frame (<see cref="NetworkStack.MayKeepFrame"/>),
    /// and reads the frame's length from the array's. The segments of one
    /// transfer come in a few lengths, the full one above all, which the
    /// peer's segment size sets: 1,514 bytes from a peer sending 1,460 byte
    /// segments, 1,494 from QEMU's user network. The lend, the handler and
    /// the return share one hold of the stack's lock, which the handler
    /// takes again: the lock blocks a contended thread, so a frame waits for
    /// the sending threads once, as it did when it took the lock only in the
    /// handler. Any other frame gets an array of its own, which a datagram
    /// queued for its client goes on reading. A frame the handler throws on
    /// is dropped and logged. Thread context.
    /// </summary>
    /// <param name="frame">The frame the driver received.</param>
    /// <param name="handler">The stack's receive handler.</param>
    internal static void Deliver(ReadOnlySpan<byte> frame, PacketReceivedHandler handler)
    {
        if (NetworkStack.MayKeepFrame(frame))
        {
            Hand(frame.ToArray(), handler);
            return;
        }

        using (NetworkStackLock.Enter())
        {
            byte[] copy = LendFrame(frame);
            Hand(copy, handler);
            TakeBackFrame(copy);
        }
    }

    /// <summary>Hands a received frame's array to the stack's handler, logging what it throws.</summary>
    /// <param name="copy">The array.</param>
    /// <param name="handler">The stack's receive handler.</param>
    private static void Hand(byte[] copy, PacketReceivedHandler handler)
    {
        try
        {
            handler(copy, copy.Length);
        }
        catch (Exception exception)
        {
            Log.WriteString("[NetworkManager] packet handler threw: ");
            Log.WriteString(exception.Message);
            Log.WriteString("\n");
        }
    }

    /// <summary>
    /// Copies a received TCP frame into a kept array of its length, or into
    /// a new one when none is kept. Under the stack's lock.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <returns>An array of the frame's length holding its bytes.</returns>
    private static byte[] LendFrame(ReadOnlySpan<byte> frame)
    {
        byte[]? copy = null;
        for (int i = 0; i < s_keptFrames.Length; i++)
        {
            if (s_keptFrames[i] is { } kept && kept.Length == frame.Length)
            {
                copy = kept;
                s_keptFrames[i] = null;
                break;
            }
        }

        copy ??= new byte[frame.Length];
        frame.CopyTo(copy);
        return copy;
    }

    /// <summary>
    /// Keeps an array <see cref="LendFrame"/> lent, in a free slot or, when
    /// none is free, in place of the one kept the longest. Under the stack's
    /// lock.
    /// </summary>
    /// <param name="frame">The array, which nothing reads any more.</param>
    private static void TakeBackFrame(byte[] frame)
    {
        for (int i = 0; i < s_keptFrames.Length; i++)
        {
            if (s_keptFrames[i] is null)
            {
                s_keptFrames[i] = frame;
                return;
            }
        }

        s_keptFrames[s_nextReplaced] = frame;
        s_nextReplaced = (s_nextReplaced + 1) % s_keptFrames.Length;
    }

    /// <inheritdoc/>
    public override void OnLinkChanged(PublishedDevice device, bool up)
    {
        Find(device)?.LinkUp = up;
    }

    /// <summary>The adapter of a published device, by reference: a scan of a copy-on-write array, allocation-free. Any context.</summary>
    private KitNetworkDevice? Find(PublishedDevice device)
    {
        KitNetworkDevice[] adapters = _adapters;
        for (int i = 0; i < adapters.Length; i++)
        {
            if (ReferenceEquals(adapters[i].Published, device))
            {
                return adapters[i];
            }
        }

        return null;
    }
}
