// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.HAL.DriverKit;
using Cosmos.Kernel.HAL.DriverKit.Buses.Pci;
using Cosmos.Kernel.HAL.DriverKit.Resources;
using Cosmos.Kernel.HAL.DriverKit.Threading;

namespace Cosmos.Kernel.Drivers.Pci.Network.Rtl8168;

/// <summary>
/// The driver of Realtek's gigabit controllers over the driver kit: the
/// RTL8169 and RTL8110 on PCI, the RTL8168, RTL8111 and RTL8411 on PCI
/// Express, on board or on a card. One device id covers many revisions, so
/// the probe reads which one it has from the chip (<see cref="Rtl8168Chip"/>)
/// and declines one it does not know. It resets the chip, reads its station
/// address, programs the two descriptor rings in DMA memory, connects a
/// message interrupt, or the legacy line when the function has none and the
/// platform can route it, and schedules a periodic drain in any case, then
/// publishes the interface to the ring. Everything it holds for one
/// controller lives on an <see cref="Rtl8168State"/> in
/// <see cref="DeviceBinding.DriverState"/>. Frames reach the ring through a
/// drain that runs only on the kit worker, so a kernel without one (the
/// scheduler compiled out) is declined. <see cref="Probe"/> and
/// <see cref="OnDetach"/> run in thread context on the kit worker.
/// </summary>
[Driver(Feature = DriverFeature.Network)]
public sealed class Rtl8168Driver : Driver
{
    /// <summary>Realtek's PCI vendor id.</summary>
    private const ushort RealtekVendorId = 0x10EC;

    /// <summary>The RTL8168, RTL8111 and RTL8411.</summary>
    private const ushort DeviceId8168 = 0x8168;

    /// <summary>The RTL8168 as some cards number it.</summary>
    private const ushort DeviceId8161 = 0x8161;

    /// <summary>The RTL8168 as others do.</summary>
    private const ushort DeviceId8162 = 0x8162;

    /// <summary>The Killer E2500, an RTL8168.</summary>
    private const ushort DeviceIdKillerE2500 = 0x2502;

    /// <summary>The Killer E2600, an RTL8168.</summary>
    private const ushort DeviceIdKillerE2600 = 0x2600;

    /// <summary>The RTL8169 and RTL8110.</summary>
    private const ushort DeviceId8169 = 0x8169;

    /// <summary>The RTL8169SC and RTL8110SC.</summary>
    private const ushort DeviceId8169Sc = 0x8167;

    /// <summary>The vendor id TP-Link's TG-3468 v2, an RTL8168, carries.</summary>
    private const ushort NcubeVendorId = 0x10FF;

    /// <summary>The vendor id of RTL8168 boards that never got one.</summary>
    private const ushort BlankVendorId = 0x0001;

    /// <summary>The subsystem id of those boards.</summary>
    private const ushort SubsystemIdBlank = 0x2410;

    /// <summary>D-Link's PCI vendor id.</summary>
    private const ushort DlinkVendorId = 0x1186;

    /// <summary>The D-Link DGE-528T, an RTL8169.</summary>
    private const ushort DeviceIdDlink528T = 0x4300;

    /// <summary>The D-Link DGE-530T revision C, an RTL8169.</summary>
    private const ushort DeviceIdDlink530T = 0x4302;

    /// <summary>Corega's PCI vendor id.</summary>
    private const ushort CoregaVendorId = 0x1259;

    /// <summary>The Corega CG-LAPCIGT, an RTL8169S.</summary>
    private const ushort DeviceIdCorega = 0xC107;

    /// <summary>U.S. Robotics' PCI vendor id.</summary>
    private const ushort UsRoboticsVendorId = 0x16EC;

    /// <summary>The U.S. Robotics 997902, an RTL8169S.</summary>
    private const ushort DeviceIdUsRobotics = 0x0116;

    /// <summary>Linksys' PCI vendor id.</summary>
    private const ushort LinksysVendorId = 0x1737;

    /// <summary>The Linksys EG1032, whose third revision alone is an RTL8169S.</summary>
    private const ushort DeviceIdLinksys = 0x1032;

    /// <summary>The subsystem id of that revision.</summary>
    private const ushort SubsystemIdLinksys = 0x0024;

    /// <summary>What a register of a function that does not answer reads as.</summary>
    private const uint NoAnswer = 0xFFFFFFFF;

    /// <summary>Bytes of a station address.</summary>
    private const int MacAddressBytes = 6;

    /// <summary>The bit of an address' first byte that makes it a group's.</summary>
    private const byte GroupAddress = 0x01;

    /// <summary>The interrupt source index of the function's legacy line.</summary>
    private const int LineInterruptIndex = 0;

    /// <summary>The interrupt source index of the function's first message, when it has any.</summary>
    private const int MessageInterruptIndex = 1;

    /// <summary>
    /// Period of the drain the kit runs whether or not an interrupt is
    /// connected: the platform timer's tick. On a function without MSI-X
    /// whose line the platform cannot route it is all the controller gets,
    /// and every round trip waits for it.
    /// </summary>
    private const uint DrainPeriodMilliseconds = 10;

