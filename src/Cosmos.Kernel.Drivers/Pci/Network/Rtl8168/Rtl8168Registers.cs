// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Drivers.Pci.Network.Rtl8168;

/// <summary>
/// The register map of the RTL8169 and RTL8168 families as the driver and
/// its state use it: byte offsets into the register window, the bits of the
/// registers they program, and the descriptor bits. Every chip the driver
/// binds shares these offsets; what a revision adds is said where it does.
/// Constants only, no execution context.
/// </summary>
internal static class Rtl8168Registers
{
    /// <summary>The station address, six bytes (IDR0 to IDR5), loaded from the EEPROM or the fuses by a reset.</summary>
    public const ulong StationAddress = 0x00;

    /// <summary>The multicast hash filter's first half (MAR0).</summary>
    public const ulong MulticastFilterLow = 0x08;

    /// <summary>The multicast hash filter's second half (MAR4).</summary>
    public const ulong MulticastFilterHigh = 0x0C;

    /// <summary>The transmit ring's physical address, low half (TNPDS).</summary>
    public const ulong TransmitRingLow = 0x20;

    /// <summary>The transmit ring's physical address, high half.</summary>
    public const ulong TransmitRingHigh = 0x24;

    /// <summary>The command register, one byte.</summary>
    public const ulong Command = 0x37;

    /// <summary>The transmit doorbell, one byte (TPPoll).</summary>
    public const ulong TransmitPoll = 0x38;

    /// <summary>The interrupt mask, 16 bits: a set bit lets its cause interrupt.</summary>
    public const ulong InterruptMask = 0x3C;

    /// <summary>The interrupt status, 16 bits: a written one clears its cause.</summary>
    public const ulong InterruptStatus = 0x3E;

    /// <summary>The transmit configuration, which also holds the chip's revision.</summary>
    public const ulong TransmitConfig = 0x40;

    /// <summary>The receive configuration: the filter, the burst size and the early mode.</summary>
    public const ulong ReceiveConfig = 0x44;

    /// <summary>
    /// The count of frames the chip dropped for want of a descriptor; a write clears it. An RTL8168H
    /// leaves it at 0 whatever it drops: only <see cref="CauseNoDescriptor"/> tells there.
    /// </summary>
    public const ulong MissedFrames = 0x4C;

    /// <summary>The lock over the configuration registers, one byte (9346CR).</summary>
    public const ulong ConfigLock = 0x50;

    /// <summary>Configuration register 2, one byte.</summary>
    public const ulong Config2 = 0x53;

    /// <summary>Configuration register 3, one byte.</summary>
    public const ulong Config3 = 0x54;

    /// <summary>Configuration register 4, one byte.</summary>
    public const ulong Config4 = 0x55;

    /// <summary>Configuration register 5, one byte.</summary>
    public const ulong Config5 = 0x56;

    /// <summary>The timer interrupt's period; 0 turns it off.</summary>
    public const ulong TimerInterrupt = 0x58;

    /// <summary>The window onto the PHY's registers (PHYAR).</summary>
    public const ulong PhyAccess = 0x60;

    /// <summary>The link as the PHY resolved it, one byte (PHYStatus).</summary>
    public const ulong PhyStatus = 0x6C;

    /// <summary>One byte whose top bit says how to wake a sleeping RTL8168C (MACDBG).</summary>
    public const ulong MacDebug = 0x6D;

    /// <summary>The pin that wakes a sleeping RTL8168C, one byte (GPIO).</summary>
    public const ulong GeneralPurposePins = 0x6E;

    /// <summary>The PHY's power, one byte (PMCH), on the RTL8168D and RTL8168E.</summary>
    public const ulong PhyPower = 0x6F;

    /// <summary>The PCI clock setup of the RTL8169SC, which has no published description.</summary>
    public const ulong PciClockSetup = 0x7C;

    /// <summary>The MAC reset of the PCI chips, one byte.</summary>
    public const ulong MacReset = 0x82;

    /// <summary>The state of the internal FIFOs, one byte, from the RTL8168G on (MCU).</summary>
    public const ulong FifoState = 0xD3;

