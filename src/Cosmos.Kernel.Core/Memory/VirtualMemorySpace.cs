// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

[Flags]
internal enum UserPagePermissions
{
    Read = 1,
    Write = 2,
    Execute = 4
}

// Adapter boundary for the upstream Pager/private-root implementation. Every
// operation acts on an exclusively owned inactive root, never live tables.
// Map/Protect/Unmap may partially mutate the root before reporting failure;
// the space then becomes unusable and must be destroyed. Successful Unmap
// guarantees the translation is gone. Destroy is idempotent and returns only
// when all translations to owned frames and table pages are gone.
internal interface IUnpublishedProcessPageTable
{
    bool TryMapPage(ulong virtualAddress, ulong physicalAddress, UserPagePermissions permissions);
    bool TryProtectPage(ulong virtualAddress, UserPagePermissions permissions);
    bool TryUnmapPage(ulong virtualAddress);
    void Destroy();
}

internal readonly record struct VirtualPageInfo(VirtualRegion Region, bool IsCommitted,
    UserPagePermissions Permissions, bool IsFinalized);

// Shared VM preparation service for ELF, heap and future process allocations.
// Single-owner and inactive-only until upstream root switching and SMP TLB
// synchronization are available. This initial 4 KiB/48-bit policy is a
// conservative preparation window, not an ARM64 TTBR0 configuration check.
// Anonymous data frames are charged to the
// account; the supplied backend is responsible for its own table-page budget.
internal sealed class VirtualMemorySpace : IDisposable
{
    private const ulong PageSize = VirtualRegionMap.PageSize;
    private const UserPagePermissions Writable = UserPagePermissions.Read | UserPagePermissions.Write;
    private sealed class Mapping
    {
        internal required ProcessPageAccount.Page _page;
        internal UserPagePermissions _permissions = Writable;
        internal bool _finalized;
    }

    private readonly AddressSpaceLifetime _lifetime = new();
    private readonly VirtualRegionMap _regions;
    private readonly ProcessPageAccount _account;
    private readonly Dictionary<ulong, Mapping> _pages = new();
    private IUnpublishedProcessPageTable? _table;
    private bool _failed, _sealed, _disposed;

    private VirtualMemorySpace(ulong start, ulong end, ulong maximumBytes, IProcessFrameAllocator allocator)
    {
        _regions = new VirtualRegionMap(start, end);
        _account = new ProcessPageAccount(allocator, maximumBytes / PageSize);
    }

    internal static VirtualMemorySpace? Create(ulong start, ulong end, ulong pageSize, ulong maximumBytes,
        IProcessFrameAllocator allocator, Func<IUnpublishedProcessPageTable?> factory)
    {
        if (pageSize != PageSize || start < PageSize || end <= start ||
            end > VirtualRegionMap.InitialUserLimit || !VirtualRegionMap.Aligned(start) ||
            !VirtualRegionMap.Aligned(end) || maximumBytes < PageSize ||
            maximumBytes / PageSize > int.MaxValue || allocator is null || factory is null)
        {
            return null;
        }
        var space = new VirtualMemorySpace(start, end, maximumBytes, allocator);
        space._table = factory();
        return space._table is null ? null : space;
    }

