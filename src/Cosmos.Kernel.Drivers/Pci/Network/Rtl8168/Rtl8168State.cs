// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using System.Runtime.InteropServices;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.HAL.DriverKit;
using Cosmos.Kernel.HAL.DriverKit.Interrupts;
using Cosmos.Kernel.HAL.DriverKit.Resources;
using Cosmos.Kernel.HAL.DriverKit.Threading;

namespace Cosmos.Kernel.Drivers.Pci.Network.Rtl8168;

/// <summary>
/// Everything <see cref="Rtl8168Driver"/> holds for one bound controller,
/// hung off <see cref="DeviceBinding.DriverState"/>, and the network
/// interface it publishes: the register window, the chip, the two rings and
/// their buffers, the kit lock, the sink, the drain work item and the
/// counters. <see cref="Transmit"/> is entered by the ring from its own
/// thread and again from the drain's synchronous replies, so it runs under
/// the <see cref="DeviceLock"/>; <see cref="Drain"/> runs on the kit worker
/// and never holds the lock across a sink call; <see cref="OnInterrupt"/>
/// runs in interrupt context, masks the chip and schedules the drain, which
/// unmasks it once the ring is empty.
/// </summary>
internal sealed class Rtl8168State : INetworkInterface
{
    /// <summary>Descriptors per ring: 3 ms of full-size frames at 1 Gb/s, for a drain that comes late.</summary>
    internal const int DescriptorCount = 256;

    /// <summary>Bytes per ring.</summary>
    internal const int RingBytes = DescriptorCount * DescriptorBytes;

    /// <summary>Alignment of a ring; the chip needs 256 bytes.</summary>
    internal const int RingAlignment = 256;

    /// <summary>Bytes per frame buffer, also the longest frame the chip is told to accept.</summary>
    internal const int BufferBytes = 2048;

    /// <summary>Alignment of a buffer area: one page.</summary>
    internal const int BufferAlignment = 4096;

    /// <summary>Bytes of one buffer area: one buffer per descriptor.</summary>
    internal const int BuffersBytes = DescriptorCount * BufferBytes;

    /// <summary>Bytes per descriptor.</summary>
    private const int DescriptorBytes = 16;

    /// <summary>The last descriptor, which carries the ring's end.</summary>
    private const int LastDescriptor = DescriptorCount - 1;

    /// <summary>Bytes of an Ethernet header, the shortest thing worth handing over.</summary>
    private const int HeaderBytes = 14;

    /// <summary>The shortest frame Ethernet carries, without its checksum: a shorter one is padded.</summary>
    private const int MinimumFrameBytes = 60;

    /// <summary>The checksum the chip leaves behind a received frame.</summary>
    private const int ChecksumBytes = 4;

    /// <summary>How long a frame may sit in the transmit ring, with the link up, before the chip is taken for stuck.</summary>
    private const int TransmitTimeoutSeconds = 2;

    /// <summary>Polls of the reset bit: a 100 ms bound.</summary>
    private const int ResetPollCount = 1000;

    /// <summary>Delay between two polls of the reset bit or of a stopping engine.</summary>
    private const uint PollMicroseconds = 100;

    /// <summary>Polls of an engine that stops: a 10 ms bound. The reset that follows ends what is left.</summary>
    private const int StopPollCount = 100;

    /// <summary>What the chip is given to end a frame in flight, once its engines were asked to stop.</summary>
    private const uint QuiesceMicroseconds = 1000;

    /// <summary>Polls of one PHY register access.</summary>
    private const int PhyPollCount = 100;

    /// <summary>Delay between two polls of a PHY access, and what the chip needs between two accesses.</summary>
    private const uint PhyPollMicroseconds = 25;

    /// <summary>The PCI clock setup of an RTL8169SC, from the vendor.</summary>
    private const uint PciClockBase = 0x000FFF00;

    /// <summary>What the setup adds on a 66 MHz bus.</summary>
    private const uint PciClock66 = 0x000000FF;

    private readonly DeviceBinding _binding;
    private readonly RegisterWindow _registers;
    private readonly Rtl8168Chip _chip;
    private readonly bool _isExpress;
    private readonly DeviceLock _lock;
    private DmaBuffer? _receiveRing;
    private DmaBuffer? _transmitRing;
    private DmaBuffer? _receiveBuffers;
    private DmaBuffer? _transmitBuffers;
    private NetworkSink? _sink;
    private WorkItem? _drainWork;

    /// <summary>The causes the handler took and the drain has not looked at.</summary>
    private int _causes;

    /// <summary>The next receive descriptor the chip fills. Kit worker only.</summary>
    private int _receiveNext;

    /// <summary>The next transmit descriptor to fill. Under the lock.</summary>
    private int _transmitTail;