    /// <summary>The longest frame the receiver accepts, 16 bits, its checksum included.</summary>
    public const ulong ReceiveMaximum = 0xDA;

    /// <summary>The descriptor mode's command register, 16 bits (C+ Command).</summary>
    public const ulong DescriptorCommand = 0xE0;

    /// <summary>The interrupt moderation, 16 bits; 0 interrupts at each event.</summary>
    public const ulong InterruptModeration = 0xE2;

    /// <summary>The receive ring's physical address, low half (RDSAR).</summary>
    public const ulong ReceiveRingLow = 0xE4;

    /// <summary>The receive ring's physical address, high half.</summary>
    public const ulong ReceiveRingHigh = 0xE8;

    /// <summary>The transmit threshold, one byte: how much of a frame the FIFO holds before it leaves.</summary>
    public const ulong TransmitThreshold = 0xEC;

    /// <summary>The register holding the receive gate, from the RTL8168G on (MISC).</summary>
    public const ulong Miscellaneous = 0xF0;

    /// <summary>Bytes the window has to span.</summary>
    public const ulong WindowBytes = 0x100;

    /// <summary><see cref="Command"/>: the transmitter is on.</summary>
    public const byte CommandTransmit = 0x04;

    /// <summary><see cref="Command"/>: the receiver is on.</summary>
    public const byte CommandReceive = 0x08;

    /// <summary><see cref="Command"/>: resets the chip; reads as set until the reset is done.</summary>
    public const byte CommandReset = 0x10;

    /// <summary><see cref="Command"/>: asks the engines to stop at the end of the current frame.</summary>
    public const byte CommandStop = 0x80;

    /// <summary><see cref="TransmitPoll"/>: frames wait in the normal ring.</summary>
    public const byte TransmitPollNormal = 0x40;

    /// <summary>Cause: a frame was received.</summary>
    public const ushort CauseReceived = 0x0001;

    /// <summary>Cause: a frame was received with an error.</summary>
    public const ushort CauseReceiveError = 0x0002;

    /// <summary>Cause: a frame was sent.</summary>
    public const ushort CauseTransmitted = 0x0004;

    /// <summary>Cause: a frame could not be sent.</summary>
    public const ushort CauseTransmitError = 0x0008;

    /// <summary>Cause: a frame arrived and no receive descriptor was free.</summary>
    public const ushort CauseNoDescriptor = 0x0010;

    /// <summary>Cause: the link came up or went down.</summary>
    public const ushort CauseLinkChange = 0x0020;

    /// <summary>Cause: the receive FIFO overflowed.</summary>
    public const ushort CauseFifoOverflow = 0x0040;

    /// <summary>Cause: a transfer failed on the bus, after which the chip needs a reset.</summary>
    public const ushort CauseSystemError = 0x8000;

    /// <summary>Every cause, for clearing them; also what a function that is gone reads as.</summary>
    public const ushort AllCauses = 0xFFFF;

    /// <summary>The causes the driver takes an interrupt for.</summary>
    public const ushort EnabledCauses = CauseReceived | CauseReceiveError | CauseTransmitted | CauseTransmitError
        | CauseNoDescriptor | CauseLinkChange | CauseFifoOverflow | CauseSystemError;

    /// <summary><see cref="TransmitConfig"/>: bursts of up to 2 KiB on the bus.</summary>
    public const uint TransmitBurst = 0x00000700;

    /// <summary><see cref="TransmitConfig"/>: the standard gap between two frames.</summary>
    public const uint TransmitGap = 0x03000000;

    /// <summary><see cref="TransmitConfig"/>: the transmit queue is empty, on the chips with <see cref="Rtl8168Traits.WaitsForQueue"/>.</summary>
    public const uint TransmitQueueEmpty = 0x00000800;

    /// <summary><see cref="ReceiveConfig"/>: frames sent to the station address.</summary>
    public const uint ReceiveStation = 0x00000002;

    /// <summary><see cref="ReceiveConfig"/>: multicast frames the hash filter lets through.</summary>
    public const uint ReceiveMulticast = 0x00000004;