    // Core-only scheduler seam. The x64 development diagnostic is a
    // restricted local client; normal scheduling is not enabled yet.
    // Construction and page-table editing still require a single owner.
    internal AddressSpaceLifetime Lifetime => _lifetime;
    // Restricted native diagnostic: verify ownership and permissions of
    // the complete eight-byte word against the actual inactive leaf.
    internal bool TryGetX64DiagnosticWord(ulong address, UserPagePermissions permissions,
        out X64InactiveProcessPageTable? table)
    {
        table = null;
        ulong page = PageBase(address);
        if (!IsSealed || (permissions != Writable &&
            permissions != (UserPagePermissions.Read | UserPagePermissions.Execute)) ||
            address - page > PageSize - 8 ||
            !_pages.TryGetValue(page, out Mapping? mapping) || !mapping._finalized ||
            mapping._permissions != permissions || _table is not X64InactiveProcessPageTable x64 ||
            !x64.TryGetLeafEntry(page, out ulong entry) ||
            (entry & 0x000FFFFFFFFFF000UL) != mapping._page.PhysicalAddress ||
            (entry & ~0x000FFFFFFFFFF000UL) != (permissions ==
                (UserPagePermissions.Read | UserPagePermissions.Execute) ? 5UL : 0x8000000000000007UL))
        {
            return false;
        }
        table = x64;
        return true;
    }

    internal ulong ResidentBytes => _account.Pages * PageSize;
    internal ulong ReservedBytes => _regions.ReservedBytes;
    internal ulong PeakResidentBytes => _account.PeakPages * PageSize;
    internal bool IsSealed => _lifetime.IsSealed;
    internal bool IsPreparing => !_failed && !_sealed && !_disposed && _table is not null;
    internal bool ContainsRange(ulong address, ulong bytes) => _regions.ContainsRange(address, bytes);
    private bool Fail() { _failed = true; return false; }
    private static ulong PageBase(ulong address) => address & ~(PageSize - 1);

    internal bool TryReserve(ulong address, ulong bytes, VirtualRegionKind kind) =>
        IsPreparing && _regions.TryReserve(address, bytes, kind);

    internal bool TryReserveAnywhere(ulong lower, ulong upper, ulong bytes, ulong alignment,
        VirtualRegionKind kind, out ulong address)
    {
        address = 0;
        return IsPreparing && _regions.TryReserveAnywhere(lower, upper, bytes, alignment, kind, out address);
    }

    // No pages may still refer to the reservation. Enumerate resident pages
    // rather than walking a potentially enormous uncommitted virtual range.
    internal bool TryReleaseReservation(ulong address, ulong bytes)
    {
        if (!IsPreparing || !_regions.ContainsPageRange(address, bytes))
        {
            return false;
        }
        foreach (ulong p in _pages.Keys)
        {
            if (p >= address && p - address < bytes)
            {
                return false;
            }
        }
        return _regions.TryRelease(address, bytes);
    }

    internal bool TryMap(ulong address, ulong bytes)
    {
        if (!_regions.ContainsPageRange(address, bytes) || !_account.CanAllocate(bytes / PageSize) ||
            !TryReserve(address, bytes, VirtualRegionKind.Anonymous))
        {
            return false;
        }
        if (TryCommit(address, bytes))
        {
            return true;
        }
        // Only release metadata on a clean preflight rejection; after a partial
        // backend failure keep every frame and reservation for root destruction.
        if (IsPreparing)
        {
            _regions.TryRelease(address, bytes);
        }
        return false;
    }

    // Commit a subrange of a reservation, with zeroed RW/NX pages initially.
    internal bool TryCommit(ulong address, ulong bytes)
    {
        if (!IsPreparing || !_regions.Covers(address, bytes, VirtualRegionKind.Anonymous) ||
            !_account.CanAllocate(bytes / PageSize))
        {
            return false;
        }
        ulong end = address + bytes;
        for (ulong p = address; p < end; p += PageSize)
        {
            if (_pages.ContainsKey(p))
            {
                return false;
            }
        }

        try
        {
            for (ulong p = address; p < end; p += PageSize)
            {
                ProcessPageAccount.Page? page = _account.Allocate();
                if (page is null)
                {
                    return Fail();
                }
                // Account owns the page even if metadata allocation or mapping fails.
                _pages.Add(p, new Mapping { _page = page });
                if (!_table!.TryMapPage(p, page.PhysicalAddress, Writable))
                {
                    return Fail();
                }
            }
            return true;
        }
        catch
        {
            _failed = true;
            throw;
        }
    }

