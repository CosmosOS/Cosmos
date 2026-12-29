// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Firmware;

/// <summary>
/// What the device tree says of an ARM machine's interrupt controller and of
/// the line its timer raises, read from the root's children, as the machine
/// description reads the PCI host and the virtio-mmio slots. A node that
/// does not say everything asked of it is skipped, and the caller goes on
/// with its next source. Boot thread; allocation-free.
/// </summary>
internal static class DeviceTreeInterrupts
{
    /// <summary>The compatible string of a GICv3, whose reg is the distributor, then the redistributors.</summary>
    private const string GicV3Compatible = "arm,gic-v3";

    /// <summary>The compatible string of the timer every ARMv8 processor has.</summary>
    private const string TimerCompatible = "arm,armv8-timer";

    /// <summary>The timer node's entry for the non-secure physical timer: the binding lists the secure one first, the virtual and the hypervisor's after.</summary>
    private const int NonSecurePhysicalTimer = 1;

    /// <summary>
    /// Finds the first enabled GICv3 whose reg names a distributor and a
    /// redistributor region; a second region, on a machine that has several,
    /// is not reported.
    /// </summary>
    /// <param name="tree">The device tree.</param>
    /// <param name="distributorBase">The distributor's physical base.</param>
    /// <param name="redistributorBase">The first redistributor region's physical base.</param>
    /// <param name="redistributorLength">Bytes of that region.</param>
    internal static bool TryFindGicV3(DeviceTree tree, out ulong distributorBase, out ulong redistributorBase, out ulong redistributorLength)
    {
        distributorBase = 0;
        redistributorBase = 0;
        redistributorLength = 0;
        bool more = tree.Root.TryGetFirstChild(out DeviceTreeNode node);
        while (more)
        {
            if (node.IsCompatible(GicV3Compatible)
                && !node.IsDisabled
                && node.TryReadReg(0, out ulong distributor, out _)
                && node.TryReadReg(1, out ulong redistributors, out ulong length))
            {
                distributorBase = distributor;
                redistributorBase = redistributors;
                redistributorLength = length;
                return true;
            }

            more = node.TryGetNextSibling(out DeviceTreeNode next);
            node = next;
        }

        return false;
    }

    /// <summary>
    /// Finds the INTID of the non-secure physical timer. A node that names
    /// its interrupts (<c>interrupt-names</c>) may leave some out, so their
    /// place says nothing and the node is skipped.
    /// </summary>
    /// <param name="tree">The device tree.</param>
    /// <param name="line">The INTID, 16 to 31.</param>
    internal static bool TryFindTimerLine(DeviceTree tree, out uint line)
    {
        line = 0;
        bool more = tree.Root.TryGetFirstChild(out DeviceTreeNode node);
        while (more)
        {
            if (node.IsCompatible(TimerCompatible)
                && !node.IsDisabled
                && !node.TryGetProperty("interrupt-names", out _)
                && node.TryReadInterrupt(NonSecurePhysicalTimer, out uint type, out uint number, out _)
                && type == DeviceTreeFormat.GicPpiType
                && number < DeviceTreeFormat.GicPpiCount)
            {
                line = DeviceTreeFormat.GicPpiBase + number;
                return true;
            }

            more = node.TryGetNextSibling(out DeviceTreeNode next);
            node = next;
        }

        return false;
    }
}