    /// <summary>The PCI Express capability's id.</summary>
    private const byte ExpressCapabilityId = 0x10;

    /// <summary>Offset of Device Control within the PCI Express capability.</summary>
    private const ushort DeviceControlOffset = 0x08;

    /// <summary>Device Control bits 14:12, the longest read the function asks for.</summary>
    private const ushort ReadRequestMask = 0x7000;

    /// <summary>The same bits for 4 KiB, a whole frame in one request.</summary>
    private const ushort ReadRequest4096 = 0x5000;

    /// <summary>Offset of Link Control within the PCI Express capability.</summary>
    private const ushort LinkControlOffset = 0x10;

    /// <summary>Link Control bits 1:0 and 8: the link's sleep states, and stopping its reference clock.</summary>
    private const ushort LinkControlSleep = 0x0103;

    private readonly DeviceMatch[] _matches =
    [
        new PciMatch(vendorId: RealtekVendorId, deviceId: DeviceId8168),
        new PciMatch(vendorId: RealtekVendorId, deviceId: DeviceId8161),
        new PciMatch(vendorId: RealtekVendorId, deviceId: DeviceId8162),
        new PciMatch(vendorId: RealtekVendorId, deviceId: DeviceIdKillerE2500),
        new PciMatch(vendorId: RealtekVendorId, deviceId: DeviceIdKillerE2600),
        new PciMatch(vendorId: RealtekVendorId, deviceId: DeviceId8169),
        new PciMatch(vendorId: RealtekVendorId, deviceId: DeviceId8169Sc),
        new PciMatch(vendorId: NcubeVendorId, deviceId: DeviceId8168),
        new PciMatch(vendorId: BlankVendorId, deviceId: DeviceId8168, subsystemId: SubsystemIdBlank),
        new PciMatch(vendorId: DlinkVendorId, deviceId: DeviceIdDlink528T),
        new PciMatch(vendorId: DlinkVendorId, deviceId: DeviceIdDlink530T),
        new PciMatch(vendorId: CoregaVendorId, deviceId: DeviceIdCorega),
        new PciMatch(vendorId: UsRoboticsVendorId, deviceId: DeviceIdUsRobotics),
        new PciMatch(vendorId: LinksysVendorId, deviceId: DeviceIdLinksys, subsystemId: SubsystemIdLinksys),
    ];

    /// <inheritdoc/>
    public override string Name => nameof(Rtl8168Driver);

    /// <inheritdoc/>
    public override ReadOnlySpan<DeviceMatch> Matches => _matches;

    /// <summary>
    /// Brings the controller up and publishes it. Thread context on the kit
    /// worker; a declined or failed result makes the kit release everything
    /// acquired here and quiet the function again.
    /// </summary>
    /// <param name="binding">The function's node and the kit facilities for it.</param>
    /// <returns>
    /// Bound with the interface published; declined when the function is not one this driver can
    /// operate; failed when the controller did not come up.
    /// </returns>
    public override ProbeResult Probe(DeviceBinding binding)
    {
        // 1. The registers: a memory window, whose place differs between the
        //    PCI chips and the PCI Express ones, or the port range they all
        //    have first.
        PciAccess pci = binding.Node.Access<PciAccess>();
        int bar = FindRegisters(pci);
        if (bar < 0)
        {
            return ProbeResult.Declined("no register window of 256 bytes");
        }

        RegisterWindow registers = binding.MapRegisters(bar);
        pci.EnableMemorySpace(true);
        pci.EnableIoSpace(pci.Bars[bar].IsIo);

        // 2. The chip says which revision it is.
        uint transmitConfig = registers.Read32(Rtl8168Registers.TransmitConfig);
        if (transmitConfig == NoAnswer)
        {
            return ProbeResult.Failed("the registers read all ones");
        }

        uint revision = Rtl8168Chip.RevisionOf(transmitConfig);
        if (!Rtl8168Chip.TryIdentify(transmitConfig, out Rtl8168Chip chip))
        {
            return ProbeResult.Declined($"unknown chip revision 0x{revision:X3}");
        }

        // 3. The bus: whole frames in one read, and a link that stays awake,
        //    since leaving a sleep state costs each lone frame its latency
        //    and stalls the transmitter of several revisions.
        byte express = pci.FindCapability(ExpressCapabilityId);
        if (express != 0)
        {
            SetUpLink(pci, express);
        }

        // 4. The engines off, whatever firmware left running, then a reset,
        //    which loads the station address. Bus mastering comes after it,
        //    so nothing firmware set up lands in memory.
        Rtl8168State state = new(binding, registers, chip, express != 0);
        binding.DriverState = state;
        state.Stop();
        if (!state.Reset())
        {
            return ProbeResult.Failed("the chip did not leave its reset");
        }

        if (!TryReadAddress(registers, out MacAddress address))
        {
            return ProbeResult.Declined("no station address");
        }

        state.MacAddress = address;
        pci.EnableBusMastering(true);

        // 5. The rings, the PHY and the engines, with no interrupt yet.
        if (!state.TryAllocate())
        {
            return ProbeResult.Failed("no memory for the rings");
        }

        state.SetUpPhy();
        state.Start();
        state.ReadLink(report: false);

        // 6. The drain, which the handler and the timer both schedule.
        //    Scheduling it once tells whether a worker exists to run it:
        //    without one the controller would never receive, so the function
        //    is declined. With a worker the run lands after this probe.
        WorkItem drain = binding.CreateWorkItem(state.Drain);
        state.DrainWork = drain;
        if (!drain.Schedule())
        {
            Quiet(state, pci);
            return ProbeResult.Declined("no kit worker to run the drain on");
        }

        // 7. A message first: the line of these functions is seldom one the
        //    platform can route. The periodic drain runs in any case, and
        //    recovers an interrupt that was lost.
        int source = binding.Node.Interrupts.Count > MessageInterruptIndex ? MessageInterruptIndex : LineInterruptIndex;
        bool isConnected = binding.Node.Interrupts.Count > source
            && binding.TryRequestInterrupt(binding.Node.Interrupts[source], state.OnInterrupt, out _);
        if (!isConnected && source != LineInterruptIndex)
        {
            source = LineInterruptIndex;
            isConnected = binding.TryRequestInterrupt(binding.Node.Interrupts[source], state.OnInterrupt, out _);
        }

        state.HasInterrupt = isConnected;
        state.IsPolling = binding.TrySchedulePeriodic(DrainPeriodMilliseconds, drain);
        if (!isConnected && !state.IsPolling)
        {
            Quiet(state, pci);
            return ProbeResult.Declined("no interrupt and no timer to poll with");
        }

        // 8. The ring, then the interrupts.
        state.Sink = binding.PublishNetwork(state);
        if (isConnected)
        {
            state.Unmask();
        }

        string interrupt = isConnected ? binding.Node.Interrupts[source].Describe() : "no interrupt";
        string polls = state.IsPolling ? $"polling every {DrainPeriodMilliseconds} ms" : "no polling";
        binding.Log($"{chip.Name} (revision 0x{revision:X3}), mac {address}, link {state.DescribeLink()}, {interrupt}, {polls}");
        return ProbeResult.Bound;
    }

