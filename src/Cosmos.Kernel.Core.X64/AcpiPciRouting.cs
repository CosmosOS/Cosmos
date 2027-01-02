// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.X64.Bridge;
using Cosmos.Kernel.Core.X64.Cpu;

namespace Cosmos.Kernel.Core.X64;

/// <summary>
/// One wire of the board, as the firmware's <c>_PRT</c> gives it: the I/O APIC
/// input an interrupt pin of a PCI device reaches. Same layout as
/// <c>acpi_pci_route_t</c> in acpi_pci_routing.c.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AcpiPciRoute
{
    /// <summary>The global system interrupt: the input, counted across every I/O APIC.</summary>
    public uint Gsi;
    /// <summary>The PCI segment group.</summary>
    public ushort Segment;
    /// <summary>The bus the device sits on.</summary>
    public byte Bus;
    /// <summary>The device, 0 to 31; the four pins are wired per device, not per function.</summary>
    public byte Device;
    /// <summary>0 for INTA# to 3 for INTD#.</summary>
    public byte Pin;
    private readonly byte _level;
    private readonly byte _activeLow;
    private readonly byte _reserved;

    /// <summary>True for a level-triggered input, false for an edge-triggered one.</summary>
    public readonly bool IsLevelTriggered => _level != 0;

    /// <summary>True when the input is asserted low.</summary>
    public readonly bool IsActiveLow => _activeLow != 0;
}

/// <summary>
/// The PCI interrupt routing of the machine, read once at boot from the
/// firmware's AML. A function's Interrupt Line register cannot stand in for it:
/// it holds the 8259 input the firmware used, which the kernel masks, and on a
/// PC chipset the same wire reaches the I/O APIC on another input, 16 and up.
/// </summary>
internal static unsafe class AcpiPciRouting
{
    private static AcpiPciRoute* s_routes;
    private static int s_count;

    /// <summary>
    /// Runs the firmware's AML and keeps its routing tables. Once, at boot, on
    /// the boot CPU with interrupts disabled, after the heap and the clock.
    /// </summary>
    /// <returns>False when the namespace did not load or describes no route.</returns>
    public static bool Load()
    {
        UseDeviceMapper();
        int count = AcpiPciRoutingNative.LoadRoutes(out AcpiPciRoute* routes);
        if (count <= 0)
        {
            Serial.WriteString("[ACPI] WARNING: no PCI interrupt routing, PCI lines will not be routed\n");
            return false;
        }

        s_routes = routes;
        s_count = count;
        return true;
    }

    /// <summary>Finds the input a pin of a device reaches. Allocation-free; any context.</summary>
    /// <param name="segment">The PCI segment group.</param>
    /// <param name="bus">The bus.</param>
    /// <param name="device">The device, 0 to 31.</param>
    /// <param name="pin">0 for INTA# to 3 for INTD#.</param>
    /// <param name="route">The route, or default.</param>
    /// <returns>False when no <c>_PRT</c> names the pin.</returns>
    public static bool TryFind(ushort segment, byte bus, byte device, byte pin, out AcpiPciRoute route)
    {
        for (int i = 0; i < s_count; i++)
        {
            ref readonly AcpiPciRoute candidate = ref s_routes[i];
            if (candidate.Bus == bus && candidate.Device == device && candidate.Pin == pin && candidate.Segment == segment)
            {
                route = candidate;
                return true;
            }
        }

        route = default;
        return false;
    }

    /// <summary>
    /// Lets the firmware's AML reach device registers above 4 GiB, which
    /// Limine's map leaves out. Before anything runs AML; can be repeated.
    /// </summary>
    internal static void UseDeviceMapper()
    {
        AcpiPciRoutingNative.SetBlockMapper(&MapBlock);
    }

    [UnmanagedCallersOnly]
    private static int MapBlock(ulong physicalAddress)
    {
        return DeviceMapper.EnsureMapped(physicalAddress) ? 1 : 0;
    }
}
