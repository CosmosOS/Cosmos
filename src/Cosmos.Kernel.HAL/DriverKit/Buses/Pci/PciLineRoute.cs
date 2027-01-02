// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.HAL.DriverKit.Buses.Pci;

/// <summary>
/// Where a function's interrupt pin arrives: an input of the platform's
/// interrupt controller, with the signalling the firmware gives it.
/// </summary>
internal readonly struct PciLineRoute
{
    /// <summary>The input, in the controller's own numbering (a global system interrupt on x64).</summary>
    public uint Line { get; }

    /// <summary>True for a level-triggered input, which several functions may share.</summary>
    public bool IsLevelTriggered { get; }

    /// <summary>True when the input is asserted low.</summary>
    public bool IsActiveLow { get; }

    internal PciLineRoute(uint line, bool isLevelTriggered, bool isActiveLow)
    {
        Line = line;
        IsLevelTriggered = isLevelTriggered;
        IsActiveLow = isActiveLow;
    }

    /// <summary>True when both name the same input with the same signalling.</summary>
    /// <param name="other">The other route.</param>
    internal bool Matches(PciLineRoute other)
    {
        return Line == other.Line && IsLevelTriggered == other.IsLevelTriggered && IsActiveLow == other.IsActiveLow;
    }
}
