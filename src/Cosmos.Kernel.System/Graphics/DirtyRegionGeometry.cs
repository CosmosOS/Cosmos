// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System;
using System.Drawing;

namespace Cosmos.Kernel.System.Graphics;

/// <summary>
/// Pixel rectangle operations for canvas clipping and dirty region tracking.
/// Rectangles are half-open: the right and bottom edges are excluded.
/// Unclipped inputs may extend beyond int.MaxValue; use TryClip before
/// using coordinates or edges as framebuffer indexes.
/// </summary>
internal static class DirtyRegionGeometry
{
    /// <summary>
    /// Clips a rectangle to a surface starting at (0, 0).
    /// Returns false and an empty rectangle if there are no visible pixels.
    /// </summary>
    internal static bool TryClip(Rectangle rectangle, int width, int height, out Rectangle clipped)
    {
        return TryIntersect(rectangle, new Rectangle(0, 0, width, height), out clipped);
    }

    /// <summary>
    /// Returns the common pixels of two rectangles.
    /// Non-positive dimensions and touching edges have no common pixels.
    /// </summary>
    internal static bool TryIntersect(Rectangle first, Rectangle second, out Rectangle intersection)
    {
        intersection = Rectangle.Empty;
        if (first.Width <= 0 || first.Height <= 0 || second.Width <= 0 || second.Height <= 0)
        {
            return false;
        }

        int left = Math.Max(first.X, second.X);
        int top = Math.Max(first.Y, second.Y);
        long right = Math.Min((long)first.X + first.Width, (long)second.X + second.Width);
        long bottom = Math.Min((long)first.Y + first.Height, (long)second.Y + second.Height);
        return TryFromEdges(left, top, right, bottom, out intersection);
    }

    /// <summary>
    /// Returns the smallest bounding rectangle containing both inputs.
    /// Empty inputs are ignored. Returns false for two empty inputs or
    /// if the resulting width or height cannot fit in a rectangle.
    /// </summary>
    internal static bool TryUnion(Rectangle first, Rectangle second, out Rectangle union)
    {
        bool firstEmpty = first.Width <= 0 || first.Height <= 0;
        bool secondEmpty = second.Width <= 0 || second.Height <= 0;
        if (firstEmpty || secondEmpty)
        {
            union = firstEmpty && secondEmpty ? Rectangle.Empty : firstEmpty ? second : first;
            return !firstEmpty || !secondEmpty;
        }

        int left = Math.Min(first.X, second.X);
        int top = Math.Min(first.Y, second.Y);
        long right = Math.Max((long)first.X + first.Width, (long)second.X + second.Width);
        long bottom = Math.Max((long)first.Y + first.Height, (long)second.Y + second.Height);
        return TryFromEdges(left, top, right, bottom, out union);
    }

    // Widen before adding or subtracting: Rectangle.Right and Bottom use
    // int arithmetic, which can wrap for caller-supplied coordinates.
    private static bool TryFromEdges(int left, int top, long right, long bottom, out Rectangle rectangle)
    {
        long width = right - left;
        long height = bottom - top;
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue)
        {
            rectangle = Rectangle.Empty;
            return false;
        }

        rectangle = new Rectangle(left, top, (int)width, (int)height);
        return true;
    }
}