    /// <summary><see cref="ReceiveConfig"/>: broadcast frames.</summary>
    public const uint ReceiveBroadcast = 0x00000008;

    /// <summary><see cref="ReceiveConfig"/>: every bit that accepts a frame.</summary>
    public const uint ReceiveFilterMask = 0x0000000F;

    /// <summary><see cref="ReceiveConfig"/>: no FIFO threshold and bursts of any length.</summary>
    public const uint ReceiveBurst = 0x0000E700;

    /// <summary><see cref="ReceiveConfig"/>: the early mode off, on the RTL8168E-VL and RTL8168F.</summary>
    public const uint ReceiveEarlyOff = 0x00003800;

    /// <summary><see cref="ReceiveConfig"/>: the early mode off, from the RTL8168G on.</summary>
    public const uint ReceiveEarlyOffGated = 0x00000800;

    /// <summary>
    /// <see cref="InterruptModeration"/>: once an interrupt was raised, the next one for sent frames
    /// and the next one for received frames wait for four frames or one timer unit, which is 40 us at
    /// 1 Gb/s with <see cref="DescriptorStatisticsOff"/>.
    /// </summary>
    public const ushort ModerationShort = 0x1111;

    /// <summary><see cref="ConfigLock"/>: the configuration registers take writes.</summary>
    public const byte ConfigUnlocked = 0xC0;

    /// <summary><see cref="ConfigLock"/>: they do not.</summary>
    public const byte ConfigLocked = 0x00;

    /// <summary><see cref="Config2"/>: the chip's PCI bus runs at 66 MHz.</summary>
    public const byte Config2Bus66 = 0x01;

    /// <summary><see cref="Config2"/>: the function interrupts by MSI, which the kit does not deliver.</summary>
    public const byte Config2MessageInterrupt = 0x20;

    /// <summary><see cref="Config2"/>: the function may stop the link's reference clock (PCI Express).</summary>
    public const byte Config2ClockRequest = 0x80;

    /// <summary><see cref="Config3"/>: jumbo frames, first half of the switch, from the RTL8168C on.</summary>
    public const byte Config3Jumbo = 0x04;

    /// <summary><see cref="Config3"/>: wake on a link change or on a magic packet.</summary>
    public const byte Config3Wake = 0x30;

    /// <summary><see cref="Config4"/>: jumbo frames, second half of the switch, from the RTL8168C on.</summary>
    public const byte Config4Jumbo = 0x02;

    /// <summary><see cref="Config4"/>: the same half on the RTL8168E.</summary>
    public const byte Config4JumboE = 0x01;

    /// <summary><see cref="Config5"/>: the function may put the link to sleep (PCI Express).</summary>
    public const byte Config5LinkSleep = 0x01;

    /// <summary><see cref="Config5"/>: wake on broadcast, multicast or unicast frames, and the wake pin.</summary>
    public const byte Config5Wake = 0x72;

    /// <summary><see cref="DescriptorCommand"/>: descriptor mode of the transmitter, on the PCI chips.</summary>
    public const ushort DescriptorTransmit = 0x0001;

    /// <summary><see cref="DescriptorCommand"/>: descriptor mode of the receiver, on the PCI chips.</summary>
    public const ushort DescriptorReceive = 0x0002;

    /// <summary><see cref="DescriptorCommand"/>: several transfers per bus transaction.</summary>
    public const ushort DescriptorMultipleTransfers = 0x0008;

    /// <summary><see cref="DescriptorCommand"/>: addresses past 4 GiB, sent in two cycles, on the PCI chips.</summary>
    public const ushort DescriptorDualAddress = 0x0010;

    /// <summary><see cref="DescriptorCommand"/>: the MAC statistics off, with the low bit every known driver of the PCI Express chips sets beside it.</summary>
    public const ushort DescriptorStatisticsOff = 0x0081;

    /// <summary><see cref="PhyAccess"/>: set to write; reads as set once a read is done, and clear once a write is.</summary>
    public const uint PhyAccessFlag = 0x80000000;

    /// <summary><see cref="PhyAccess"/>: shift of the PHY register's number.</summary>
    public const int PhyAccessRegisterShift = 16;

