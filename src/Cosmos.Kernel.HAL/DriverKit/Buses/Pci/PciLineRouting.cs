// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.HAL.DriverKit.Engine;
using Cosmos.Kernel.HAL.DriverKit.Threading;

namespace Cosmos.Kernel.HAL.DriverKit.Buses.Pci;

/// <summary>
/// How the interrupt pins of a PCI host's functions reach the platform's
/// interrupt controller. The machine description supplies the board's wiring
/// and the controller's registers through the protected members; the kit
/// resolves a function behind bridges to the wiring of a bus the firmware
/// describes, and shares one input between the functions wired to it. A host
/// without one (ARM64) routes no line.
/// </summary>
internal abstract class PciLineRouting
{
    /// <summary>INTA# to INTD#.</summary>
    private const int PinCount = 4;
    /// <summary>The buses of a segment.</summary>
    private const int BusCount = 256;
    /// <summary>Shift of the bus number in an entry of <see cref="_bridges"/>.</summary>
    private const int BridgeBusShift = 8;

    // The bridge that leads to each bus, as its own bus and device; -1 for a
    // bus no bridge was described for, the root buses among them.
    private readonly int[] _bridges = new int[BusCount];
    private readonly List<PciSharedLine> _lines = [];
    private WorkItem? _stuckReport;

    protected PciLineRouting()
    {
        Array.Fill(_bridges, -1);
    }

    /// <summary>Looks a pin up in the board's wiring.</summary>
    /// <param name="bus">The bus.</param>
    /// <param name="device">The device, 0 to 31.</param>
    /// <param name="pin">0 for INTA# to 3 for INTD#.</param>
    /// <param name="route">Where the pin arrives, or default.</param>
    /// <returns>False when the firmware does not say.</returns>
    protected abstract bool TryFindRoute(byte bus, byte device, byte pin, out PciLineRoute route);

    /// <summary>Routes a line to <paramref name="handler"/> and unmasks it, the handler first. Thread context.</summary>
    /// <param name="route">The line.</param>
    /// <param name="handler">The handler to run on every delivery.</param>
    /// <returns>False when another owner holds the line or the controller cannot route it.</returns>
    protected abstract bool TryOpenLine(PciLineRoute route, InterruptManager.IrqDelegate handler);

    /// <summary>Undoes <see cref="TryOpenLine"/>. Thread context.</summary>
    /// <param name="line">The line.</param>
    protected abstract void CloseLine(uint line);

    /// <summary>Stops deliveries of a line at the controller. Allocation-free; any context.</summary>
    /// <param name="line">The line.</param>
    internal abstract void MaskLine(uint line);

    /// <summary>Lets deliveries of a line through again. Allocation-free; any context.</summary>
    /// <param name="line">The line.</param>
    internal abstract void UnmaskLine(uint line);

    /// <summary>
    /// Records the bridge that leads to a bus. The describer calls it for
    /// every PCI-to-PCI bridge, so before any function behind it is described.
    /// Thread context.
    /// </summary>
    /// <param name="secondaryBus">The bus behind the bridge; 0, or one not above the bridge's own, is one firmware did not set up.</param>
    /// <param name="bus">The bridge's own bus.</param>
    /// <param name="device">The bridge's device number.</param>
    internal void NoteBridge(byte secondaryBus, byte bus, byte device)
    {
        if (secondaryBus > bus)
        {
            _bridges[secondaryBus] = (bus << BridgeBusShift) | device;
        }
    }

    /// <summary>
    /// Finds where a function's pin arrives. When the firmware does not
    /// describe the function's bus, the pin is the one its bridge passes on:
    /// a bridge rotates the four pins by the device number behind it
    /// (PCI-to-PCI Bridge Architecture 1.2, section 9.1), and the search goes
    /// on from the bridge. Thread context.
    /// </summary>
    /// <param name="bus">The function's bus.</param>
    /// <param name="device">The function's device number, 0 to 31.</param>
    /// <param name="pin">0 for INTA# to 3 for INTD#.</param>
    /// <param name="route">Where the pin arrives, or default.</param>
    /// <returns>False when no bus up to the root is described.</returns>
    internal bool TryResolve(byte bus, byte device, byte pin, out PciLineRoute route)
    {
        // A bridge's own bus is below the one it leads to, so this ends at a root.
        while (!TryFindRoute(bus, device, pin, out route))
        {
            int bridge = _bridges[bus];
            if (bridge < 0)
            {
                return false;
            }

            pin = (byte)((pin + device) % PinCount);
            bus = (byte)(bridge >> BridgeBusShift);
            device = (byte)bridge;
        }

        return true;
    }

    /// <summary>
    /// Puts a function on a line: the first opens it at the controller, the
    /// next ones share it. The function must not assert its pin yet. Thread
    /// context, on the kit worker.
    /// </summary>
    /// <param name="route">The line.</param>
    /// <param name="member">The function.</param>
    /// <returns>False when the line has another owner, cannot be routed, or cannot be shared.</returns>
    internal bool TryConnect(PciLineRoute route, IPciLineMember member)
    {
        _stuckReport ??= new WorkItem(ReportStuckLines, null);
        int index = IndexOf(route.Line);
        if (index >= 0)
        {
            return _lines[index].Route.Matches(route) && _lines[index].TryAdd(member);
        }

        PciSharedLine line = new(route, member, HandleStuckLine);
        if (!TryOpenLine(route, line.HandleIrq))
        {
            return false;
        }

        _lines.Add(line);
        return true;
    }

    /// <summary>Takes a function off a line, and closes the line behind the last one. Thread context, on the kit worker.</summary>
    /// <param name="route">The line.</param>
    /// <param name="member">The function, which must not assert its pin any more.</param>
    internal void Disconnect(PciLineRoute route, IPciLineMember member)
    {
        int index = IndexOf(route.Line);
        if (index < 0)
        {
            return;
        }

        PciSharedLine line = _lines[index];
        line.Remove(member);
        if (line.IsEmpty)
        {
            CloseLine(route.Line);
            _lines.RemoveAt(index);
        }
    }

    private int IndexOf(uint line)
    {
        for (int i = 0; i < _lines.Count; i++)
        {
            if (_lines[i].Route.Line == line)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A line no member would quiet: masked when none of them asserts it, and reported from the worker. Interrupt context.</summary>
    private void HandleStuckLine(PciSharedLine line)
    {
        if (line.StuckMember is null)
        {
            MaskLine(line.Route.Line);
        }

        _stuckReport?.Schedule();
    }

    /// <summary>Logs the lines <see cref="HandleStuckLine"/> dealt with. Thread context, on the kit worker.</summary>
    private void ReportStuckLines()
    {
        for (int i = 0; i < _lines.Count; i++)
        {
            PciSharedLine line = _lines[i];
            if (line.IsReportPending)
            {
                line.IsReportPending = false;
                DriverLog.PciLineStuck(line.Route.Line, line.StuckMember?.Name);
            }
        }
    }
}
