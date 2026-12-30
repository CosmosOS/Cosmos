// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Drawing;

namespace Cosmos.Kernel.System.Graphics;

/// <summary>
/// Accumulates dirty pixel rectangles within a fixed-size surface.
/// Use from the owning canvas thread; this type does not synchronize access.
/// </summary>
internal sealed class DirtyRegionTracker
{
    private readonly Rectangle _bounds;
    private readonly Rectangle[] _regions;
    private int _count;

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

    internal int Count => _count;

    internal bool IsFull => _count == 1 && _regions[0] == _bounds;

    /// <summary>
    /// The current regions, in unspecified order. This view is valid only
    /// until the tracker is next modified.
    /// </summary>
    internal ReadOnlySpan<Rectangle> Regions => _regions.AsSpan(0, _count);

    /// <summary>
    /// Marks a rectangle dirty after clipping it to the surface.
    /// Overlapping rectangles and rectangles sharing an edge are merged
    /// into their bounding rectangle. Corner-only contact is not merged.
    /// The bounded tracker falls back to the whole surface when necessary.
    /// </summary>
    internal void MarkDirty(Rectangle rectangle)
    {
        if (IsFull || !DirtyRegionGeometry.TryClip(rectangle, _bounds.Width, _bounds.Height, out Rectangle pending))
        {
            return;
        }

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

        if (_count == _regions.Length)
        {
            MarkAllDirty();
            return;
        }

        _regions[_count++] = pending;
    }

    /// <summary>Marks the entire surface dirty, discarding individual regions.</summary>
    internal void MarkAllDirty()
    {
        _regions[0] = _bounds;
        _count = 1;
    }

    /// <summary>Discards all pending invalidations after a successful update.</summary>
    internal void Clear()
    {
        _count = 0;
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
