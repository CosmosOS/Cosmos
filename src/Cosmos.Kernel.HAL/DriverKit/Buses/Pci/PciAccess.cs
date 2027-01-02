// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.HAL.DriverKit.Engine;
using Cosmos.Kernel.HAL.DriverKit.Interrupts;

namespace Cosmos.Kernel.HAL.DriverKit.Buses.Pci;

/// <summary>
/// The access object of a PCI node: the function's configuration space,
/// its sized base address registers, its capability list and the Command
/// register bits a driver turns on. Behind it, for the kit only, the bus
/// hooks: the function is quiesced before the first driver sees it (bus
/// mastering off, legacy line disabled, a firmware-enabled MSI-X masked
/// and disabled), quiesced again after each probe that did not bind, before
/// the probe's memory is freed, restored as it was described when nobody
/// binds, and quiesced once more after a binding is torn down. A bound
/// driver owns the state from its probe on and enables what it needs. For
/// a bridge it also carries the secondary and subordinate bus and, for a
/// hot-plug slot, the describe of the functions behind it with the kit's
/// one resource assignment. Any context and allocation-free except
/// <see cref="TryDescribeChild"/>, which is thread context and allocates
/// the description.
/// </summary>
[Experimental(Experimentals.DriverKitSeamDiagId)]
public sealed class PciAccess : INodeHooks
{
    /// <summary>Command register offset (PCI 3.0 6.2.2).</summary>
    private const ushort CommandOffset = 0x04;
    /// <summary>Status register offset.</summary>
    private const ushort StatusOffset = 0x06;
    /// <summary>Capabilities pointer offset of a type 0 or type 1 header.</summary>
    private const ushort CapabilityPointerOffset = 0x34;
    /// <summary>Offset of the next pointer within a capability header.</summary>
    private const ushort CapabilityNextOffset = 1;
    /// <summary>Mask clearing the two reserved low bits of a capability pointer.</summary>
    private const byte CapabilityPointerMask = 0xFC;
    /// <summary>Upper bound on capability list entries: the area 0x40..0xFF holds at most 48 dword-aligned ones.</summary>
    private const int MaxCapabilityEntries = 48;
    /// <summary>Highest header layout with a capabilities pointer at <see cref="CapabilityPointerOffset"/>.</summary>
    private const byte LastHeaderTypeWithCapabilityPointer = 1;
    /// <summary>Status bit 3: an interrupt is pending in the function, whatever Command's INTx disable bit says.</summary>
    private const ushort StatusInterrupt = 0x0008;
    /// <summary>Shift of Status in the dword it shares with Command.</summary>
    private const int StatusShift = 16;
    /// <summary>Status bit 4: a capabilities list is present.</summary>
    private const ushort StatusCapabilitiesList = 0x0010;

    /// <summary>Command bit 0: I/O space decode.</summary>
    private const ushort CommandIoSpace = 0x0001;
    /// <summary>Command bit 1: memory space decode.</summary>
    private const ushort CommandMemorySpace = 0x0002;
    /// <summary>Command bit 2: bus mastering.</summary>
    private const ushort CommandBusMaster = 0x0004;
    /// <summary>Command bit 10: INTx disabled.</summary>
    private const ushort CommandInterruptDisable = 0x0400;

    /// <summary>The MSI-X capability id.</summary>
    private const byte MsiXCapabilityId = 0x11;
    /// <summary>Offset of Message Control within the MSI-X capability.</summary>
    private const ushort MsiXMessageControlOffset = 0x02;
    /// <summary>Message Control bit 15: MSI-X enable.</summary>
    private const ushort MsiXEnable = 0x8000;
    /// <summary>Message Control bit 14: function mask.</summary>
    private const ushort MsiXFunctionMask = 0x4000;
    /// <summary>Message Control bits 10:0: table size minus one.</summary>
    private const ushort MsiXTableSizeMask = 0x07FF;

