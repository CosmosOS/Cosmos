using System;
using System.Collections.Generic;
using System.Diagnostics;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network;

namespace Cosmos.Kernel.Tests.Network;

/// <summary>
/// A second network device for the multi-adapter DHCP cells and the scripted
/// TCP cells: registered beside the NIC the profile attached, it keeps a copy
/// of each frame the stack sends through it and carries none anywhere.
/// White-box: <see cref="INetworkDevice"/> is the stack's internal device
/// contract, which this suite reaches through InternalsVisibleTo.
/// </summary>
internal sealed class RecordingNetworkDevice : INetworkDevice
{
    public string Name { get; }

    public MacAddress MacAddress { get; }

    public bool LinkUp => true;

    public bool Ready => true;

    public PacketReceivedHandler? OnPacketReceived { get; set; }

    /// <summary>
    /// How many frames the stack handed to <see cref="Send"/>, read under the
    /// stack's lock, which every send holds.
    /// </summary>
    public int FramesSent
    {
        get
        {
            using (NetworkStackLock.Enter())
            {
                return Frames.Count;
            }
        }
    }

    /// <summary>
    /// A copy of each frame the stack handed to <see cref="Send"/>, in order.
    /// The stack sends under its lock, from the cell's thread or from the TCP
    /// timers' thread: a cell that may race the timers reads through
    /// <see cref="FramesSince"/>.
    /// </summary>
    public List<byte[]> Frames { get; } = [];

    /// <summary>When each frame of <see cref="Frames"/> was sent, a <see cref="Stopwatch"/> timestamp.</summary>
    private readonly List<long> _times = [];

    /// <summary>
    /// How many of the next frames to refuse, as a driver whose transmit ring
    /// is full does: <see cref="Send"/> returns false and keeps no copy.
    /// </summary>
    public int RefuseNext { get; set; }

    /// <summary>How many frames <see cref="Send"/> refused.</summary>
    public int Refused { get; private set; }

    /// <summary>
    /// Run with the array each time <see cref="Send"/> refuses a frame, under
    /// the stack's lock, which every send holds: a cell sees what the stack
    /// holds while the packet is still queued. It only reads and counts.
    /// </summary>
    public Action<byte[]>? Refusing { get; set; }

    /// <summary>
    /// Run with the copy of each frame <see cref="Send"/> took, under the
    /// stack's lock: a cell answers from it as a host on the link would.
    /// </summary>
    public Action<byte[]>? Taken { get; set; }

    /// <summary>
    /// While true, <see cref="Send"/> keeps each array it takes in
    /// <see cref="Arrays"/>. Set and read under the stack's lock.
    /// </summary>
    public bool KeepArrays { get; set; }

    /// <summary>
    /// The arrays themselves <see cref="Send"/> took while
    /// <see cref="KeepArrays"/> was set, not copies: a cell compares them by
    /// reference to see an array used for more than one frame.
    /// </summary>
    public List<byte[]> Arrays { get; } = [];

    /// <summary>
    /// How many bytes <see cref="Send"/> allocated to keep its copies of
    /// the frames, on the threads that called it: a cell that counts what a
    /// send allocates on its thread leaves them out.
    /// </summary>
    public long CopyBytes { get; private set; }

    public RecordingNetworkDevice(string name, MacAddress mac)
    {
        Name = name;
        MacAddress = mac;
    }

    public void Initialize()
    {
    }

    public void Enable()
    {
    }

    public void Disable()
    {
    }

    public bool Send(byte[] data, int length)
    {
        if (RefuseNext > 0)
        {
            RefuseNext--;
            Refused++;
            Refusing?.Invoke(data);
            return false;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames.Add(data.AsSpan(0, length).ToArray());
        _times.Add(Stopwatch.GetTimestamp());
        if (KeepArrays)
        {
            Arrays.Add(data);
        }

        CopyBytes += GC.GetAllocatedBytesForCurrentThread() - before;
        Taken?.Invoke(Frames[^1]);
        return true;
    }

    /// <summary>
    /// The frames sent from index <paramref name="start"/> on, with their
    /// timestamps, copied under the stack's lock, which every send holds.
    /// </summary>
    public List<(byte[] Frame, long Time)> FramesSince(int start)
    {
        using (NetworkStackLock.Enter())
        {
            List<(byte[] Frame, long Time)> frames = [];
            for (int i = start; i < Frames.Count; i++)
            {
                frames.Add((Frames[i], _times[i]));
            }

            return frames;
        }
    }
}
