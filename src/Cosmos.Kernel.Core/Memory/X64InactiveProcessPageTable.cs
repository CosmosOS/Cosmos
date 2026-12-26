// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;

namespace Cosmos.Kernel.Core.Memory;

// Four-level, 4 KiB x64 user-half table construction. This is an inactive
// backend for VirtualMemorySpace, not a second virtual allocator. Optional
// higher-half entries borrow kernel-owned tables. No CR3 writes, TLB
// operations or CPU registration are performed here.
internal sealed class X64InactiveProcessPageTable : IUnpublishedProcessPageTable
{
    private const ulong Present = 1;
    private const ulong Writable = 2;
    private const ulong User = 4;
    private const ulong Accessed = 1UL << 5;
    private const ulong NoExecute = 1UL << 63;
    private const ulong AddressMask = 0x000FFFFFFFFFF000UL;
    private const ulong BranchFlags = Present | Writable | User;
    private readonly ProcessPageAccount _account;
    private readonly Dictionary<ulong, ProcessPageAccount.Page> _tables = new();
    private readonly X64KernelRootTemplate? _kernelMappings;
    private readonly ulong _physicalMask;
    private ProcessPageAccount.Page? _root;
    private bool _closing;
    private int _diagnosticSlot = -1;

    private X64InactiveProcessPageTable(IProcessFrameAllocator allocator, ulong maximumTablePages,
        X64KernelRootTemplate? kernelMappings)
    {
        _account = new ProcessPageAccount(allocator, maximumTablePages);
        _kernelMappings = kernelMappings;
        _physicalMask = kernelMappings?.PhysicalMask ?? AddressMask;
    }

    internal static X64InactiveProcessPageTable? Create(IProcessFrameAllocator allocator, ulong maximumTablePages,
        X64KernelRootTemplate? kernelMappings = null)
    {
        if (allocator is null || maximumTablePages == 0 || maximumTablePages > int.MaxValue)
        {
            return null;
        }
        var table = new X64InactiveProcessPageTable(allocator, maximumTablePages, kernelMappings);
        bool success = false;
        try
        {
            table._root = table.AllocateTable();
            if (table._root is null)
            {
                return null;
            }
            if (kernelMappings is not null)
            {
                for (int i = 0; i < X64KernelRootTemplate.UpperEntries; i++)
                {
                    WriteEntry(table._root, i + X64KernelRootTemplate.UpperEntries, kernelMappings.Entry(i));
                }
            }
            success = true;
            return table;
        }
        finally
        {
            if (!success)
            {
                table.Destroy();
            }
        }
    }

    internal ulong TablePages => _account.Pages;

    private static bool ValidUserPage(ulong address) => address >= VirtualRegionMap.PageSize &&
        address < VirtualRegionMap.InitialUserLimit && VirtualRegionMap.Aligned(address);

    private bool ValidPhysicalPage(ulong address) => address != 0 && (address & ~_physicalMask) == 0;

    internal bool MatchesKernelMappings(X64KernelRootTemplate current)
    {
        if (_closing || _root is null || _kernelMappings?.Matches(current) != true)
        {
            return false;
        }
        // Validate the physical private PML4, not only its original snapshot.
        // A stale or corrupted root must never pass the activation check.
        for (int i = 0; i < X64KernelRootTemplate.UpperEntries; i++)
        {
            ulong actual = ReadEntry(_root, i + X64KernelRootTemplate.UpperEntries);
            if (!X64SharedKernelMappings.MatchesEntry(current.Entry(i), actual))
            {
                return false;
            }
        }
        return true;
    }

    // Internal architecture boundary only. The owner must have admitted
    // the local CPU and excluded mutation/destruction before calling.
    internal bool TryGetDiagnosticRoot(X64KernelRootTemplate current, ulong bootRoot,
        ReadOnlySpan<ulong> bootUpper, out ulong physical)
    {
        physical = 0;
        if (!current.MatchesCompleteBootRoot(bootRoot, bootUpper) ||
            !MatchesKernelMappings(current) || _root is null ||
            _root.PhysicalAddress == current.SourceRoot)
        {
            return false;
        }
        physical = _root.PhysicalAddress;
        return true;
    }

    // Only for the local Ring-0 probe, after the owner has sealed the VM
    // and admitted the CPU. Borrow the boot lower-half branches exactly,
    // except for the single independently owned diagnostic slot. Never
    // expose this transient root to user mode or the general VM allocator.
    // Validate everything before modifying a single entry.
    internal bool TryBorrowDiagnosticLower(ReadOnlySpan<ulong> lower, ulong probeAddress, bool supervisorOnly = false)
    {
        if (_closing || _root is null || _diagnosticSlot >= 0 || _kernelMappings is null ||
            lower.Length != X64KernelRootTemplate.UpperEntries || !ValidUserPage(probeAddress))
        {
            return false;
        }
        int slot = (int)(probeAddress >> 39);
        if (lower[slot] != 0 || !TryGetLeafEntry(probeAddress, out _))
        {
            return false;
        }
        for (int i = 0; i < lower.Length; i++)
        {
            if (i == slot)
            {
                continue;
            }
            if (ReadEntry(_root, i) != 0 ||
                !X64SharedKernelMappings.IsValidDiagnosticBootEntry(lower[i],
                    _kernelMappings.SourceRoot, _physicalMask) ||
                ((lower[i] & Present) != 0 && _tables.ContainsKey(lower[i] & AddressMask)))
            {
                return false;
            }
        }
        // No allocation or mutation of the boot tables. These entries are
        // borrowed only, and are not entered in the private frame account.
        for (int i = 0; i < lower.Length; i++)
        {
            if (i != slot)
            {
                WriteEntry(_root, i, supervisorOnly ? lower[i] & ~User : lower[i]);
            }
        }
        _diagnosticSlot = slot;
        return true;
    }