    /// <summary>Header layout of a PCI-to-PCI bridge.</summary>
    private const byte BridgeHeaderType = 1;
    /// <summary>Secondary bus number offset of a type 1 header.</summary>
    private const ushort SecondaryBusOffset = 0x19;
    /// <summary>Subordinate bus number offset of a type 1 header.</summary>
    private const ushort SubordinateBusOffset = 0x1A;
    /// <summary>The PCI Express capability id.</summary>
    private const byte ExpressCapabilityId = 0x10;
    /// <summary>Offset of PCI Express Capabilities within the capability.</summary>
    private const ushort ExpressCapabilitiesOffset = 0x02;
    /// <summary>Shift down to the Device/Port Type field (bits 7:4) of PCI Express Capabilities.</summary>
    private const int ExpressPortTypeShift = 4;
    /// <summary>Mask of the Device/Port Type field after shifting.</summary>
    private const int ExpressPortTypeMask = 0xF;
    /// <summary>Device/Port Type of a root port.</summary>
    private const int ExpressRootPort = 4;
    /// <summary>Device/Port Type of a switch's downstream port.</summary>
    private const int ExpressDownstreamPort = 6;
    /// <summary>PCI Express Capabilities bit 8: Slot Implemented.</summary>
    private const ushort ExpressSlotImplemented = 0x0100;
    /// <summary>Offset of Slot Capabilities within the capability.</summary>
    private const ushort ExpressSlotCapabilitiesOffset = 0x14;
    /// <summary>Slot Capabilities bit 6: Hot-Plug Capable.</summary>
    private const uint ExpressSlotHotPlugCapable = 0x40;

    private readonly ushort _segment;
    private readonly byte _lastBus;
    private readonly byte _headerType;
    private readonly PciBar[] _bars;
    private readonly byte _msiXCapability;
    private readonly PciLineRouting? _lineRouting;
    private PciBridgeWindows? _childWindows;
    private ushort _savedCommand;
    private ushort _savedMessageControl;
    private bool _hasSnapshot;

    /// <summary>The six base address registers as the kit sized them (and, behind a hot-plug slot, placed them); the resource at the same index is the mappable form.</summary>
    public ReadOnlySpan<PciBar> Bars => _bars;

    /// <summary>
    /// The interrupt line register at 0x3C as firmware wrote it, read at
    /// describe time: an input of the 8259, not the one the function's line
    /// arrives on, which <see cref="InterruptSource.Describe"/> names.
    /// </summary>
    public byte InterruptLine { get; }

    /// <summary>The interrupt pin register at 0x3D, read at describe time: 0 for none, 1 to 4 for INTA to INTD.</summary>
    public byte InterruptPin { get; }

    /// <summary>True when the function has an MSI-X capability.</summary>
    public bool IsMsiXCapable => _msiXCapability != 0;

    /// <summary>The MSI-X table size (Message Control's table size plus one), or 0 without the capability.</summary>
    public int MessageInterruptCount { get; }

    /// <summary>
    /// The secondary bus number of a type 1 header (a PCI-to-PCI bridge, a
    /// root port), read live; 0 for any other header type. Any context;
    /// allocation-free.
    /// </summary>
    public byte SecondaryBus => _headerType == BridgeHeaderType ? ReadConfig8(SecondaryBusOffset) : (byte)0;

    /// <summary>
    /// The subordinate bus number of a type 1 header (a PCI-to-PCI bridge,
    /// a root port): the highest bus behind it, read live; 0 for any other
    /// header type. Any context; allocation-free.
    /// </summary>
    public byte SubordinateBus => _headerType == BridgeHeaderType ? ReadConfig8(SubordinateBusOffset) : (byte)0;

    /// <summary>
    /// True for a PCI Express root port or downstream port that implements
    /// a hot-plug capable slot: the host driver does not walk its secondary
    /// bus, the port driver does. Decided once at describe time. Any
    /// context; allocation-free.
    /// </summary>
    public bool IsHotPlugSlot { get; }

    /// <summary>The MSI-X table the kit programs for the function's message interrupt sources; null without the capability.</summary>
    internal PciMessageTable? MessageTable { get; }

    /// <summary>The mechanism the function is reached through.</summary>
    internal PciConfigSpace ConfigSpace { get; }

    /// <summary>True while Command keeps the function off its legacy line; never on a function older than PCI 2.3, which lacks the bit. Any context; allocation-free.</summary>
    internal bool IsInterruptDisabled => (ReadConfig16(CommandOffset) & CommandInterruptDisable) != 0;

    /// <summary>True while the function asserts its legacy line: an interrupt pending and the line not disabled. Any context; allocation-free.</summary>
    internal bool IsAssertingInterrupt
    {
        get
        {
            uint registers = ReadConfig32(CommandOffset);
            return ((registers >> StatusShift) & StatusInterrupt) != 0 && (registers & CommandInterruptDisable) == 0;
        }
    }

