// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

// Populate empty supervisor PML4 slots once, before any private root can
// share them. Each published PDPT remains kernel-owned for the kernel's
// lifetime. Later writers may populate descendants but must not replace
// or free these PDPTs. Caller holds the architecture's mapping writer lock.
// No rollback of published branches: even a partial allocation is a valid
// append-only extension of the boot root and can be retried safely.
internal static class X64SharedKernelMappings
{
    private const ulong Present = 1;
    private const ulong Writable = 2;
    private const ulong Accessed = 1UL << 5;
    private const ulong PageSizeFlag = 1UL << 7;
    private const ulong AddressMask = 0x000FFFFFFFFFF000UL;

    private static bool ValidPhysical(ulong physical, ulong root, ulong mask) =>
        physical != 0 && physical != root && (physical & ~mask) == 0;

    private static bool ValidBranch(ulong entry, ulong root, ulong mask) =>
        (entry & Present) != 0 && (entry & PageSizeFlag) == 0 &&
        ValidPhysical(entry & AddressMask, root, mask);

    // Allocator supplies a uniquely owned, zeroed physical PDPT frame
    // (or zero on failure). Ownership transfers immediately on publication.
    // It must not allocate managed objects or call back into mapping code.
    internal static bool TryComplete(Span<ulong> upper, ulong root, ulong hhdm,
        int physicalBits, Func<ulong, ulong> allocate)
    {
        if (upper.Length != X64KernelRootTemplate.UpperEntries ||
            physicalBits is < 32 or > 52 || hhdm < AddressSpace.KernelSpaceStart)
        {
            return false;
        }
        ulong mask = ((1UL << physicalBits) - 1) & AddressMask;
        if (root == 0 || (root & ~mask) != 0 || root > ulong.MaxValue - hhdm)
        {
            return false;
        }

        int hhdmIndex = (int)((hhdm >> 39) & 511) - X64KernelRootTemplate.UpperEntries;
        // Do not create a missing direct map or kernel image. They must
        // already be reachable through the bootloader's actual mappings.
        if (!ValidBranch(upper[hhdmIndex], root, mask) ||
            !ValidBranch(upper[^1], root, mask))
        {
            return false;
        }

        // Preflight the entire input before publishing any new branches.
        // Unknown non-present metadata is not ours to overwrite.
        foreach (ulong entry in upper)
        {
            if (entry != 0 && !ValidBranch(entry, root, mask))
            {
                return false;
            }
        }

        for (int i = 0; i < upper.Length; i++)
        {
            if (upper[i] != 0)
            {
                continue;
            }
            ulong physical = allocate(mask);
            if (!ValidPhysical(physical, root, mask))
            {
                return false;
            }
            // Guard against an allocator returning an already-linked frame.
            foreach (ulong entry in upper)
            {
                if ((entry & AddressMask) == physical)
                {
                    return false;
                }
            }
            // Publish a zeroed PDPT with supervisor RW upper permissions.
            // Leaf entries determine final cache, write and execute policy.
            Volatile.Write(ref upper[i], physical | Present | Writable);
        }
        return true;
    }

    // Restricted diagnostic only: reject a boot root whose lower half
    // contains any present entry, even if that entry is not currently used.
    internal static bool HasNoPresentLowerEntries(ReadOnlySpan<ulong> lower)
    {
        if (lower.Length != X64KernelRootTemplate.UpperEntries)
        {
            return false;
        }
        foreach (ulong entry in lower)
        {
            if ((entry & Present) != 0)
            {
                return false;
            }
        }
        return true;
    }

    // Pick a genuinely unused boot PML4 slot for the diagnostic page.
    // Do not overwrite a present branch or non-present software metadata.
    internal static bool TryFindDiagnosticAddress(ReadOnlySpan<ulong> lower, out ulong address)
    {
        address = 0;
        if (lower.Length != X64KernelRootTemplate.UpperEntries)
        {
            return false;
        }
        for (int i = 0; i < lower.Length; i++)
        {
            if (lower[i] == 0)
            {
                address = ((ulong)i << 39) + 0x400000;
                return true;
            }
        }
        return false;
    }

    internal static bool IsValidDiagnosticBootEntry(ulong entry, ulong root, ulong mask) =>
        (entry & Present) == 0 || ValidBranch(entry, root, mask);

    // Accessed is CPU-maintained, not a mapping identity change. No other
    // bits may change after publication, including on the authoritative root.
    internal static bool MatchesEntry(ulong expected, ulong current) =>
        (expected & ~Accessed) == (current & ~Accessed);

    internal static bool Matches(ReadOnlySpan<ulong> expected, ReadOnlySpan<ulong> current)
    {
        if (expected.Length != X64KernelRootTemplate.UpperEntries || expected.Length != current.Length)
        {
            return false;
        }
        for (int i = 0; i < expected.Length; i++)
        {
            if ((expected[i] & Present) == 0 || !MatchesEntry(expected[i], current[i]))
            {
                return false;
            }
        }
        return true;
    }
}