    /// <summary><see cref="PhyAccess"/>: the register's value.</summary>
    public const uint PhyAccessValueMask = 0xFFFF;

    /// <summary><see cref="PhyStatus"/>: full duplex.</summary>
    public const byte PhyStatusFullDuplex = 0x01;

    /// <summary><see cref="PhyStatus"/>: the link is up.</summary>
    public const byte PhyStatusLinkUp = 0x02;

    /// <summary><see cref="PhyStatus"/>: 100 Mb/s.</summary>
    public const byte PhyStatus100 = 0x08;

    /// <summary><see cref="PhyStatus"/>: 1000 Mb/s.</summary>
    public const byte PhyStatus1000 = 0x10;

    /// <summary><see cref="MacDebug"/>: the chip sleeps in the state <see cref="GeneralPurposePins"/> wakes it from by a set pin.</summary>
    public const byte MacDebugAsleep = 0x80;

    /// <summary><see cref="GeneralPurposePins"/>: the wake pin.</summary>
    public const byte WakePin = 0x01;

    /// <summary><see cref="PhyPower"/>: the PHY has power.</summary>
    public const byte PhyPowerOn = 0x80;

    /// <summary><see cref="FifoState"/>: the transmit and the receive FIFO are both empty.</summary>
    public const byte FifosEmpty = 0x30;

    /// <summary><see cref="Miscellaneous"/>: the gate that keeps received frames out of the MAC, closed.</summary>
    public const uint ReceiveGateClosed = 0x00080000;

    /// <summary><see cref="TransmitThreshold"/>: a whole standard frame.</summary>
    public const byte TransmitThresholdFrame = 16;

    /// <summary>The PHY register selecting a register page.</summary>
    public const int PhyPage = 0x1F;

    /// <summary>The PHY register a PHY that was powered down wakes on a zero in.</summary>
    public const int PhyWake = 0x0E;

    /// <summary>The PHY register the first RTL8169S reads its DSP state from.</summary>
    public const int PhyDsp = 0x0B;

    /// <summary>The PHY's control register (IEEE 802.3, 22.2.4.1).</summary>
    public const int PhyControl = 0x00;

    /// <summary>What the PHY advertises for 10 and 100 Mb/s and for pause frames (IEEE 802.3, 28.2.4.1.3).</summary>
    public const int PhyAdvertisement = 0x04;

    /// <summary>What the PHY advertises for 1000 Mb/s (IEEE 802.3, 40.5.1.1).</summary>
    public const int PhyGigabitControl = 0x09;

    /// <summary><see cref="PhyControl"/>: starts the negotiation again.</summary>
    public const ushort PhyControlRestart = 0x0200;

    /// <summary><see cref="PhyControl"/>: the PHY is isolated from the MAC or powered down.</summary>
    public const ushort PhyControlOff = 0x0C00;

    /// <summary><see cref="PhyControl"/>: the PHY negotiates the link.</summary>
    public const ushort PhyControlNegotiate = 0x1000;

    /// <summary><see cref="PhyAdvertisement"/>: 10 and 100 Mb/s in both duplexes, and pause frames.</summary>
    public const ushort PhyAdvertiseAll = 0x0DE0;

    /// <summary><see cref="PhyGigabitControl"/>: 1000 Mb/s full duplex.</summary>
    public const ushort PhyAdvertiseGigabit = 0x0200;

    /// <summary>Descriptor: the chip owns it.</summary>
    public const uint DescriptorOwned = 0x80000000;

    /// <summary>Descriptor: the last one of its ring.</summary>
    public const uint DescriptorRingEnd = 0x40000000;

    /// <summary>Descriptor: it holds the frame's first byte and its last one.</summary>
    public const uint DescriptorWholeFrame = 0x30000000;

    /// <summary>Receive descriptor: the frame is damaged or was cut.</summary>
    public const uint DescriptorReceiveError = 0x00200000;

    /// <summary>Receive descriptor: the frame's length, its checksum included.</summary>
    public const uint DescriptorReceiveLength = 0x00003FFF;
}