    /// <summary>The bus number.</summary>
    internal byte Bus { get; }

    /// <summary>The device number.</summary>
    internal byte Device { get; }

    /// <summary>The function number.</summary>
    internal byte Function { get; }

    internal PciAccess(PciConfigSpace configSpace, ushort segment, byte lastBus, byte bus, byte device, byte function, byte headerType, PciBar[] bars, byte interruptLine, byte interruptPin, PciLineRouting? lineRouting)
    {
        _lineRouting = lineRouting;
        ConfigSpace = configSpace;
        _segment = segment;
        _lastBus = lastBus;
        Bus = bus;
        Device = device;
        Function = function;
        _headerType = headerType;
        _bars = bars;
        InterruptLine = interruptLine;
        InterruptPin = interruptPin;
        _msiXCapability = FindCapability(MsiXCapabilityId);
        MessageInterruptCount = _msiXCapability == 0
            ? 0
            : (ReadConfig16((ushort)(_msiXCapability + MsiXMessageControlOffset)) & MsiXTableSizeMask) + 1;
        MessageTable = _msiXCapability == 0
            ? null
            : new PciMessageTable(this, _msiXCapability, MessageInterruptCount);
        IsHotPlugSlot = headerType == BridgeHeaderType && ReadIsHotPlugSlot();
    }

    /// <summary>Reads one byte of this function's configuration space. Any context; allocation-free.</summary>
    /// <param name="offset">The register offset.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is past the mechanism's size (256 for the port mechanism, 4096 for ECAM).</exception>
    public byte ReadConfig8(ushort offset)
    {
        ThrowIfOutOfRange(offset, sizeof(byte));
        return ConfigSpace.Read8(Bus, Device, Function, offset);
    }

    /// <summary>Reads one word of this function's configuration space. Any context; allocation-free.</summary>
    /// <param name="offset">The register offset, even.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is odd or past the mechanism's size.</exception>
    public ushort ReadConfig16(ushort offset)
    {
        ThrowIfOutOfRange(offset, sizeof(ushort));
        return ConfigSpace.Read16(Bus, Device, Function, offset);
    }

    /// <summary>Reads one dword of this function's configuration space. Any context; allocation-free.</summary>
    /// <param name="offset">The register offset, dword aligned.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is not dword aligned or past the mechanism's size.</exception>
    public uint ReadConfig32(ushort offset)
    {
        ThrowIfOutOfRange(offset, sizeof(uint));
        return ConfigSpace.Read32(Bus, Device, Function, offset);
    }

    /// <summary>Writes one byte of this function's configuration space. Any context; allocation-free.</summary>
    /// <param name="offset">The register offset.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is past the mechanism's size.</exception>
    public void WriteConfig8(ushort offset, byte value)
    {
        ThrowIfOutOfRange(offset, sizeof(byte));
        ConfigSpace.Write8(Bus, Device, Function, offset, value);
    }

    /// <summary>Writes one word of this function's configuration space. Any context; allocation-free.</summary>
    /// <param name="offset">The register offset, even.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is odd or past the mechanism's size.</exception>
    public void WriteConfig16(ushort offset, ushort value)
    {
        ThrowIfOutOfRange(offset, sizeof(ushort));
        ConfigSpace.Write16(Bus, Device, Function, offset, value);
    }

    /// <summary>Writes one dword of this function's configuration space. Any context; allocation-free.</summary>
    /// <param name="offset">The register offset, dword aligned.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is not dword aligned or past the mechanism's size.</exception>
    public void WriteConfig32(ushort offset, uint value)
    {
        ThrowIfOutOfRange(offset, sizeof(uint));
        ConfigSpace.Write32(Bus, Device, Function, offset, value);
    }