    /// <summary>
    /// Quiets the controller on the way out (see <see cref="Quiet"/>) before
    /// the kit frees the buffers. Thread context on the kit worker; nothing
    /// is written when the hardware is gone.
    /// </summary>
    /// <param name="binding">The binding being torn down; its window is still valid.</param>
    /// <param name="reason">Why, and whether the hardware is still there.</param>
    public override void OnDetach(DeviceBinding binding, DetachReason reason)
    {
        if (binding.DriverState is Rtl8168State state && reason.HardwarePresent)
        {
            Quiet(state, binding.Node.Access<PciAccess>());
        }
    }

    /// <summary>
    /// Stops the controller, turns its bus mastering off and resets it, so
    /// no frame lands in the buffers the kit frees next. Thread context on
    /// the kit worker, from the detach hook and from a probe that gives the
    /// function up after starting the engines.
    /// </summary>
    private static void Quiet(Rtl8168State state, PciAccess pci)
    {
        state.Stop();
        pci.EnableBusMastering(false);
        state.Reset();
    }

    /// <summary>
    /// The base address register to reach the chip through: the first memory window that holds
    /// the registers, else the first port range. Any context.
    /// </summary>
    /// <returns>The register's index, or -1.</returns>
    private static int FindRegisters(PciAccess pci)
    {
        int ports = -1;
        for (int i = 0; i < pci.Bars.Length; i++)
        {
            PciBar bar = pci.Bars[i];
            if (!bar.IsAssigned || bar.Length < Rtl8168Registers.WindowBytes)
            {
                continue;
            }

            if (!bar.IsIo)
            {
                return i;
            }

            ports = ports < 0 ? i : ports;
        }

        return ports;
    }

    /// <summary>Asks for reads of 4 KiB and keeps the link out of its sleep states. Thread context.</summary>
    private static void SetUpLink(PciAccess pci, byte express)
    {
        ushort deviceControl = (ushort)(express + DeviceControlOffset);
        int control = pci.ReadConfig16(deviceControl);
        pci.WriteConfig16(deviceControl, (ushort)((control & ~ReadRequestMask) | ReadRequest4096));

        ushort linkControl = (ushort)(express + LinkControlOffset);
        int link = pci.ReadConfig16(linkControl);
        pci.WriteConfig16(linkControl, (ushort)(link & ~LinkControlSleep));
    }

    /// <summary>Reads the station address. Thread context.</summary>
    /// <returns>False when the chip holds none, or a group's.</returns>
    private static bool TryReadAddress(RegisterWindow registers, out MacAddress address)
    {
        byte[] bytes = new byte[MacAddressBytes];
        int any = 0;
        for (int i = 0; i < MacAddressBytes; i++)
        {
            bytes[i] = registers.Read8(Rtl8168Registers.StationAddress + (ulong)i);
            any |= bytes[i];
        }

        address = new MacAddress(bytes);
        return any != 0 && (bytes[0] & GroupAddress) == 0;
    }
}