    /// <summary>The oldest transmit descriptor the chip may still own. Under the lock.</summary>
    private int _transmitHead;

    /// <summary>
    /// How many descriptors from <see cref="_transmitHead"/> on hold a frame: head and tail are
    /// equal for an empty ring and for a full one. Under the lock.
    /// </summary>
    private int _transmitPending;

    /// <summary>When <see cref="_transmitHead"/> last moved or the ring was last empty. Under the lock.</summary>
    private long _transmitProgress;

    /// <summary>
    /// True while the engines run: a frame handed over in between is refused. Written by the kit
    /// worker alone, under the lock, so the worker reads it without.
    /// </summary>
    private bool _running;

    private volatile bool _hasInterrupt;
    private volatile bool _interruptMasked;
    private volatile bool _isPolling;
    private volatile bool _linkUp;
    private volatile int _framesReceived;
    private volatile int _framesTransmitted;
    private volatile int _framesDamaged;
    private volatile int _framesRefused;
    private volatile int _interruptCount;
    private volatile int _drainCount;
    private volatile int _overflowCount;
    private volatile int _restartCount;
    private volatile int _linkChanges;

    /// <summary>Takes what the probe found before it touched the chip. Thread context, from the probe.</summary>
    /// <param name="binding">The binding, for the delays and the log.</param>
    /// <param name="registers">The register window.</param>
    /// <param name="chip">The chip revision.</param>
    /// <param name="isExpress">True for a PCI Express function, false for a PCI one.</param>
    internal Rtl8168State(DeviceBinding binding, RegisterWindow registers, Rtl8168Chip chip, bool isExpress)
    {
        _binding = binding;
        _registers = registers;
        _chip = chip;
        _isExpress = isExpress;
        _lock = binding.CreateLock();
        MacAddress = MacAddress.None;
    }

    /// <inheritdoc/>
    public string Name => "rtl8168";

    /// <summary>The station address, once the probe read it.</summary>
    public MacAddress MacAddress { get; internal set; }

    /// <summary>True while the link is up, as the drain last read it. Any context.</summary>
    public bool LinkUp => _linkUp;

    /// <summary>The chip revision.</summary>
    public Rtl8168Chip Chip => _chip;

    /// <summary>How many frames the drain handed to the ring. Any context.</summary>
    public int FramesReceived => _framesReceived;

    /// <summary>How many frames <see cref="Transmit"/> queued. Any context.</summary>
    public int FramesTransmitted => _framesTransmitted;

    /// <summary>How many received frames were damaged or cut. Any context.</summary>
    public int FramesDamaged => _framesDamaged;

    /// <summary>How many frames <see cref="Transmit"/> refused because the ring was full. Any context.</summary>
    public int FramesRefused => _framesRefused;

    /// <summary>How many times the handler found a cause of its own. Any context.</summary>
    public int InterruptCount => _interruptCount;

    /// <summary>How many times the drain ran. Any context.</summary>
    public int DrainCount => _drainCount;

    /// <summary>How many times the chip reported frames it had no descriptor or no room for. Any context.</summary>
    public int OverflowCount => _overflowCount;

    /// <summary>How many times the chip was started again after a bus error or a stuck transmitter. Any context.</summary>
    public int RestartCount => _restartCount;

    /// <summary>How many times the drain saw the link change state. Any context.</summary>
    public int LinkChanges => _linkChanges;

    /// <summary>True when a message or the line is connected to <see cref="OnInterrupt"/>. Any context.</summary>
    public bool HasInterrupt
    {
        get => _hasInterrupt;
        internal set => _hasInterrupt = value;
    }

    /// <summary>True when the kit runs the drain periodically as well. Any context.</summary>
    public bool IsPolling
    {
        get => _isPolling;
        internal set => _isPolling = value;
    }

    /// <summary>The register window.</summary>
    internal RegisterWindow Registers => _registers;

    /// <summary>The sink frames and link changes go to; set by the probe when the interface is published.</summary>
    internal NetworkSink? Sink
    {
        get => _sink;
        set => _sink = value;
    }

    /// <summary>The work item running <see cref="Drain"/>; set by the probe before an interrupt is connected.</summary>
    internal WorkItem? DrainWork
    {
        get => _drainWork;
        set => _drainWork = value;
    }

    /// <summary>
    /// Queues one frame. Under the lock: false while the chip is being
    /// started, and when the next descriptor is still the chip's (the ring
    /// is full); else the frame is copied into the descriptor's buffer,
    /// padded to the shortest length Ethernet carries, handed over and the
    /// doorbell rung. The owner is read from the descriptor in memory, so a
    /// frame costs one register write and no register read. Any context.
    /// </summary>
    /// <param name="frame">The frame, without checksum.</param>
    /// <returns>True when the frame was queued.</returns>
    public bool Transmit(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < HeaderBytes || frame.Length > BufferBytes || _transmitBuffers is not { } buffers)
        {
            return false;
        }

