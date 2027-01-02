// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.Core;
using Cosmos.Kernel.Core.IO;

namespace Cosmos.Kernel.Core.X64.Cpu;

/// <summary>
/// I/O APIC (Advanced Programmable Interrupt Controller) driver.
/// Routes external interrupts (IRQs) to Local APICs. A machine has one or
/// several, and each serves a range of global system interrupts (GSIs) from
/// the base the MADT gives it: the first usually takes 0 to 23, the ISA lines
/// and the chipset's own functions, and the next ones the PCI Express ports.
/// </summary>
public static class IoApic
{
    // I/O APIC register select (write to select register)
    private const uint IOREGSEL = 0x00;
    // I/O APIC register data (read/write selected register)
    private const uint IOWIN = 0x10;

    // I/O APIC registers (accessed via IOREGSEL/IOWIN)
    private const byte IOAPIC_ID = 0x00;
    private const byte IOAPIC_VER = 0x01;
    private const byte IOAPIC_ARB = 0x02;
    private const byte IOAPIC_REDTBL = 0x10;  // Redirection table starts here (2 registers per entry)

    // Redirection entry flags
    private const ulong MASKED = 1UL << 16;           // Interrupt masked
    private const ulong LEVEL_TRIGGERED = 1UL << 15;  // Level (vs Edge) triggered
    private const ulong ACTIVE_LOW = 1UL << 13;       // Active low (vs high)
    private const ulong LOGICAL_DEST = 1UL << 11;     // Logical (vs Physical) destination mode

    /// <summary>The I/O APICs the kernel keeps, as many as the MADT parser does.</summary>
    private const int MaxChips = 16;
    /// <summary>Redirection entries a chip can have: an 8-bit register index from 0x10, two registers each.</summary>
    private const uint MaxEntries = 120;
    /// <summary>What a register reads when nothing answers at the address.</summary>
    private const uint NoChip = 0xFFFFFFFF;

    /// <summary>One I/O APIC.</summary>
    private sealed class Chip
    {
        /// <summary>The physical address of its registers.</summary>
        public required ulong BaseAddress { get; init; }
        /// <summary>The GSI of its first entry.</summary>
        public required uint GsiBase { get; init; }
        /// <summary>How many entries, so how many GSIs, it has.</summary>
        public uint EntryCount { get; set; }
        /// <summary>The entries <see cref="TryRouteGsi"/> programmed, until <see cref="ReleaseGsi"/>.</summary>
        public bool[] Claimed { get; set; } = [];
    }

    private static Chip?[]? s_chips;
    private static int s_chipCount;

    /// <summary>
    /// Gets whether at least one I/O APIC is initialized.
    /// </summary>
    public static bool IsInitialized => s_chipCount != 0;

    /// <summary>One past the highest GSI an I/O APIC serves; 0 without one.</summary>
    internal static uint GsiLimit
    {
        get
        {
            uint limit = 0;
            for (int i = 0; i < s_chipCount; i++)
            {
                if (s_chips?[i] is Chip chip)
                {
                    limit = Math.Max(limit, chip.GsiBase + chip.EntryCount);
                }
            }

            return limit;
        }
    }

    /// <summary>
    /// Initializes one I/O APIC with information from MADT, every entry
    /// masked. Called once for each the table lists.
    /// </summary>
    /// <param name="info">I/O APIC info from MADT.</param>
    public static void Initialize(IoApicInfo info)
    {
        s_chips ??= new Chip?[MaxChips];
        if (s_chipCount == MaxChips)
        {
            return;
        }

        Serial.Write("[IOAPIC] Initializing at 0x", info.Address.ToString("X"), "\n");
        Serial.Write("[IOAPIC] GSI base: ", info.GsiBase, "\n");

        Chip chip = new() { BaseAddress = info.Address, GsiBase = info.GsiBase };

        // Read I/O APIC ID and version
        uint id = Read(chip, IOAPIC_ID);
        uint version = Read(chip, IOAPIC_VER);
        if (version == NoChip)
        {
            Serial.Write("[IOAPIC] WARNING: nothing answers there, ignored\n");
            return;
        }

        chip.EntryCount = Math.Min(((version >> 16) & 0xFF) + 1, MaxEntries);
        chip.Claimed = new bool[chip.EntryCount];

        Serial.Write("[IOAPIC] ID: ", (id >> 24) & 0xF, "\n");
        Serial.Write("[IOAPIC] Version: ", version & 0xFF, "\n");
        Serial.Write("[IOAPIC] Max redirection entries: ", chip.EntryCount, "\n");

        // Mask all interrupts initially
        for (uint i = 0; i < chip.EntryCount; i++)
        {
            WriteRedirectionEntry(chip, i, MASKED);
        }

        s_chips[s_chipCount++] = chip;
        Serial.Write("[IOAPIC] Initialization complete\n");
    }