    /// <summary>
    /// Walks the capability list for <paramref name="capabilityId"/>: from
    /// the capabilities pointer, or from the entry after
    /// <paramref name="after"/> to find the next one of the same id. The
    /// walk is bounded to 48 entries, so a malformed list ends. Any
    /// context; allocation-free.
    /// </summary>
    /// <param name="capabilityId">The capability id to look for.</param>
    /// <param name="after">The offset of a capability the walk starts after, or 0 for the head of the list.</param>
    /// <returns>The capability's offset, or 0 when absent.</returns>
    public byte FindCapability(byte capabilityId, byte after = 0)
    {
        if (_headerType > LastHeaderTypeWithCapabilityPointer)
        {
            return 0;
        }

        if ((ReadConfig16(StatusOffset) & StatusCapabilitiesList) == 0)
        {
            return 0;
        }

        ushort pointer = after == 0 ? CapabilityPointerOffset : (ushort)(after + CapabilityNextOffset);
        byte offset = (byte)(ReadConfig8(pointer) & CapabilityPointerMask);
        for (int i = 0; offset != 0 && i < MaxCapabilityEntries; i++)
        {
            if (ReadConfig8(offset) == capabilityId)
            {
                return offset;
            }

            offset = (byte)(ReadConfig8((ushort)(offset + CapabilityNextOffset)) & CapabilityPointerMask);
        }

        return 0;
    }

    /// <summary>
    /// Reads a function on this bridge's secondary bus and builds what the
    /// bridge's driver publishes for it, exactly as the host's
    /// <see cref="PciHostAccess.TryDescribeFunction"/> does; with
    /// <paramref name="assignResources"/>, every implemented base address
    /// register firmware or the kit did not assign is placed inside the
    /// bridge's windows, the registers written and the function's memory
    /// (and I/O when a port range was placed) decoding enabled. Describing
    /// function 0 starts a new placement pass over the bridge's windows,
    /// above every register firmware assigned to the device's other
    /// functions; functions 1 to 7 continue above it. Thread context;
    /// allocates the description.
    /// </summary>
    /// <param name="device">The device on the secondary bus, 0 to 31.</param>
    /// <param name="function">The function, 0 to 7.</param>
    /// <param name="assignResources">True to place the function's unassigned registers inside the bridge's windows.</param>
    /// <param name="description">What to publish; default when nothing was described.</param>
    /// <returns>
    /// False when this is not a type 1 header, when <see cref="SecondaryBus"/>
    /// is 0, at most this function's own bus, or above the host's last bus,
    /// or when the vendor id reads 0xFFFF or 0x0000 (an empty or powered-off
    /// slot).
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The device or function number is too large.</exception>
    /// <exception cref="InvalidOperationException">The caller is an interrupt handler.</exception>
    public bool TryDescribeChild(byte device, byte function, bool assignResources, out PciFunctionDescription description)
    {
        InterruptContextGuard.ThrowIfInHandler(nameof(TryDescribeChild));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(device, PciConfigSpace.MaxDevice);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(function, PciConfigSpace.MaxFunction);
        byte bus = SecondaryBus;
        if (_headerType != BridgeHeaderType || bus == 0 || bus <= Bus || bus > _lastBus)
        {
            description = default;
            return false;
        }

        PciBridgeWindows? windows = null;
        if (assignResources)
        {
            if (function == 0 || _childWindows is null)
            {
                _childWindows = PciBridgeWindows.Read(this);
                PciFunctionDescriber.NoteOtherFunctions(ConfigSpace, bus, device, function, _childWindows);
            }

            windows = _childWindows;
        }

        return PciFunctionDescriber.TryDescribe(ConfigSpace, _segment, _lastBus, bus, device, function, windows, _lineRouting, out description);
    }

    /// <summary>Turns bus mastering on or off: a read-modify-write of Command under the mechanism's lock. Any context; allocation-free.</summary>
    /// <param name="enable">True to let the function initiate DMA.</param>
    public void EnableBusMastering(bool enable)
    {
        UpdateCommand(CommandBusMaster, enable);
    }

    /// <summary>Turns memory space decoding on or off: a read-modify-write of Command under the mechanism's lock. Any context; allocation-free.</summary>
    /// <param name="enable">True to let the function decode its memory windows.</param>
    public void EnableMemorySpace(bool enable)
    {
        UpdateCommand(CommandMemorySpace, enable);
    }

    /// <summary>Turns I/O space decoding on or off: a read-modify-write of Command under the mechanism's lock. Any context; allocation-free.</summary>
    /// <param name="enable">True to let the function decode its port ranges.</param>
    public void EnableIoSpace(bool enable)
    {
        UpdateCommand(CommandIoSpace, enable);
    }

    /// <summary>Sets or clears Command's INTx disable bit, for the line source. Any context; allocation-free.</summary>
    /// <param name="disable">True to keep the function off its legacy line.</param>
    internal void SetInterruptDisable(bool disable)
    {
        UpdateCommand(CommandInterruptDisable, disable);
    }