    // Caller has verified the boot CR3 was restored (or the switch refused).
    // Clear borrowed entries before normal retirement; never free their frames.
    internal void DetachDiagnosticLower()
    {
        if (_root is null || _diagnosticSlot < 0)
        {
            return;
        }
        for (int i = 0; i < X64KernelRootTemplate.UpperEntries; i++)
        {
            if (i != _diagnosticSlot)
            {
                WriteEntry(_root, i, 0);
            }
        }
        _diagnosticSlot = -1;
    }

    private static bool TryEncodePermissions(UserPagePermissions permissions, out ulong flags)
    {
        flags = 0;
        switch (permissions)
        {
            case UserPagePermissions.Read:
                flags = Present | User | NoExecute;
                return true;
            case UserPagePermissions.Read | UserPagePermissions.Write:
                flags = Present | User | Writable | NoExecute;
                return true;
            case UserPagePermissions.Read | UserPagePermissions.Execute:
                flags = Present | User;
                return true;
            default:
                return false;
        }
    }

    private ProcessPageAccount.Page? AllocateTable()
    {
        ProcessPageAccount.Page? page = _account.Allocate();
        if (page is null)
        {
            return null;
        }
        if (!ValidPhysicalPage(page.PhysicalAddress))
        {
            _account.Release(page);
            return null;
        }
        _tables.Add(page.PhysicalAddress, page);
        return page;
    }

    private static ulong ReadEntry(ProcessPageAccount.Page table, int index) =>
        BinaryPrimitives.ReadUInt64LittleEndian(table.Bytes.Slice(index * sizeof(ulong), sizeof(ulong)));

    private static void WriteEntry(ProcessPageAccount.Page table, int index, ulong entry) =>
        BinaryPrimitives.WriteUInt64LittleEndian(table.Bytes.Slice(index * sizeof(ulong), sizeof(ulong)), entry);

    private static int Index(ulong address, int shift) => (int)((address >> shift) & 511);

    // Follow actual PTEs rather than a duplicate virtual-to-physical map.
    // Only pages owned by this table account can be visited as branches.
    private ProcessPageAccount.Page? FindLeafTable(ulong address, bool create)
    {
        if (_closing || _root is null || _diagnosticSlot >= 0 || !ValidUserPage(address))
        {
            return null;
        }
        ProcessPageAccount.Page table = _root;
        for (int shift = 39; shift >= 21; shift -= 9)
        {
            int index = Index(address, shift);
            ulong entry = ReadEntry(table, index);
            if (entry == 0)
            {
                if (!create)
                {
                    return null;
                }
                ProcessPageAccount.Page? child = AllocateTable();
                if (child is null)
                {
                    return null;
                }
                WriteEntry(table, index, child.PhysicalAddress | BranchFlags);
                table = child;
            }
            else
            {
                // A hardware walk sets Accessed on every present non-leaf.
                // Ignore only that bit; all permissions, large-page and
                // reserved bits still have to match the owned branch.
                if ((entry & ~(AddressMask | Accessed)) != BranchFlags ||
                    !_tables.TryGetValue(entry & AddressMask, out ProcessPageAccount.Page? child))
                {
                    return null;
                }
                table = child;
            }
        }
        return table;
    }

    internal bool TryGetLeafEntry(ulong address, out ulong entry)
    {
        entry = 0;
        ProcessPageAccount.Page? table = FindLeafTable(address, false);
        if (table is null)
        {
            return false;
        }
        entry = ReadEntry(table, Index(address, 12));
        return (entry & Present) != 0;
    }

    public bool TryMapPage(ulong virtualAddress, ulong physicalAddress, UserPagePermissions permissions)
    {
        if (!ValidPhysicalPage(physicalAddress) || _tables.ContainsKey(physicalAddress) ||
            !TryEncodePermissions(permissions, out ulong flags))
        {
            return false;
        }
        ProcessPageAccount.Page? table = FindLeafTable(virtualAddress, true);
        if (table is null || ReadEntry(table, Index(virtualAddress, 12)) != 0 ||
            _tables.ContainsKey(physicalAddress))
        {
            return false;
        }
        WriteEntry(table, Index(virtualAddress, 12), physicalAddress | flags);
        return true;
    }

    public bool TryProtectPage(ulong virtualAddress, UserPagePermissions permissions)
    {
        if (!TryEncodePermissions(permissions, out ulong flags))
        {
            return false;
        }
        ProcessPageAccount.Page? table = FindLeafTable(virtualAddress, false);
        if (table is null)
        {
            return false;
        }
        int index = Index(virtualAddress, 12);
        ulong entry = ReadEntry(table, index);
        if ((entry & Present) == 0)
        {
            return false;
        }
        WriteEntry(table, index, (entry & AddressMask) | flags);
        return true;
    }

    public bool TryUnmapPage(ulong virtualAddress)
    {
        ProcessPageAccount.Page? table = FindLeafTable(virtualAddress, false);
        if (table is null)
        {
            return false;
        }
        int index = Index(virtualAddress, 12);
        if ((ReadEntry(table, index) & Present) == 0)
        {
            return false;
        }
        WriteEntry(table, index, 0);
        // Retain empty branch pages within the bounded account until teardown.
        return true;
    }

    public void Destroy()
    {
        _closing = true;
        // The owner must first prove inactivity and complete retirement.
        // Detach borrowed and owned root entries before returning any
        // private table page. Retain the account if disposal throws.
        _root?.Bytes.Clear();
        _root = null;
        _account.Dispose();
        _tables.Clear();
    }
}
