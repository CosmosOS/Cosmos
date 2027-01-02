using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.X64.Bridge;

/// <summary>
/// x64-specific imports of the native ACPI code that runs the firmware's AML:
/// the PCI interrupt routing and the mapper the interpreter's memory regions use.
/// </summary>
internal static unsafe partial class AcpiPciRoutingNative
{
    /// <summary>
    /// Brings uACPI's interpreter up, evaluates every <c>_PRT</c> and points
    /// <paramref name="routes"/> at the entries, which stay allocated.
    /// Interrupts disabled; calls back into the heap, the clock and the log.
    /// </summary>
    /// <returns>The number of entries, or -1 when the namespace did not load.</returns>
    [LibraryImport("*", EntryPoint = "cosmos_acpi_load_pci_routes")]
    public static partial int LoadRoutes(out AcpiPciRoute* routes);

    /// <summary>
    /// Hands uACPI the function that maps the 2 MiB block holding a physical
    /// address above 4 GiB, and returns 0 when it cannot.
    /// </summary>
    [LibraryImport("*", EntryPoint = "cosmos_uacpi_set_block_mapper")]
    [SuppressGCTransition]
    public static partial void SetBlockMapper(delegate* unmanaged<ulong, int> mapper);
}
