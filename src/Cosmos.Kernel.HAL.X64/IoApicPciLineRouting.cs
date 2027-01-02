// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.X64;
using Cosmos.Kernel.Core.X64.Cpu;
using Cosmos.Kernel.HAL.DriverKit.Buses.Pci;

namespace Cosmos.Kernel.HAL.X64;

/// <summary>
/// The PC's PCI line routing: the board's wiring is the firmware's
/// <c>_PRT</c>, a line is a global system interrupt, and each line in use gets
/// a vector of the dynamic range, apart from the ISA lines
/// <see cref="IoApicLineRouting"/> serves. A PC may still wire a PCI pin to an
/// ISA input (QEMU's i440FX does); whichever takes the input first keeps it.
/// </summary>
internal sealed class IoApicPciLineRouting : PciLineRouting
{
    private readonly ushort _segment;
    // The vector of each open line, by GSI; 0 for a closed one.
    private readonly byte[] _vectors = new byte[ApicManager.GsiLimit];

    /// <summary>Creates the routing of one host, once the I/O APICs are up and <see cref="AcpiPciRouting.Load"/> succeeded.</summary>
    /// <param name="segment">The PCI segment group the host serves.</param>
    internal IoApicPciLineRouting(ushort segment)
    {
        _segment = segment;
    }

    /// <inheritdoc/>
    protected override bool TryFindRoute(byte bus, byte device, byte pin, out PciLineRoute route)
    {
        if (!AcpiPciRouting.TryFind(_segment, bus, device, pin, out AcpiPciRoute found))
        {
            route = default;
            return false;
        }

        route = new PciLineRoute(found.Gsi, found.IsLevelTriggered, found.IsActiveLow);
        return true;
    }

    /// <inheritdoc/>
    protected override bool TryOpenLine(PciLineRoute route, InterruptManager.IrqDelegate handler)
    {
        if (route.Line >= (uint)_vectors.Length)
        {
            return false;
        }

        byte vector;
        try
        {
            vector = InterruptManager.AllocateVector(handler);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (!ApicManager.TryRouteGsi(route.Line, vector, route.IsLevelTriggered, route.IsActiveLow))
        {
            InterruptManager.FreeVector(vector);
            return false;
        }

        _vectors[route.Line] = vector;
        return true;
    }

    /// <inheritdoc/>
    protected override void CloseLine(uint line)
    {
        ApicManager.ReleaseGsi(line);
        InterruptManager.FreeVector(_vectors[line]);
        _vectors[line] = 0;
    }

    /// <inheritdoc/>
    internal override void MaskLine(uint line)
    {
        ApicManager.MaskGsi(line);
    }

    /// <inheritdoc/>
    internal override void UnmaskLine(uint line)
    {
        ApicManager.UnmaskGsi(line);
    }
}
