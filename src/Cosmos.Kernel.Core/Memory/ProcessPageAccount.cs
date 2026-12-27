// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Adapted from Cosmospolitan ProcessPageAccount: ownership, quota, leases and retirement.

namespace Cosmos.Kernel.Core.Memory;

// Inactive-space, single-owner subset. All operations, including lease returns,
// must be serialized by the caller. A live/SMP owner needs additional locking
// and TLB quiescence before it may use these reclamation operations.
internal sealed class ProcessPageAccount : IDisposable
{
    private readonly IProcessFrameAllocator _allocator;
    private Page? _head;
    private bool _closed;
    private ulong _limit;
    internal ulong Pages { get; private set; }
    internal ulong PeakPages { get; private set; }
    internal ulong Limit => _limit;
    internal bool IsClosed => _closed;

    internal ProcessPageAccount(IProcessFrameAllocator allocator, ulong limit)
    {
        _allocator = allocator;
        _limit = limit;
    }

    internal sealed class Page
    {
        internal ProcessPageAccount? _owner;
        internal ProcessFrame? _frame;
        internal Page? _next, _previous;
        internal int _borrowers;
        internal ulong PhysicalAddress => _frame!.PhysicalAddress;
        internal Span<byte> Bytes => _frame!.Bytes;
    }

    internal bool CanAllocate(ulong count) => !_closed && count != 0 && count <= _limit - Pages;
    internal bool TrySetLimit(ulong pages)
    {
        if (_closed || pages < Pages)
        {
            return false;
        }
        _limit = pages;
        return true;
    }

    internal Page? Allocate()
    {
        if (!CanAllocate(1))
        {
            return null;
        }
        // Create all ownership metadata before asking the physical allocator.
        var page = new Page();
        ProcessFrame? frame = _allocator.Allocate();
        if (frame is null)
        {
            return null;
        }
        page._frame = frame;
        page._owner = this;
        page._next = _head;
        _head?._previous = page;
        _head = page;
        Pages++;
        if (Pages > PeakPages)
        {
            PeakPages = Pages;
        }
        // The frame is already registered, so exceptional initialization is
        // recoverable via account disposal by the transaction owner.
        if (frame.Bytes.Length != (int)VirtualRegionMap.PageSize ||
            !VirtualRegionMap.Aligned(frame.PhysicalAddress))
        {
            Release(page);
            return null;
        }
        frame.Bytes.Clear();
        return page;
    }

    internal sealed class Lease : IDisposable
    {
        private readonly ProcessPageAccount _owner;
        private readonly Page _page;
        private bool _returned;
        private Lease(ProcessPageAccount owner, Page page)
        {
            _owner = owner;
            _page = page;
        }
        internal static Lease? Acquire(ProcessPageAccount owner, Page page)
        {
            if (owner._closed || page._owner != owner || page._borrowers == int.MaxValue)
            {
                return null;
            }
            var lease = new Lease(owner, page);
            page._borrowers++;
            return lease;
        }

        public void Dispose()
        {
            if (_returned)
            {
                return;
            }
            _returned = true;
            _page._borrowers--;
            if (_owner._closed && _page._borrowers == 0)
            {
                _owner.Release(_page);
            }
        }
    }

    internal Lease? Borrow(Page page) => Lease.Acquire(this, page);

    // Caller first detaches every mapping of this page. Refuse release while
    // a lease pins the frame. The allocator itself performs secure scrubbing.
    internal bool Release(Page page)
    {
        if (page._owner != this || page._borrowers != 0)
        {
            return false;
        }
        page._frame!.Dispose();
        if (page._previous is null)
        {
            _head = page._next;
        }
        else
        {
            page._previous._next = page._next;
        }
        page._next?._previous = page._previous;
        page._frame = null;
        page._owner = null;
        page._previous = page._next = null;
        Pages--;
        return true;
    }

    public void Dispose()
    {
        _closed = true;
        // A pinned page stays owned until the last lease is returned. Repeated
        // disposal is also safe and retries a previously failed frame release.
        Page? page = _head;
        while (page is not null)
        {
            Page? next = page._next;
            if (page._borrowers == 0)
            {
                Release(page);
            }
            page = next;
        }
    }
}