    /// <summary>
    /// Snapshots Command and, with the capability, MSI-X Message Control
    /// the first time it runs (the snapshot is firmware's state; a later
    /// call, after a probe changed the registers, keeps it), then turns bus
    /// mastering off, disables the legacy line and, when MSI-X is enabled,
    /// disables it with the function mask set. Worker only, from the bus
    /// hooks.
    /// </summary>
    internal void Quiesce()
    {
        using (ConfigSpace.AcquireLock())
        {
            ushort command = ConfigSpace.Read16(Bus, Device, Function, CommandOffset);
            ushort messageControl = 0;
            if (_msiXCapability != 0)
            {
                messageControl = ConfigSpace.Read16(Bus, Device, Function, MessageControlOffset());
            }

            if (!_hasSnapshot)
            {
                _savedCommand = command;
                _savedMessageControl = messageControl;
                _hasSnapshot = true;
            }

            ConfigSpace.Write16(Bus, Device, Function, CommandOffset, (ushort)((command & ~CommandBusMaster) | CommandInterruptDisable));
            if (_msiXCapability != 0 && (messageControl & MsiXEnable) != 0)
            {
                ConfigSpace.Write16(Bus, Device, Function, MessageControlOffset(), (ushort)((messageControl & ~MsiXEnable) | MsiXFunctionMask));
            }
        }
    }

    /// <summary>
    /// Writes the snapshot <see cref="Quiesce"/> took back: Command, then
    /// Message Control. The legacy line stays disabled, as the description
    /// left it. Nothing without a snapshot. Worker only, from the bus hooks.
    /// </summary>
    internal void Restore()
    {
        using (ConfigSpace.AcquireLock())
        {
            if (!_hasSnapshot)
            {
                return;
            }

            ConfigSpace.Write16(Bus, Device, Function, CommandOffset, _savedCommand);
            if (_msiXCapability != 0)
            {
                ConfigSpace.Write16(Bus, Device, Function, MessageControlOffset(), _savedMessageControl);
            }
        }
    }

    /// <inheritdoc/>
    void INodeHooks.BeforeFirstOffer()
    {
        Quiesce();
    }

    /// <inheritdoc/>
    void INodeHooks.AfterOfferDeclined()
    {
        Quiesce();
    }

    /// <inheritdoc/>
    void INodeHooks.AfterUnbound()
    {
        Restore();
    }

    /// <inheritdoc/>
    void INodeHooks.AfterTeardown(bool hardwarePresent)
    {
        if (hardwarePresent)
        {
            Quiesce();
        }
    }

    /// <summary>
    /// Decides whether this type 1 header is a PCI Express root port or
    /// downstream port with an implemented, hot-plug capable slot. From the
    /// constructor, once.
    /// </summary>
    private bool ReadIsHotPlugSlot()
    {
        byte express = FindCapability(ExpressCapabilityId);
        if (express == 0)
        {
            return false;
        }

        ushort capabilities = ReadConfig16((ushort)(express + ExpressCapabilitiesOffset));
        int portType = (capabilities >> ExpressPortTypeShift) & ExpressPortTypeMask;
        if (portType != ExpressRootPort && portType != ExpressDownstreamPort)
        {
            return false;
        }

        if ((capabilities & ExpressSlotImplemented) == 0)
        {
            return false;
        }

        uint slotCapabilities = ReadConfig32((ushort)(express + ExpressSlotCapabilitiesOffset));
        return (slotCapabilities & ExpressSlotHotPlugCapable) != 0;
    }

    private ushort MessageControlOffset()
    {
        return (ushort)(_msiXCapability + MsiXMessageControlOffset);
    }

    private void UpdateCommand(ushort bits, bool set)
    {
        using (ConfigSpace.AcquireLock())
        {
            ushort command = ConfigSpace.Read16(Bus, Device, Function, CommandOffset);
            command = set ? (ushort)(command | bits) : (ushort)(command & ~bits);
            ConfigSpace.Write16(Bus, Device, Function, CommandOffset, command);
        }
    }

    /// <summary>Refuses an access the mechanism does not reach or the register does not align to.</summary>
    private void ThrowIfOutOfRange(ushort offset, int size)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + size, ConfigSpace.Size, nameof(offset));
        if ((offset & (size - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "A configuration register is read at its natural alignment.");
        }
    }
}