    /// <summary>
    /// Routes a GSI to a vector, unmasked, and claims its entry until
    /// <see cref="ReleaseGsi"/>. Same rules as <see cref="MaskIrq"/>.
    /// </summary>
    /// <param name="gsi">The global system interrupt.</param>
    /// <param name="vector">The interrupt vector (32-255).</param>
    /// <param name="targetApicId">The target Local APIC ID.</param>
    /// <param name="levelTriggered">True for a level-triggered input.</param>
    /// <param name="activeLow">True when the input is asserted low.</param>
    /// <returns>False when no I/O APIC serves the GSI or its entry is claimed.</returns>
    internal static bool TryRouteGsi(uint gsi, byte vector, byte targetApicId, bool levelTriggered, bool activeLow)
    {
        if (!TryLocate(gsi, out Chip? chip, out uint index) || chip.Claimed[index])
        {
            return false;
        }

        chip.Claimed[index] = true;
        WriteRedirectionEntry(chip, index, MakeEntry(vector, targetApicId, levelTriggered, activeLow, masked: false));
        return true;
    }

    /// <summary>Masks a GSI <see cref="TryRouteGsi"/> routed and gives its entry back. Same rules as <see cref="MaskIrq"/>.</summary>
    /// <param name="gsi">The global system interrupt.</param>
    internal static void ReleaseGsi(uint gsi)
    {
        if (!TryLocate(gsi, out Chip? chip, out uint index) || !chip.Claimed[index])
        {
            return;
        }

        WriteRedirectionEntry(chip, index, MASKED);
        chip.Claimed[index] = false;
    }

    /// <summary>True while <see cref="TryRouteGsi"/> holds the entry of a GSI. Any context.</summary>
    /// <param name="gsi">The global system interrupt.</param>
    internal static bool IsGsiClaimed(uint gsi)
    {
        return TryLocate(gsi, out Chip? chip, out uint index) && chip.Claimed[index];
    }

    /// <summary>
    /// Routes an IRQ to a specific interrupt vector on a target APIC.
    /// </summary>
    /// <param name="irq">The ISA IRQ number (0-15).</param>
    /// <param name="vector">The interrupt vector (32-255).</param>
    /// <param name="targetApicId">The target Local APIC ID.</param>
    /// <param name="override">Optional IRQ override from MADT.</param>
    /// <param name="startMasked">If true, the IRQ starts masked and must be explicitly unmasked.</param>
    public static void RouteIrq(byte irq, byte vector, byte targetApicId, IrqOverride? @override = null, bool startMasked = false)
    {
        uint gsi = irq;
        bool activeLow = false;
        bool levelTriggered = false;

        if (@override.HasValue)
        {
            gsi = @override.Value.Gsi;
            activeLow = @override.Value.IsActiveLow;
            levelTriggered = @override.Value.IsLevelTriggered;
        }

        if (TryLocate(gsi, out Chip? chip, out uint index))
        {
            WriteRedirectionEntry(chip, index, MakeEntry(vector, targetApicId, levelTriggered, activeLow, startMasked));
        }
    }

