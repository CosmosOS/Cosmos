// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

// Immutable snapshot of the kernel PML4's higher half. Descendant tables
// remain owned by the kernel. Production captures complete and freeze the
// upper topology before creating a template. Sparse templates remain useful
// for host tests. Only a complete, revalidated topology may be considered
// for the restricted x64 hardware diagnostic.
internal sealed class X64KernelRootTemplate
{
    internal const int UpperEntries = 256;
    private const ulong Present = 1;
    private const ulong User = 4;
    private const ulong Accessed = 1UL << 5;
    private const ulong PageSizeFlag = 1UL << 7;
    private const ulong AddressMask = 0x000FFFFFFFFFF000UL;
    private readonly ulong[] _entries;

    private X64KernelRootTemplate(ulong sourceRoot, ulong physicalMask, ulong[] entries)
    {
        SourceRoot = sourceRoot;
        PhysicalMask = physicalMask;
        _entries = entries;
    }

    internal ulong SourceRoot { get; }
    internal ulong PhysicalMask { get; }

    internal ulong Entry(int index) => _entries[index];

    internal static X64KernelRootTemplate? Create(ulong sourceRoot, ulong hhdm,
        int physicalAddressBits, ReadOnlySpan<ulong> upperEntries)
    {
        if (upperEntries.Length != UpperEntries || physicalAddressBits is < 32 or > 52 ||
            hhdm < AddressSpace.KernelSpaceStart)
        {
            return null;
        }
        ulong physicalMask = ((1UL << physicalAddressBits) - 1) & AddressMask;
        if (sourceRoot == 0 || (sourceRoot & ~physicalMask) != 0)
        {
            return null;
        }
        var entries = new ulong[UpperEntries];
        for (int i = 0; i < entries.Length; i++)
        {
            ulong entry = upperEntries[i];
            if ((entry & Present) == 0)
            {
                continue;
            }
            ulong physical = entry & AddressMask;
            // A recursive top-level entry would refer back to the live
            // kernel root, not to this process. Reject rather than clone it.
            if (physical == 0 || physical == sourceRoot || (physical & ~physicalMask) != 0 ||
                (entry & PageSizeFlag) != 0)
            {
                return null;
            }
            entries[i] = entry & ~User;
        }
        int hhdmIndex = (int)((hhdm >> 39) & 511) - UpperEntries;
        // Require the HHDM and top 2 GiB kernel-image slots to be present.
        if (entries[hhdmIndex] == 0 || entries[UpperEntries - 1] == 0)
        {
            return null;
        }
        return new X64KernelRootTemplate(sourceRoot, physicalMask, entries);
    }

    // Compare the actual boot PML4 with the normalized private template.
    // The boot root may have User set; the private root must not. A sparse
    // template can never be used for the native diagnostic.
    internal bool MatchesCompleteBootRoot(ulong sourceRoot, ReadOnlySpan<ulong> upper)
    {
        if (sourceRoot != SourceRoot || upper.Length != UpperEntries)
        {
            return false;
        }
        for (int i = 0; i < UpperEntries; i++)
        {
            if ((_entries[i] & Present) == 0 ||
                (_entries[i] & ~Accessed) != (upper[i] & ~(User | Accessed)))
            {
                return false;
            }
        }
        return true;
    }

    // Accessed can change on a running CPU without a mapping edit. Everything
    // else, including the root identity and physical width, must still match.
    internal bool Matches(X64KernelRootTemplate current)
    {
        if (SourceRoot != current.SourceRoot || PhysicalMask != current.PhysicalMask)
        {
            return false;
        }
        for (int i = 0; i < UpperEntries; i++)
        {
            if ((_entries[i] & ~Accessed) != (current._entries[i] & ~Accessed))
            {
                return false;
            }
        }
        return true;
    }
}
