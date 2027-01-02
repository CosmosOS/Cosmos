// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.HAL.DriverKit.Buses.Pci;

/// <summary>
/// One connected function on a <see cref="PciSharedLine"/>, as the line sees
/// it: <see cref="PciLineInterruptSource"/>, or a stand-in of the host tests.
/// </summary>
internal interface IPciLineMember
{
    /// <summary>The function in words, for the log. Thread context.</summary>
    string Name { get; }

    /// <summary>
    /// True when the function says whether it asserts its pin and can be kept
    /// from it, which PCI 2.3 added. One that cannot gets a line to itself.
    /// </summary>
    bool ReportsAssertion { get; }

    /// <summary>True while the function asserts its pin; only with <see cref="ReportsAssertion"/>. Allocation-free; any context.</summary>
    bool IsAsserting { get; }

    /// <summary>Runs the driver's handler for one delivery of the line. Interrupt context; allocation-free.</summary>
    void Deliver();

    /// <summary>Keeps the function from asserting its pin. Allocation-free; any context.</summary>
    void Silence();
}
