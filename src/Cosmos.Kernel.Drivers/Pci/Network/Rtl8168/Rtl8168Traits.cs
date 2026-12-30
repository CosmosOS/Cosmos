// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Drivers.Pci.Network.Rtl8168;

/// <summary>
/// What a chip revision needs beyond the sequence all of them share: how it
/// wakes, how it stops and which mode bits it has.
/// </summary>
[Flags]
internal enum Rtl8168Traits
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>The PHY may have been powered down through its own registers.</summary>
    WakesPhy = 1 << 0,

    /// <summary>The PHY may have been powered down through <see cref="Rtl8168Registers.PhyPower"/> as well.</summary>
    WakesPhyPower = 1 << 1,

    /// <summary>The chip may be in deep sleep, which a pin ends.</summary>
    WakesMac = 1 << 2,

    /// <summary>A PCI chip, whose MAC takes a reset of its own.</summary>
    ResetsMac = 1 << 3,

    /// <summary>The first RTL8169S, whose PHY needs its DSP state cleared after a reset.</summary>
    ClearsPhyDsp = 1 << 4,

    /// <summary>An RTL8169SC, whose PCI clock is set up by the driver.</summary>
    SetsPciClock = 1 << 5,

    /// <summary>The MAC statistics are turned off in the descriptor command.</summary>
    StatisticsOff = 1 << 6,

    /// <summary>The engines stop on a request rather than on cleared enable bits.</summary>
    StopsOnRequest = 1 << 7,

    /// <summary>The transmit queue says when it is empty, which a stop waits for.</summary>
    WaitsForQueue = 1 << 8,

    /// <summary>The doorbell says when the queue is empty, which a stop waits for.</summary>
    WaitsForDoorbell = 1 << 9,

    /// <summary>The receiver's early mode is turned off, as on the RTL8168E-VL.</summary>
    EarlyOff = 1 << 10,

    /// <summary>The chip switches jumbo frames in its configuration registers.</summary>
    SwitchesJumbo = 1 << 11,

    /// <summary>An RTL8168E, whose jumbo switch has its own second bit.</summary>
    JumboE = 1 << 12,

    /// <summary>
    /// An RTL8168G or later: a gate keeps received frames out of the MAC
    /// until the driver opens it, and the engines are turned on after their
    /// configuration instead of before.
    /// </summary>
    Gated = 1 << 13,

    /// <summary>
    /// Long addresses go wrong on some boards with this revision, so it is
    /// given memory below 4 GiB as long as there is any.
    /// </summary>
    PrefersLowMemory = 1 << 14,
}