    private bool CanPopulate(ulong address, ulong bytes)
    {
        if (!IsPreparing || !_regions.ContainsRange(address, bytes))
        {
            return false;
        }
        ulong end = address + bytes;
        for (ulong p = PageBase(address); p < end; p += PageSize)
        {
            if (!_pages.TryGetValue(p, out Mapping? mapping) || mapping._finalized)
            {
                return false;
            }
        }
        return true;
    }

    internal bool TryZero(ulong address, ulong bytes)
    {
        if (!CanPopulate(address, bytes))
        {
            return false;
        }
        while (bytes != 0)
        {
            ulong p = PageBase(address);
            int offset = (int)(address - p);
            int count = (int)Math.Min(bytes, PageSize - (ulong)offset);
            _pages[p]._page.Bytes.Slice(offset, count).Clear();
            address += (ulong)count;
            bytes -= (ulong)count;
        }
        return true;
    }

    internal bool TryWrite(ulong address, ReadOnlySpan<byte> bytes)
    {
        if (!CanPopulate(address, (ulong)bytes.Length))
        {
            return false;
        }
        while (!bytes.IsEmpty)
        {
            ulong p = PageBase(address);
            int offset = (int)(address - p);
            int count = Math.Min(bytes.Length, (int)PageSize - offset);
            bytes[..count].CopyTo(_pages[p]._page.Bytes.Slice(offset, count));
            address += (ulong)count;
            bytes = bytes[count..];
        }
        return true;
    }

    // Initial user-copy service: only sealed, inactive roots, thread context.
    // Never dereference a user VA in the kernel address space. Copy through
    // owned supervisor frame aliases, after checking every page in the range.
    // The lifetime access gate prevents CPU admission and reclamation.
    internal const int MaximumUserCopyBytes = 64 * 1024;

    private bool CanCopyUser(ulong address, int length, UserPagePermissions required)
    {
        if (length == 0)
        {
            return true; // zero bytes do not access or validate a pointer
        }
        if (length > MaximumUserCopyBytes || !_regions.ContainsRange(address, (ulong)length))
        {
            return false;
        }
        ulong end = address + (ulong)length;
        for (ulong p = PageBase(address); p < end; p += PageSize)
        {
            if (!_pages.TryGetValue(p, out Mapping? mapping) || !mapping._finalized ||
                (mapping._permissions & required) != required)
            {
                return false;
            }
        }
        return true;
    }

    internal bool TryCopyFromInactiveUser(ulong address, Span<byte> destination)
    {
        if (!_lifetime.TryBeginInactiveAccess())
        {
            return false;
        }
        try
        {
            if (!CanCopyUser(address, destination.Length, UserPagePermissions.Read))
            {
                return false;
            }
            while (!destination.IsEmpty)
            {
                ulong page = PageBase(address);
                int offset = (int)(address - page);
                int count = Math.Min(destination.Length, (int)PageSize - offset);
                _pages[page]._page.Bytes.Slice(offset, count).CopyTo(destination[..count]);
                address += (ulong)count;
                destination = destination[count..];
            }
            return true;
        }
        finally
        {
            _lifetime.EndInactiveAccess();
        }
    }

    internal bool TryCopyToInactiveUser(ulong address, ReadOnlySpan<byte> source)
    {
        if (!_lifetime.TryBeginInactiveAccess())
        {
            return false;
        }
        try
        {
            if (!CanCopyUser(address, source.Length, Writable))
            {
                return false;
            }
            while (!source.IsEmpty)
            {
                ulong page = PageBase(address);
                int offset = (int)(address - page);
                int count = Math.Min(source.Length, (int)PageSize - offset);
                source[..count].CopyTo(_pages[page]._page.Bytes.Slice(offset, count));
                address += (ulong)count;
                source = source[count..];
            }
            return true;
        }
        finally
        {
            _lifetime.EndInactiveAccess();
        }
    }