    /// <summary>Finds the chip that serves a GSI and its entry there.</summary>
    /// <returns>False when no I/O APIC serves the GSI.</returns>
    private static bool TryLocate(uint gsi, [NotNullWhen(true)] out Chip? chip, out uint index)
    {
        for (int i = 0; i < s_chipCount; i++)
        {
            chip = s_chips?[i];
            if (chip is not null && gsi >= chip.GsiBase && gsi - chip.GsiBase < chip.EntryCount)
            {
                index = gsi - chip.GsiBase;
                return true;
            }
        }

        chip = null;
        index = 0;
        return false;
    }

    /// <summary>A redirection entry: fixed delivery to one Local APIC, in physical mode.</summary>
    private static ulong MakeEntry(byte vector, byte targetApicId, bool levelTriggered, bool activeLow, bool masked)
    {
        ulong entry = vector | ((ulong)targetApicId << 56);
        if (activeLow)
        {
            entry |= ACTIVE_LOW;
        }

        if (levelTriggered)
        {
            entry |= LEVEL_TRIGGERED;
        }

        if (masked)
        {
            entry |= MASKED;
        }

        return entry;
    }

    /// <summary>
    /// Writes a 64-bit redirection table entry, the destination first: the
    /// low half unmasks, and a line already asserted is delivered at once.
    /// </summary>
    private static void WriteRedirectionEntry(Chip chip, uint index, ulong entry)
    {
        byte regLow = (byte)(IOAPIC_REDTBL + index * 2);
        byte regHigh = (byte)(regLow + 1);

        Write(chip, regHigh, (uint)(entry >> 32));
        Write(chip, regLow, (uint)(entry & 0xFFFFFFFF));
    }

    /// <summary>
    /// Reads a 64-bit redirection table entry.
    /// </summary>
    private static ulong ReadRedirectionEntry(Chip chip, uint index)
    {
        byte regLow = (byte)(IOAPIC_REDTBL + index * 2);
        byte regHigh = (byte)(regLow + 1);

        uint low = Read(chip, regLow);
        uint high = Read(chip, regHigh);

        return low | ((ulong)high << 32);
    }

    /// <summary>
    /// Reads the redirection entry for an IRQ (public for debugging).
    /// </summary>
    public static ulong GetRedirectionEntry(byte irq)
    {
        return TryLocate(irq, out Chip? chip, out uint index) ? ReadRedirectionEntry(chip, index) : 0;
    }

    /// <summary>
    /// Masks (disables) a global system interrupt at the I/O APIC level.
    /// The caller resolves an ISA IRQ to its GSI first (the MADT override)
    /// and holds interrupts disabled: the register pair below shares the
    /// IOREGSEL latch with every other caller.
    /// </summary>
    /// <param name="gsi">The global system interrupt.</param>
    public static void MaskIrq(uint gsi)
    {
        if (TryLocate(gsi, out Chip? chip, out uint index))
        {
            WriteRedirectionEntry(chip, index, ReadRedirectionEntry(chip, index) | MASKED);
        }
    }

    /// <summary>
    /// Unmasks (enables) a global system interrupt at the I/O APIC level.
    /// Same rules as <see cref="MaskIrq"/>.
    /// </summary>
    /// <param name="gsi">The global system interrupt.</param>
    public static void UnmaskIrq(uint gsi)
    {
        if (TryLocate(gsi, out Chip? chip, out uint index))
        {
            WriteRedirectionEntry(chip, index, ReadRedirectionEntry(chip, index) & ~MASKED);
        }
    }

    /// <summary>
    /// Reads from an I/O APIC register.
    /// </summary>
    private static uint Read(Chip chip, byte reg)
    {
        Native.MMIO.Write32(chip.BaseAddress + IOREGSEL, reg);
        return Native.MMIO.Read32(chip.BaseAddress + IOWIN);
    }

    /// <summary>
    /// Writes to an I/O APIC register.
    /// </summary>
    private static void Write(Chip chip, byte reg, uint value)
    {
        Native.MMIO.Write32(chip.BaseAddress + IOREGSEL, reg);
        Native.MMIO.Write32(chip.BaseAddress + IOWIN, value);
    }
}
