using System;
using System.Collections.Generic;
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

    /// <summary>How many frames the stack handed to <see cref="Send"/>.</summary>
    public int FramesSent => Frames.Count;

    /// <summary>A copy of each frame the stack handed to <see cref="Send"/>, in order.</summary>
    public List<byte[]> Frames { get; } = [];

    /// <summary>
    /// How many of the next frames to refuse, as a driver whose transmit ring
    /// is full does: <see cref="Send"/> returns false and keeps no copy.
    /// </summary>
    public int RefuseNext { get; set; }

    /// <summary>How many frames <see cref="Send"/> refused.</summary>
    public int Refused { get; private set; }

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
            return false;
        }

        Frames.Add(data.AsSpan(0, length).ToArray());
        return true;
    }
}
