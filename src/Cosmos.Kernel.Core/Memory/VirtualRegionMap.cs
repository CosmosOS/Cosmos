// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Range selection and reservation policy adapted from Cosmospolitan ProcessFaultMap.

namespace Cosmos.Kernel.Core.Memory;

internal enum VirtualRegionKind
{
    Anonymous,
    Guard
}

internal readonly record struct VirtualRegion(ulong Start, ulong Length, VirtualRegionKind Kind)
{
    internal ulong End => Start + Length;
}

// Single-owner metadata; reserving a range allocates no physical frames.
// Sorted, non-overlapping regions. Bounds are exclusive, page zero is excluded.
internal sealed class VirtualRegionMap
{
    internal const ulong PageSize = 4096;
    internal const ulong InitialUserLimit = 0x0000800000000000;
    private readonly List<VirtualRegion> _regions = new();
    private readonly ulong _start, _end;
    private readonly int _limit;
    internal ulong ReservedBytes { get; private set; }
    internal int Count => _regions.Count;

    internal VirtualRegionMap(ulong start, ulong end, int maximumRegions = 4096)
    {
        if (start < PageSize || end <= start || end > InitialUserLimit ||
            !Aligned(start) || !Aligned(end) || maximumRegions <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }
        _start = start;
        _end = end;
        _limit = maximumRegions;
    }

    internal static bool Aligned(ulong value) => value % PageSize == 0;
    internal bool ContainsRange(ulong address, ulong length) =>
        length != 0 && address >= _start && address < _end && length <= _end - address;
    internal bool ContainsPageRange(ulong address, ulong length) =>
        ContainsRange(address, length) && Aligned(address) && Aligned(length);

    // Binary search for the first region whose exclusive end exceeds address.
    private int FirstEndingAfter(ulong address)
    {
        int low = 0, high = _regions.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (_regions[middle].End <= address)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low;
    }

    internal bool TryReserve(ulong address, ulong length, VirtualRegionKind kind)
    {
        if (kind is not (VirtualRegionKind.Anonymous or VirtualRegionKind.Guard) ||
            !ContainsPageRange(address, length) || _regions.Count >= _limit)
        {
            return false;
        }
        int index = FirstEndingAfter(address);
        if (index < _regions.Count && _regions[index].Start < address + length)
        {
            return false;
        }
        _regions.Insert(index, new VirtualRegion(address, length, kind));
        ReservedBytes += length;
        return true;
    }

    // The caller selects a window and requested power-of-two alignment.
    // No region is inserted unless an entire free range exists.
    internal bool TryReserveAnywhere(ulong lower, ulong upper, ulong length,
        ulong alignment, VirtualRegionKind kind, out ulong address)
    {
        address = 0;
        if (lower < _start || upper > _end || lower >= upper ||
            length == 0 || !Aligned(length) || alignment < PageSize ||
            alignment > InitialUserLimit || (alignment & (alignment - 1)) != 0 ||
            length > upper - lower)
        {
            return false;
        }
        // Bounds and alignment are at most 2^47; rounding cannot overflow.
        ulong candidate = AlignUp(lower, alignment);
        int index = FirstEndingAfter(candidate);
        while (candidate < upper && length <= upper - candidate)
        {
            if (index == _regions.Count || _regions[index].Start >= candidate + length)
            {
                if (!TryReserve(candidate, length, kind))
                {
                    return false;
                }
                address = candidate;
                return true;
            }
            candidate = AlignUp(_regions[index].End, alignment);
            while (index < _regions.Count && _regions[index].End <= candidate)
            {
                index++;
            }
        }
        return false;
    }

    private static ulong AlignUp(ulong value, ulong alignment) =>
        (value + alignment - 1) & ~(alignment - 1);

    internal bool TryFind(ulong address, out VirtualRegion region)
    {
        int index = FirstEndingAfter(address);
        if (index < _regions.Count && _regions[index].Start <= address)
        {
            region = _regions[index];
            return true;
        }
        region = default;
        return false;
    }

    internal bool Covers(ulong address, ulong length, VirtualRegionKind kind) =>
        ContainsPageRange(address, length) && TryFind(address, out VirtualRegion region) &&
        region.Kind == kind && length <= region.End - address;

    // Exact release only. VM checks that no committed page remains first.
    internal bool TryRelease(ulong address, ulong length)
    {
        int index = FirstEndingAfter(address);
        if (index == _regions.Count || _regions[index].Start != address ||
            _regions[index].Length != length)
        {
            return false;
        }
        _regions.RemoveAt(index);
        ReservedBytes -= length;
        return true;
    }

    internal void Clear()
    {
        _regions.Clear();
        ReservedBytes = 0;
    }
}