        using (_lock.Acquire())
        {
            if (!_running)
            {
                return false;
            }

            int slot = _transmitTail;
            ref Rtl8168Descriptor descriptor = ref Ring(_transmitRing!)[slot];
            if ((Volatile.Read(ref descriptor.Status) & Rtl8168Registers.DescriptorOwned) != 0)
            {
                _framesRefused++;
                return false;
            }

            if (_transmitPending == DescriptorCount)
            {
                // The oldest frame left since the last drain: its place is this one's.
                _transmitHead = Next(slot);
                _transmitPending--;
                _transmitProgress = Stopwatch.GetTimestamp();
            }
            else if (_transmitPending == 0)
            {
                _transmitProgress = Stopwatch.GetTimestamp();
            }

            Span<byte> buffer = buffers.Span.Slice(slot * BufferBytes, BufferBytes);
            frame.CopyTo(buffer);
            int length = frame.Length;
            if (length < MinimumFrameBytes)
            {
                buffer.Slice(length, MinimumFrameBytes - length).Clear();
                length = MinimumFrameBytes;
            }

            descriptor.Offload = 0;
            DmaBuffer.WriteBarrier();
            Volatile.Write(ref descriptor.Status, OwnedStatus(slot) | Rtl8168Registers.DescriptorWholeFrame | (uint)length);
            _transmitTail = Next(slot);
            _transmitPending++;
            _registers.Write8(Rtl8168Registers.TransmitPoll, Rtl8168Registers.TransmitPollNormal);
            _framesTransmitted++;
            return true;
        }
    }

    /// <summary>
    /// The handler of the message or of the line: takes the causes and
    /// schedules the drain. The chip stays masked until the drain found the
    /// ring empty, so a burst costs one interrupt and not one per frame.
    /// Interrupt context; allocation-free.
    /// </summary>
    /// <param name="context">What a handler may do.</param>
    internal void OnInterrupt(InterruptContext context)
    {
        if (!TryTakeCauses())
        {
            return;
        }

        _interruptCount++;
        if (_drainWork is { } drain)
        {
            context.Schedule(drain);
        }
    }

    /// <summary>
    /// The drain: hands the received frames to the sink, moves the transmit
    /// ring on, reports a link change, starts a chip that failed again, and
    /// lets the chip interrupt once more. Idempotent, so the handler and the
    /// periodic schedule both run it: a run no interrupt asked for takes
    /// the causes itself. Thread context on the kit worker.
    /// </summary>
    internal void Drain()
    {
        _drainCount++;
        if (!_running)
        {
            // The chip never left its last reset: there is nothing to drain or to start again.
            return;
        }

        int causes = Interlocked.Exchange(ref _causes, 0);
        bool isPoll = causes == 0;
        if (isPoll && TryTakeCauses())
        {
            causes = Interlocked.Exchange(ref _causes, 0);
        }

        if ((causes & (Rtl8168Registers.CauseNoDescriptor | Rtl8168Registers.CauseFifoOverflow)) != 0)
        {
            // The chip goes on by itself once descriptors come back to it.
            _overflowCount++;
        }

        if (isPoll || (causes & Rtl8168Registers.CauseLinkChange) != 0)
        {
            ReadLink(report: true);
        }

        bool isEmpty = Receive();
        bool isStuck = !AdvanceTransmit();
        if (isStuck || (causes & Rtl8168Registers.CauseSystemError) != 0)
        {
            Restart(isStuck ? "the transmitter stopped" : "a transfer failed on the bus");
            return;
        }

        if (!isEmpty)
        {
            // The chip stays masked: the rest of the frames wait behind the
            // worker's other jobs, not behind another interrupt.
            _drainWork?.Schedule();
            return;
        }

        if (!_interruptMasked || !_hasInterrupt)
        {
            // Without a handler the mask stays: a cause nobody takes would hold the line up, and
            // another function on that line would lose its interrupts.
            return;
        }

        // A message leaves when the status goes from nothing to something:
        // a cause that came while the chip was masked raises none on some
        // revisions, and as long as it stands no later one does either. The
        // status is therefore looked at once more after the mask is lifted.
        _interruptMasked = false;
        _registers.Write16(Rtl8168Registers.InterruptMask, Rtl8168Registers.EnabledCauses);
        if (TryTakeCauses() || HasFrame())
        {
            _drainWork?.Schedule();
        }
    }

    /// <summary>
    /// Takes the causes that stand: masks the chip, clears them and leaves
    /// them for the drain, which lifts the mask. The mask comes first: a
    /// cause that came between the read and the clearing would stay up
    /// without a message, and keep every later one from raising any. Any
    /// context; allocation-free.
    /// </summary>
    /// <returns>False when none stands, or when the chip is gone.</returns>
    private bool TryTakeCauses()
    {
        ushort causes = _registers.Read16(Rtl8168Registers.InterruptStatus);
        if (causes == Rtl8168Registers.AllCauses || (causes & Rtl8168Registers.EnabledCauses) == 0)
        {
            return false;
        }

        _registers.Write16(Rtl8168Registers.InterruptMask, 0);
        _registers.Write16(Rtl8168Registers.InterruptStatus, causes);
        _interruptMasked = true;
        Interlocked.Or(ref _causes, causes);
        return true;
    }

    /// <summary>
    /// Allocates the rings and the buffers. The revisions that prefer memory
    /// below 4 GiB get it when there is any; a machine with more memory than
    /// that may have none left, and then they work with long addresses, as
    /// the others do. Thread context, from the probe.
    /// </summary>
    /// <returns>False when the allocator has no memory left.</returns>
    internal bool TryAllocate()
    {
        return (_chip.Has(Rtl8168Traits.PrefersLowMemory) && TryAllocate(DmaConstraints.Addressable32Bit))
            || TryAllocate(DmaConstraints.None);
    }

    private bool TryAllocate(DmaConstraints constraints)
    {
        return _binding.TryAllocateDma(RingBytes, RingAlignment, constraints, out _receiveRing)
            && _binding.TryAllocateDma(RingBytes, RingAlignment, constraints, out _transmitRing)
            && _binding.TryAllocateDma(BuffersBytes, BufferAlignment, constraints, out _receiveBuffers)
            && _binding.TryAllocateDma(BuffersBytes, BufferAlignment, constraints, out _transmitBuffers);
    }

    /// <summary>Resets the chip, which also loads the station address again. Thread context.</summary>
    /// <returns>False when the reset did not end.</returns>
    internal bool Reset()
    {
        _registers.Write8(Rtl8168Registers.Command, Rtl8168Registers.CommandReset);
        bool isDone = WaitFor(ResetPollCount, () => (_registers.Read8(Rtl8168Registers.Command) & Rtl8168Registers.CommandReset) == 0);
        if (isDone && _chip.Has(Rtl8168Traits.ResetsMac))
        {
            _registers.Write8(Rtl8168Registers.MacReset, 1);
        }

        if (isDone && _chip.Has(Rtl8168Traits.ClearsPhyDsp))
        {
            WritePhy(Rtl8168Registers.PhyDsp, 0);
        }

        return isDone;
    }

    /// <summary>
    /// Programs a chip that was just reset and turns its engines on, with
    /// every interrupt masked: the modes, the rings, the filter. Thread
    /// context.
    /// </summary>
    internal void Start()
    {
        FillRings();
        SetConfiguration();

        ushort mode = Rtl8168Registers.DescriptorMultipleTransfers;
        mode |= _chip.Has(Rtl8168Traits.StatisticsOff)
            ? Rtl8168Registers.DescriptorStatisticsOff
            : (ushort)(Rtl8168Registers.DescriptorTransmit | Rtl8168Registers.DescriptorReceive);
        if (!_isExpress && HasLongAddress())
        {
            mode |= Rtl8168Registers.DescriptorDualAddress;
        }

        _registers.Write16(Rtl8168Registers.DescriptorCommand, mode);
        if (_chip.Has(Rtl8168Traits.SetsPciClock))
        {
            bool is66 = (_registers.Read8(Rtl8168Registers.Config2) & Rtl8168Registers.Config2Bus66) != 0;
            _registers.Write32(Rtl8168Registers.PciClockSetup, PciClockBase | (is66 ? PciClock66 : 0));
        }

        _registers.Write32(Rtl8168Registers.ReceiveRingHigh, (uint)(_receiveRing!.PhysicalAddress >> 32));
        _registers.Write32(Rtl8168Registers.ReceiveRingLow, (uint)_receiveRing.PhysicalAddress);
        _registers.Write32(Rtl8168Registers.TransmitRingHigh, (uint)(_transmitRing!.PhysicalAddress >> 32));
        _registers.Write32(Rtl8168Registers.TransmitRingLow, (uint)_transmitRing.PhysicalAddress);

        const byte Engines = Rtl8168Registers.CommandTransmit | Rtl8168Registers.CommandReceive;
        bool isGated = _chip.Has(Rtl8168Traits.Gated);
        if (isGated)
        {
            uint gate = _registers.Read32(Rtl8168Registers.Miscellaneous);
            _registers.Write32(Rtl8168Registers.Miscellaneous, gate & ~Rtl8168Registers.ReceiveGateClosed);
        }
        else
        {
            // These take their configuration only with the engines on.
            _registers.Write8(Rtl8168Registers.Command, Engines);
        }

        _registers.Write32(Rtl8168Registers.TransmitConfig, Rtl8168Registers.TransmitGap | Rtl8168Registers.TransmitBurst);
        _registers.Write8(Rtl8168Registers.TransmitThreshold, Rtl8168Registers.TransmitThresholdFrame);
        uint early = isGated ? Rtl8168Registers.ReceiveEarlyOffGated
            : _chip.Has(Rtl8168Traits.EarlyOff) ? Rtl8168Registers.ReceiveEarlyOff
            : 0;
        _registers.Write32(Rtl8168Registers.MulticastFilterLow, uint.MaxValue);
        _registers.Write32(Rtl8168Registers.MulticastFilterHigh, uint.MaxValue);
        _registers.Write32(Rtl8168Registers.ReceiveConfig, Rtl8168Registers.ReceiveBurst | early
            | Rtl8168Registers.ReceiveStation | Rtl8168Registers.ReceiveMulticast | Rtl8168Registers.ReceiveBroadcast);
        _registers.Write16(Rtl8168Registers.ReceiveMaximum, BufferBytes);

        // On an RTL8168H this takes away over half of the interrupts of a
        // received TCP stream and a fifth of a sent one's, and leaves a lone
        // frame's round trip as it was. The PCI chips count in other units
        // and stay at one interrupt per event.
        _registers.Write16(Rtl8168Registers.InterruptModeration, _isExpress ? Rtl8168Registers.ModerationShort : (ushort)0);
        _registers.Write32(Rtl8168Registers.TimerInterrupt, 0);
        _registers.Write32(Rtl8168Registers.MissedFrames, 0);
        if (isGated)
        {
            _registers.Write8(Rtl8168Registers.Command, Engines);
        }

        _registers.Write16(Rtl8168Registers.InterruptStatus, Rtl8168Registers.AllCauses);
        using (_lock.Acquire())
        {
            _running = true;
        }
    }

    /// <summary>
    /// Stops the engines and leaves every interrupt masked, in the order the
    /// revision asks for: the receiver takes no new frame first, then the
    /// engines end the one they hold. The waits are bounded, and a reset
    /// follows on every path but the first. Thread context.
    /// </summary>
    internal void Stop()
    {
        using (_lock.Acquire())
        {
            _running = false;
        }

        _registers.Write16(Rtl8168Registers.InterruptMask, 0);
        uint receive = _registers.Read32(Rtl8168Registers.ReceiveConfig);
        _registers.Write32(Rtl8168Registers.ReceiveConfig, receive & ~Rtl8168Registers.ReceiveFilterMask);
        if (_chip.Has(Rtl8168Traits.Gated))
        {
            uint gate = _registers.Read32(Rtl8168Registers.Miscellaneous);
            _registers.Write32(Rtl8168Registers.Miscellaneous, gate | Rtl8168Registers.ReceiveGateClosed);
            _binding.Delay(QuiesceMicroseconds);
            WaitFor(StopPollCount, IsQueueEmpty);
            _registers.Write8(Rtl8168Registers.Command, 0);
            WaitFor(StopPollCount, () => (_registers.Read8(Rtl8168Registers.FifoState) & Rtl8168Registers.FifosEmpty) == Rtl8168Registers.FifosEmpty);
        }
        else if (_chip.Has(Rtl8168Traits.StopsOnRequest))
        {
            _registers.Write8(Rtl8168Registers.Command,
                Rtl8168Registers.CommandStop | Rtl8168Registers.CommandTransmit | Rtl8168Registers.CommandReceive);
            if (_chip.Has(Rtl8168Traits.WaitsForQueue))
            {
                WaitFor(StopPollCount, IsQueueEmpty);
            }
        }
        else
        {
            if (_chip.Has(Rtl8168Traits.WaitsForDoorbell))
            {
                WaitFor(StopPollCount, () => (_registers.Read8(Rtl8168Registers.TransmitPoll) & Rtl8168Registers.TransmitPollNormal) == 0);
            }

            _registers.Write8(Rtl8168Registers.Command, 0);
        }

        _binding.Delay(QuiesceMicroseconds);
        _registers.Write16(Rtl8168Registers.InterruptMask, 0);
        _registers.Write16(Rtl8168Registers.InterruptStatus, Rtl8168Registers.AllCauses);
    }

    /// <summary>Lets the chip interrupt, once a handler is connected. Thread context.</summary>
    internal void Unmask()
    {
        _registers.Write16(Rtl8168Registers.InterruptMask, Rtl8168Registers.EnabledCauses);
    }

    /// <summary>
    /// Wakes the PHY and has it negotiate every speed the chip has. A
    /// firmware or a system that shut down for wake-on-LAN may leave it off,
    /// or offering 10 and 100 Mb/s only; a PHY that already offers
    /// everything is left alone, since a new negotiation takes the link down
    /// for seconds. Thread context, from the probe.
    /// </summary>
    internal void SetUpPhy()
    {
        if (_chip.Has(Rtl8168Traits.WakesMac))
        {
            bool isAsleep = (_registers.Read8(Rtl8168Registers.MacDebug) & Rtl8168Registers.MacDebugAsleep) != 0;
            byte pins = _registers.Read8(Rtl8168Registers.GeneralPurposePins);
            pins = isAsleep ? (byte)(pins | Rtl8168Registers.WakePin) : (byte)(pins & ~Rtl8168Registers.WakePin);
            _registers.Write8(Rtl8168Registers.GeneralPurposePins, pins);
        }

        if (_chip.Has(Rtl8168Traits.WakesPhyPower))
        {
            byte power = _registers.Read8(Rtl8168Registers.PhyPower);
            _registers.Write8(Rtl8168Registers.PhyPower, (byte)(power | Rtl8168Registers.PhyPowerOn));
        }

        if (_chip.Has(Rtl8168Traits.WakesPhy))
        {
            WritePhy(Rtl8168Registers.PhyPage, 0);
            WritePhy(Rtl8168Registers.PhyWake, 0);
        }

        if (!TryReadPhy(Rtl8168Registers.PhyControl, out ushort control)
            || !TryReadPhy(Rtl8168Registers.PhyAdvertisement, out ushort advertised)
            || !TryReadPhy(Rtl8168Registers.PhyGigabitControl, out ushort gigabit))
        {
            _binding.Log("the PHY did not answer; its link is left as it is");
            return;
        }

        bool isComplete = (control & Rtl8168Registers.PhyControlNegotiate) != 0
            && (control & Rtl8168Registers.PhyControlOff) == 0
            && (advertised & Rtl8168Registers.PhyAdvertiseAll) == Rtl8168Registers.PhyAdvertiseAll
            && (gigabit & Rtl8168Registers.PhyAdvertiseGigabit) != 0;
        if (isComplete)
        {
            return;
        }

        WritePhy(Rtl8168Registers.PhyAdvertisement, (ushort)(advertised | Rtl8168Registers.PhyAdvertiseAll));
        WritePhy(Rtl8168Registers.PhyGigabitControl, (ushort)(gigabit | Rtl8168Registers.PhyAdvertiseGigabit));
        WritePhy(Rtl8168Registers.PhyControl, Rtl8168Registers.PhyControlNegotiate | Rtl8168Registers.PhyControlRestart);
        _binding.Log("the PHY did not offer every speed; the link is negotiated again");
    }

    /// <summary>Reads the link, and tells the ring when it changed. Thread context.</summary>
    /// <param name="report">False from the probe, before the interface is published.</param>
    internal void ReadLink(bool report)
    {
        byte status = _registers.Read8(Rtl8168Registers.PhyStatus);
        bool up = (status & Rtl8168Registers.PhyStatusLinkUp) != 0;
        if (up == _linkUp)
        {
            return;
        }

        _linkUp = up;
        if (!report)
        {
            return;
        }

        _linkChanges++;
        _binding.Log($"link {DescribeLink()}");
        _sink?.LinkChanged(up);
    }

    /// <summary>The link in words: its speed and duplex, or down. Thread context.</summary>
    internal string DescribeLink()
    {
        byte status = _registers.Read8(Rtl8168Registers.PhyStatus);
        if ((status & Rtl8168Registers.PhyStatusLinkUp) == 0)
        {
            return "down";
        }

        string speed = (status & Rtl8168Registers.PhyStatus1000) != 0 ? "1000"
            : (status & Rtl8168Registers.PhyStatus100) != 0 ? "100"
            : "10";
        string duplex = (status & Rtl8168Registers.PhyStatusFullDuplex) != 0 ? "full" : "half";
        return $"up at {speed} Mb/s, {duplex} duplex";
    }

    /// <summary>
    /// Hands every received frame to the sink and its descriptor back to the
    /// chip, up to a ring's worth. Thread context on the kit worker.
    /// </summary>
    /// <returns>True when the ring is empty, false when the bound was reached first.</returns>
    private bool Receive()
    {
        for (int taken = 0; taken < DescriptorCount; taken++)
        {
            int slot = _receiveNext;
            uint status = Volatile.Read(ref Ring(_receiveRing!)[slot].Status);
            if ((status & Rtl8168Registers.DescriptorOwned) != 0)
            {
                return true;
            }

            // The owner was observed; what the chip wrote before it is read
            // only after the barrier.
            DmaBuffer.ReadBarrier();
            const uint Bounds = Rtl8168Registers.DescriptorWholeFrame | Rtl8168Registers.DescriptorReceiveError;
            int length = (int)(status & Rtl8168Registers.DescriptorReceiveLength) - ChecksumBytes;
            if ((status & Bounds) == Rtl8168Registers.DescriptorWholeFrame && length >= HeaderBytes && length <= BufferBytes)
            {
                Deliver(_receiveBuffers!.Span.Slice(slot * BufferBytes, length));
                _framesReceived++;
            }
            else
            {
                _framesDamaged++;
            }

            ref Rtl8168Descriptor descriptor = ref Ring(_receiveRing!)[slot];
            descriptor.Offload = 0;
            DmaBuffer.WriteBarrier();
            Volatile.Write(ref descriptor.Status, OwnedStatus(slot) | BufferBytes);
            _receiveNext = Next(slot);
        }

        return false;
    }

    /// <summary>
    /// Hands one frame to the sink, fencing whatever the ring does with it:
    /// the kit cancels a work item that throws, which would stop every later
    /// drain and leave the descriptor with the driver for good, so a
    /// delivery that throws is logged and the walk goes on. Thread context
    /// on the kit worker, outside the lock.
    /// </summary>
    private void Deliver(ReadOnlySpan<byte> payload)
    {
        if (_sink is not { } sink)
        {
            return;
        }

        try
        {
            sink.Receive(payload);
        }
        catch (Exception exception)
        {
            _binding.Log($"a frame's delivery threw: {exception.Message}");
        }
    }

    /// <summary>True when the chip filled the next receive descriptor. Kit worker only.</summary>
    private bool HasFrame()
    {
        return (Volatile.Read(ref Ring(_receiveRing!)[_receiveNext].Status) & Rtl8168Registers.DescriptorOwned) == 0;
    }

    /// <summary>
    /// Moves the head of the transmit ring past the frames that left, and
    /// rings the doorbell again when some did not: the chip ignores one
    /// that comes while it finishes the frame before. Thread context.
    /// </summary>
    /// <returns>False when the oldest frame has waited longer than the bound with the link up.</returns>
    private bool AdvanceTransmit()
    {
        using (_lock.Acquire())
        {
            Span<Rtl8168Descriptor> ring = Ring(_transmitRing!);
            bool hasMoved = false;
            while (_transmitPending > 0 && (Volatile.Read(ref ring[_transmitHead].Status) & Rtl8168Registers.DescriptorOwned) == 0)
            {
                _transmitHead = Next(_transmitHead);
                _transmitPending--;
                hasMoved = true;
            }

            if (_transmitPending == 0)
            {
                return true;
            }

            long now = Stopwatch.GetTimestamp();
            if (hasMoved || !_linkUp)
            {
                _transmitProgress = now;
            }

            _registers.Write8(Rtl8168Registers.TransmitPoll, Rtl8168Registers.TransmitPollNormal);
            return now - _transmitProgress < TransmitTimeoutSeconds * Stopwatch.Frequency;
        }
    }

    /// <summary>Starts the chip again after a failure it does not leave by itself. Thread context on the kit worker.</summary>
    /// <param name="reason">The failure, for the log.</param>
    private void Restart(string reason)
    {
        _restartCount++;
        Stop();
        if (!Reset())
        {
            _binding.Log($"{reason}, and the chip did not leave its reset: the interface no longer carries frames");
            _linkUp = false;
            _sink?.LinkChanged(false);
            return;
        }

        Start();
        _interruptMasked = false;
        if (_hasInterrupt)
        {
            Unmask();
        }

        _binding.Log($"{reason}; the chip was started again");
    }

    /// <summary>
    /// Points every descriptor at its buffer, the receive ones the chip's and the transmit ones
    /// the driver's. Thread context, the engines off.
    /// </summary>
    private void FillRings()
    {
        Span<Rtl8168Descriptor> receive = Ring(_receiveRing!);
        Span<Rtl8168Descriptor> transmit = Ring(_transmitRing!);
        for (int slot = 0; slot < DescriptorCount; slot++)
        {
            ulong offset = (ulong)(slot * BufferBytes);
            receive[slot].BufferAddress = _receiveBuffers!.PhysicalAddress + offset;
            receive[slot].Offload = 0;
            receive[slot].Status = OwnedStatus(slot) | BufferBytes;
            transmit[slot].BufferAddress = _transmitBuffers!.PhysicalAddress + offset;
            transmit[slot].Offload = 0;
            transmit[slot].Status = OwnedStatus(slot) & ~Rtl8168Registers.DescriptorOwned;
        }

        DmaBuffer.WriteBarrier();
        _receiveNext = 0;
        using (_lock.Acquire())
        {
            _transmitHead = 0;
            _transmitTail = 0;
            _transmitPending = 0;
        }
    }

    /// <summary>
    /// Writes the configuration registers behind their lock: no wake event,
    /// which filters frames on some revisions, no MSI, which the kit does
    /// not deliver, no sleeping link on PCI Express, and standard frames.
    /// </summary>
    private void SetConfiguration()
    {
        _registers.Write8(Rtl8168Registers.ConfigLock, Rtl8168Registers.ConfigUnlocked);
        byte config2 = Rtl8168Registers.Config2MessageInterrupt;
        byte config3 = Rtl8168Registers.Config3Wake;
        byte config5 = Rtl8168Registers.Config5Wake;
        if (_isExpress)
        {
            config2 |= Rtl8168Registers.Config2ClockRequest;
            config5 |= Rtl8168Registers.Config5LinkSleep;
        }

        if (_chip.Has(Rtl8168Traits.SwitchesJumbo))
        {
            config3 |= Rtl8168Registers.Config3Jumbo;
            byte config4 = _chip.Has(Rtl8168Traits.JumboE) ? Rtl8168Registers.Config4JumboE : Rtl8168Registers.Config4Jumbo;
            ClearBits(Rtl8168Registers.Config4, config4);
        }

        ClearBits(Rtl8168Registers.Config2, config2);
        ClearBits(Rtl8168Registers.Config3, config3);
        ClearBits(Rtl8168Registers.Config5, config5);
        _registers.Write8(Rtl8168Registers.ConfigLock, Rtl8168Registers.ConfigLocked);
    }

    /// <summary>True when a ring or a buffer lies past 4 GiB.</summary>
    private bool HasLongAddress()
    {
        ulong addresses = _receiveRing!.PhysicalAddress | _transmitRing!.PhysicalAddress
            | _receiveBuffers!.PhysicalAddress | _transmitBuffers!.PhysicalAddress;
        return addresses >> 32 != 0;
    }

    private void ClearBits(ulong register, byte bits)
    {
        _registers.Write8(register, (byte)(_registers.Read8(register) & ~bits));
    }

    /// <summary>True when the transmit queue is empty, on the revisions that say so.</summary>
    private bool IsQueueEmpty()
    {
        return (_registers.Read32(Rtl8168Registers.TransmitConfig) & Rtl8168Registers.TransmitQueueEmpty) != 0;
    }

    /// <summary>Polls <paramref name="condition"/> up to <paramref name="polls"/> times. Thread context.</summary>
    private bool WaitFor(int polls, Func<bool> condition)
    {
        for (int i = 0; i < polls; i++)
        {
            _binding.Delay(PollMicroseconds);
            if (condition())
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads one PHY register. Thread context.</summary>
    private bool TryReadPhy(int register, out ushort value)
    {
        _registers.Write32(Rtl8168Registers.PhyAccess, (uint)register << Rtl8168Registers.PhyAccessRegisterShift);
        for (int i = 0; i < PhyPollCount; i++)
        {
            _binding.Delay(PhyPollMicroseconds);
            uint access = _registers.Read32(Rtl8168Registers.PhyAccess);
            if ((access & Rtl8168Registers.PhyAccessFlag) != 0)
            {
                _binding.Delay(PhyPollMicroseconds);
                value = (ushort)(access & Rtl8168Registers.PhyAccessValueMask);
                return true;
            }
        }

        value = 0;
        return false;
    }

    /// <summary>Writes one PHY register, and waits for the chip to have passed it on. Thread context.</summary>
    private void WritePhy(int register, ushort value)
    {
        _registers.Write32(Rtl8168Registers.PhyAccess,
            Rtl8168Registers.PhyAccessFlag | ((uint)register << Rtl8168Registers.PhyAccessRegisterShift) | value);
        for (int i = 0; i < PhyPollCount; i++)
        {
            _binding.Delay(PhyPollMicroseconds);
            if ((_registers.Read32(Rtl8168Registers.PhyAccess) & Rtl8168Registers.PhyAccessFlag) == 0)
            {
                break;
            }
        }

        _binding.Delay(PhyPollMicroseconds);
    }

    /// <summary>A ring's memory as descriptors.</summary>
    private static Span<Rtl8168Descriptor> Ring(DmaBuffer ring)
    {
        return MemoryMarshal.Cast<byte, Rtl8168Descriptor>(ring.Span);
    }

    /// <summary>The status that gives a descriptor to the chip, with the ring's end on the last one.</summary>
    private static uint OwnedStatus(int slot)
    {
        return Rtl8168Registers.DescriptorOwned | (slot == LastDescriptor ? Rtl8168Registers.DescriptorRingEnd : 0);
    }

    private static int Next(int slot)
    {
        return slot == LastDescriptor ? 0 : slot + 1;
    }
}
