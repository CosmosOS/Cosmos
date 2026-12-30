// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Drivers.Pci.Network.Rtl8168;

/// <summary>
/// One chip revision: its name and what it needs. The PCI device id does not
/// tell the revisions apart (every PCI Express one answers to 0x8168), the
/// transmit configuration register does. The revisions and their needs are
/// those the BSD re(4) drivers know.
/// </summary>
internal readonly struct Rtl8168Chip
{
    /// <summary>Shift of the revision in the transmit configuration.</summary>
    private const int RevisionShift = 20;

    /// <summary>The bits that name a revision; the three left out number its steppings.</summary>
    private const uint RevisionMask = 0x7C8;

    /// <summary>The bits that name a revision of the PCI chips, which use the top one as well.</summary>
    private const uint PciRevisionMask = 0xFC8;

    /// <summary>The RTL8169SBL, a PCI chip numbered among the later ones, and the bits that name it.</summary>
    private const uint Revision8169Sbl = 0x7CC;

    /// <summary>The bits that tell the two layouts apart.</summary>
    private const uint FamilyMask = 0x700;

    /// <summary>The highest family of the PCI chips.</summary>
    private const uint LastPciFamily = 0x100;

    /// <summary>What every PCI revision needs.</summary>
    private const Rtl8168Traits Conventional = Rtl8168Traits.ResetsMac | Rtl8168Traits.PrefersLowMemory;

    /// <summary>What every PCI Express revision from the RTL8168C on needs.</summary>
    private const Rtl8168Traits Express = Rtl8168Traits.WakesPhy | Rtl8168Traits.StatisticsOff | Rtl8168Traits.SwitchesJumbo;

    /// <summary>The chip's name.</summary>
    public string Name { get; }

    /// <summary>What the revision needs.</summary>
    public Rtl8168Traits Traits { get; }

    private Rtl8168Chip(string name, Rtl8168Traits traits)
    {
        Name = name;
        Traits = traits;
    }

    /// <summary>The revision field of a transmit configuration, steppings included, as the log shows it.</summary>
    /// <param name="transmitConfig">The transmit configuration register's value.</param>
    public static uint RevisionOf(uint transmitConfig)
    {
        return transmitConfig >> RevisionShift;
    }

    /// <summary>Whether the revision needs <paramref name="trait"/>. Any context; allocation-free.</summary>
    /// <param name="trait">One trait.</param>
    public bool Has(Rtl8168Traits trait)
    {
        return (Traits & trait) != 0;
    }

    /// <summary>Names the chip a transmit configuration belongs to. Any context; allocation-free.</summary>
    /// <param name="transmitConfig">The transmit configuration register's value.</param>
    /// <param name="chip">The chip, when it is known.</param>
    /// <returns>False for a revision the driver does not know.</returns>
    public static bool TryIdentify(uint transmitConfig, out Rtl8168Chip chip)
    {
        uint revision = RevisionOf(transmitConfig);
        if ((revision & Revision8169Sbl) != Revision8169Sbl)
        {
            revision &= (revision & FamilyMask) <= LastPciFamily ? PciRevisionMask : RevisionMask;
        }
        else
        {
            revision = Revision8169Sbl;
        }

        Rtl8168Chip? known = revision switch
        {
            0x000 => new("RTL8169", Conventional),
            0x008 => new("RTL8169S", Conventional | Rtl8168Traits.ClearsPhyDsp),
            0x040 => new("RTL8110S", Conventional),
            0x100 => new("RTL8169SB", Conventional | Rtl8168Traits.WakesPhy),
            0x180 or 0x980 => new("RTL8169SC", Conventional | Rtl8168Traits.WakesPhy | Rtl8168Traits.SetsPciClock),
            Revision8169Sbl => new("RTL8169SBL", Conventional | Rtl8168Traits.WakesPhy),
            0x300 or 0x380 => new("RTL8168B", Rtl8168Traits.WakesPhy | Rtl8168Traits.StatisticsOff | Rtl8168Traits.PrefersLowMemory),
            0x3C0 => new("RTL8168C", Express | Rtl8168Traits.StopsOnRequest | Rtl8168Traits.WakesMac),
            0x3C8 => new("RTL8168CP", Express | Rtl8168Traits.StopsOnRequest),
            0x280 => new("RTL8168D", Express | Rtl8168Traits.StopsOnRequest | Rtl8168Traits.WakesPhyPower),
            0x288 => new("RTL8168DP", Express | Rtl8168Traits.WaitsForDoorbell),
            0x2C0 => new("RTL8168E", Express | Rtl8168Traits.StopsOnRequest | Rtl8168Traits.WakesPhyPower | Rtl8168Traits.JumboE),
            0x2C8 => new("RTL8168E-VL", Express | Rtl8168Traits.StopsOnRequest | Rtl8168Traits.WaitsForQueue | Rtl8168Traits.EarlyOff),
            0x480 => new("RTL8168F", Express | Rtl8168Traits.StopsOnRequest | Rtl8168Traits.WaitsForQueue | Rtl8168Traits.EarlyOff),
            0x488 => new("RTL8411", Express | Rtl8168Traits.StopsOnRequest | Rtl8168Traits.WaitsForQueue),
            0x4C0 => new("RTL8168G", Express | Rtl8168Traits.Gated),
            0x500 => new("RTL8168EP", Express | Rtl8168Traits.Gated),
            0x508 => new("RTL8168GU", Express | Rtl8168Traits.Gated),
            0x540 or 0x6C0 => new("RTL8168H", Express | Rtl8168Traits.Gated),
            0x548 => new("RTL8168FP", Express | Rtl8168Traits.Gated),
            0x5C8 => new("RTL8411B", Express | Rtl8168Traits.Gated),
            _ => null,
        };

        chip = known.GetValueOrDefault();
        return known.HasValue;
    }
}
