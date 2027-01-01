// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Threading;
using SpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.System.Graphics;

/// <summary>
/// Accumulates dirty pixel rectangles within a fixed-size surface.
/// Any thread may mark while another one marks or clears, and nothing waits:
/// a mark that finds the tracker in use makes the whole surface dirty, and a
/// clear that does leaves everything pending. Mark pixels after writing them,
/// and clear before copying them out.
/// </summary>
internal sealed class DirtyRegionTracker
{
    private readonly Rectangle _bounds;
    private readonly Rectangle[] _regions;

    // Guards _regions and _count, and is only ever tried. Console.Write draws
    // with interrupts masked, so it would wait forever for a thread that was
    // preempted while it held the lock.
    private SpinLock _lock;
    private int _count;

    // 1 when the whole surface is dirty, whatever _regions holds. Set without
    // the lock, reset under it.
    private int _allDirty;

    // The region marked last, its left, top, right and bottom edges in 16 bits
    // each so that one load reads them all; 0 for none. Written under the lock.
    private ulong _lastRegion;

    /// <summary>
    /// Creates an initially clean tracker with bounded region storage.
    /// Create a new tracker when the surface dimensions change.
    /// </summary>
    internal DirtyRegionTracker(int width, int height, int maxRegions = 16)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRegions);

        _bounds = new Rectangle(0, 0, width, height);
        _regions = new Rectangle[maxRegions];
    }

    internal int Count => IsFull ? 1 : _count;

    internal bool IsFull => Volatile.Read(ref _allDirty) != 0;

    /// <summary>
    /// The current regions, in unspecified order. This view is valid only
    /// until the tracker is next modified. Reading it and then calling
    /// <see cref="Clear"/> is two steps: a region marked in between is
    /// discarded without having been read.
    /// </summary>
    internal ReadOnlySpan<Rectangle> Regions =>
        IsFull ? new ReadOnlySpan<Rectangle>(in _bounds) : _regions.AsSpan(0, _count);

    /// <summary>
    /// Marks a rectangle dirty after clipping it to the surface.
    /// Overlapping rectangles and rectangles sharing an edge are merged
    /// into their bounding rectangle. Corner-only contact is not merged.
    /// The bounded tracker falls back to the whole surface when necessary.
    /// </summary>
    internal void MarkDirty(Rectangle rectangle)
    {
        if (!DirtyRegionGeometry.TryClip(rectangle, _bounds.Width, _bounds.Height, out Rectangle pending))
        {
            return;
        }

        if (!_lock.TryAcquire())
        {
            MarkAllDirty();
            return;
        }

        if (!IsFull)
        {
            Add(pending);
        }

        _lock.Release();
    }

    /// <summary>
    /// Marks one pixel of the surface, which the caller has clipped and
    /// written. A pixel inside the region marked last costs a comparison, so
    /// a shape drawn point by point marks its box first.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void MarkPixel(int x, int y)
    {
        // The other CPUs see the pixel before this one reads the tracker. Clear
        // has the same barrier, so either it is seen here or its caller copies
        // the pixel.
        Interlocked.MemoryBarrier();
        if (!IsFull && !IsInLastRegion(x, y))
        {
            MarkDirty(new Rectangle(x, y, 1, 1));
        }
    }

    /// <summary>Marks the entire surface dirty, discarding individual regions.</summary>
    internal void MarkAllDirty()
    {
        Volatile.Write(ref _allDirty, 1);
    }

    /// <summary>
    /// Discards all pending invalidations. Call it before the update and mark
    /// the surface again if the update fails: a pixel drawn meanwhile is then
    /// either in the update or still pending.
    /// </summary>
    internal void Clear()
    {
        if (!_lock.TryAcquire())
        {
            return;
        }

        Interlocked.Exchange(ref _allDirty, 0);
        _count = 0;
        Volatile.Write(ref _lastRegion, 0);
        _lock.Release();

        // See MarkPixel.
        Interlocked.MemoryBarrier();
    }

    // Called with the lock held.
    private void Add(Rectangle pending)
    {
        int index = 0;
        while (index < _count)
        {
            Rectangle region = _regions[index];
            if (!CanMerge(region, pending))
            {
                index++;
                continue;
            }

            if (!DirtyRegionGeometry.TryUnion(region, pending, out pending))
            {
                // Both rectangles were clipped, so their union should fit.
                // Retain all dirty pixels even if that invariant changes.
                MarkAllDirty();
                return;
            }

            // Swap-remove without moving the other entries. A bounding union
            // can reach a region already examined, so restart after merging.
            _regions[index] = _regions[--_count];
            index = 0;
        }

        if (_count == _regions.Length || pending == _bounds)
        {
            MarkAllDirty();
            return;
        }

        _regions[_count++] = pending;
        Volatile.Write(ref _lastRegion, Pack(pending));
    }

    private bool IsInLastRegion(int x, int y)
    {
        ulong region = Volatile.Read(ref _lastRegion);
        return x >= (ushort)region && y >= (ushort)(region >> 16) && x < (ushort)(region >> 32) && y < (ushort)(region >> 48);
    }

    // A region that reaches past 65535 is not kept: its pixels are marked one
    // by one.
    private static ulong Pack(Rectangle region)
    {
        int right = region.X + region.Width;
        int bottom = region.Y + region.Height;
        return right > ushort.MaxValue || bottom > ushort.MaxValue
            ? 0
            : (uint)region.X | ((ulong)(uint)region.Y << 16) | ((ulong)(uint)right << 32) | ((ulong)(uint)bottom << 48);
    }

    // Both rectangles are non-empty and clipped to _bounds, so Right and
    // Bottom cannot overflow. A shared corner alone is not a shared edge.
    private static bool CanMerge(Rectangle first, Rectangle second)
    {
        bool overlapX = first.X < second.Right && second.X < first.Right;
        bool overlapY = first.Y < second.Bottom && second.Y < first.Bottom;
        bool touchX = first.Right == second.X || second.Right == first.X;
        bool touchY = first.Bottom == second.Y || second.Bottom == first.Y;

        return (overlapX && (overlapY || touchY)) || (overlapY && touchX);
    }
}
