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
        internal ProcessPageAccount? Owner;
        internal ProcessFrame? Frame;
        internal Page? Next, Previous;
        internal int Borrowers;
        internal ulong PhysicalAddress => Frame!.PhysicalAddress;
        internal Span<byte> Bytes => Frame!.Bytes;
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
        page.Frame = frame;
        page.Owner = this;
        page.Next = _head;
        _head?.Previous = page;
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
            if (owner._closed || page.Owner != owner || page.Borrowers == int.MaxValue)
            {
                return null;
            }
            var lease = new Lease(owner, page);
            page.Borrowers++;
            return lease;
        }

        public void Dispose()
        {
            if (_returned)
            {
                return;
            }
            _returned = true;
            _page.Borrowers--;
            if (_owner._closed && _page.Borrowers == 0)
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
        if (page.Owner != this || page.Borrowers != 0)
        {
            return false;
        }
        page.Frame!.Dispose();
        if (page.Previous is null)
        {
            _head = page.Next;
        }
        else
        {
            page.Previous.Next = page.Next;
        }
        page.Next?.Previous = page.Previous;
        page.Frame = null;
        page.Owner = null;
        page.Previous = page.Next = null;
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
            Page? next = page.Next;
            if (page.Borrowers == 0)
            {
                Release(page);
            }
            page = next;
        }
    }
}