    internal bool TryProtect(ulong address, ulong bytes, UserPagePermissions permissions)
    {
        if (!IsPreparing || !_regions.ContainsPageRange(address, bytes) ||
            (permissions != UserPagePermissions.Read && permissions != Writable &&
                permissions != (UserPagePermissions.Read | UserPagePermissions.Execute)))
        {
            return false;
        }
        ulong end = address + bytes;
        for (ulong p = address; p < end; p += PageSize)
        {
            if (!_pages.ContainsKey(p))
            {
                return false;
            }
        }

        try
        {
            for (ulong p = address; p < end; p += PageSize)
            {
                if (!_table!.TryProtectPage(p, permissions))
                {
                    return Fail();
                }
                _pages[p]._permissions = permissions;
                // Supervisor population remains closed even if permissions are
                // later changed back to RW within this inactive preparation.
                _pages[p]._finalized = true;
            }
            return true;
        }
        catch
        {
            _failed = true;
            throw;
        }
    }

    // Decommit retains the virtual reservation. Remove every translation
    // successfully before releasing any physical page in this operation.
    internal bool TryDecommit(ulong address, ulong bytes)
    {
        if (!IsPreparing || !_regions.Covers(address, bytes, VirtualRegionKind.Anonymous))
        {
            return false;
        }
        ulong end = address + bytes;
        for (ulong p = address; p < end; p += PageSize)
        {
            if (!_pages.TryGetValue(p, out Mapping? mapping) || mapping._page._borrowers != 0)
            {
                return false;
            }
        }

        try
        {
            for (ulong p = address; p < end; p += PageSize)
            {
                if (!_table!.TryUnmapPage(p))
                {
                    return Fail();
                }
            }
            for (ulong p = address; p < end; p += PageSize)
            {
                if (!_account.Release(_pages[p]._page))
                {
                    return Fail();
                }
                _pages.Remove(p);
            }
            return true;
        }
        catch
        {
            _failed = true;
            throw;
        }
    }

    // Metadata query, not a hardware page-table walk. No physical addresses
    // or frame handles escape this service.
    internal bool TryQuery(ulong address, out VirtualPageInfo info)
    {
        info = default;
        if (_failed || _disposed || !_regions.TryFind(address, out VirtualRegion region))
        {
            return false;
        }
        if (_pages.TryGetValue(PageBase(address), out Mapping? mapping))
        {
            info = new VirtualPageInfo(region, true, mapping._permissions, mapping._finalized);
        }
        else
        {
            info = new VirtualPageInfo(region, false, 0, false);
        }
        return true;
    }

    internal bool TrySeal()
    {
        if (!IsPreparing)
        {
            return false;
        }
        foreach (Mapping mapping in _pages.Values)
        {
            if (!mapping._finalized)
            {
                return false;
            }
        }
        if (!_lifetime.TrySeal())
        {
            return false;
        }
        _sealed = true;
        return true;
    }

    // Return false while a CPU may still use the root, while invalidation
    // acknowledgements are outstanding, or while another owner is freeing it.
    // Caller keeps this owner alive and retries after the architecture barrier.
    internal bool TryRetire()
    {
        _lifetime.RequestRetirement();
        if (!_lifetime.TryClaimReclamation())
        {
            return _lifetime.IsReclaimed;
        }
        bool success = false;
        try
        {
            _failed = true;
            // Detach every mapping before returning either table or data
            // frames. If destruction throws, retain ownership and permit retry.
            _table?.Destroy();
            _table = null;
            _account.Dispose();
            _pages.Clear();
            _regions.Clear();
            _disposed = true;
            success = true;
            return true;
        }
        finally
        {
            _lifetime.FinishReclamation(success);
        }
    }

    public void Dispose()
    {
        if (!TryRetire())
        {
            throw new InvalidOperationException("Address space is not yet quiescent.");
        }
    }
}
