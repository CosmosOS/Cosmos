// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System.Drawing;
using Cosmos.Kernel.System.Graphics;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Graphics;

[TestFixture]
public sealed class DirtyRegionGeometryTests
{
    [TestCase(10, 20, 30, 40, 10, 20, 30, 40)]
    [TestCase(-10, -20, 30, 40, 0, 0, 20, 20)]
    [TestCase(90, 70, 30, 40, 90, 70, 10, 10)]
    [TestCase(-10, -10, 120, 100, 0, 0, 100, 80)]
    [TestCase(99, 79, 1, 1, 99, 79, 1, 1)]
    [TestCase(90, 70, int.MaxValue, int.MaxValue, 90, 70, 10, 10)]
    public void ClipReturnsVisiblePixels(int x, int y, int width, int height,
        int left, int top, int columns, int rows)
    {
        Assert.That(DirtyRegionGeometry.TryClip(new Rectangle(x, y, width, height), 100, 80, out Rectangle result), Is.True);
        Assert.That(result, Is.EqualTo(new Rectangle(left, top, columns, rows)));
    }

    [TestCase(100, 0, 1, 1)]
    [TestCase(0, 80, 1, 1)]
    [TestCase(-10, 0, 10, 10)]
    [TestCase(0, -10, 10, 10)]
    [TestCase(0, 0, 0, 10)]
    [TestCase(0, 0, 10, 0)]
    [TestCase(0, 0, -1, 10)]
    [TestCase(0, 0, 10, -1)]
    [TestCase(int.MinValue, 0, int.MaxValue, 10)]
    [TestCase(int.MaxValue, 0, int.MaxValue, 10)]
    [TestCase(int.MaxValue, 0, int.MinValue, 10)]
    public void ClipRejectsInvisibleOrInvalidRectangles(int x, int y, int width, int height)
    {
        Assert.That(DirtyRegionGeometry.TryClip(new Rectangle(x, y, width, height), 100, 80, out Rectangle result), Is.False);
        Assert.That(result, Is.EqualTo(Rectangle.Empty));
    }

    [TestCase(0, 80)]
    [TestCase(100, 0)]
    [TestCase(-1, 80)]
    [TestCase(100, -1)]
    public void ClipRejectsInvalidSurface(int width, int height)
    {
        Assert.That(DirtyRegionGeometry.TryClip(new Rectangle(0, 0, 1, 1), width, height, out Rectangle result), Is.False);
        Assert.That(result, Is.EqualTo(Rectangle.Empty));
    }

    [Test]
    public void IntersectionIsSymmetric()
    {
        Rectangle first = new(-10, -5, 30, 25);
        Rectangle second = new(5, 10, 30, 30);
        Rectangle expected = new(5, 10, 15, 10);

        Assert.That(DirtyRegionGeometry.TryIntersect(first, second, out Rectangle result), Is.True);
        Assert.That(result, Is.EqualTo(expected));
        Assert.That(DirtyRegionGeometry.TryIntersect(second, first, out result), Is.True);
        Assert.That(result, Is.EqualTo(expected));
    }

    [TestCase(10, 0, 5, 5)]
    [TestCase(0, 10, 5, 5)]
    [TestCase(20, 20, 5, 5)]
    [TestCase(1, 1, 0, 5)]
    [TestCase(1, 1, 5, -1)]
    public void IntersectionRejectsDisjointTouchingAndEmptyRectangles(int x, int y, int width, int height)
    {
        Assert.That(DirtyRegionGeometry.TryIntersect(new Rectangle(0, 0, 10, 10),
            new Rectangle(x, y, width, height), out Rectangle result), Is.False);
        Assert.That(result, Is.EqualTo(Rectangle.Empty));
    }

    [Test]
    public void IntersectionDoesNotWrapAtIntMaxValue()
    {
        Rectangle first = new(int.MaxValue - 4, int.MaxValue - 4, 10, 10);
        Rectangle second = new(int.MaxValue - 2, int.MaxValue - 2, 2, 2);
        Assert.That(DirtyRegionGeometry.TryIntersect(first, second, out Rectangle result), Is.True);
        Assert.That(result, Is.EqualTo(second));
    }

    [TestCase(5, 5, 10, 10, 0, 0, 15, 15)]
    [TestCase(2, 2, 3, 3, 0, 0, 10, 10)]
    [TestCase(10, 0, 5, 10, 0, 0, 15, 10)]
    [TestCase(20, 30, 5, 5, 0, 0, 25, 35)]
    [TestCase(-5, -8, 2, 2, -5, -8, 15, 18)]
    public void UnionReturnsBoundingRectangle(int x, int y, int width, int height,
        int left, int top, int columns, int rows)
    {
        Rectangle first = new(0, 0, 10, 10);
        Rectangle second = new(x, y, width, height);
        Rectangle expected = new(left, top, columns, rows);

        Assert.That(DirtyRegionGeometry.TryUnion(first, second, out Rectangle result), Is.True);
        Assert.That(result, Is.EqualTo(expected));
        Assert.That(DirtyRegionGeometry.TryUnion(second, first, out result), Is.True);
        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void UnionIgnoresEmptyRectangles()
    {
        Rectangle valid = new(10, 20, 30, 40);
        Rectangle invalid = new(100, 100, -1, 5);
        Assert.That(DirtyRegionGeometry.TryUnion(invalid, valid, out Rectangle result), Is.True);
        Assert.That(result, Is.EqualTo(valid));
        Assert.That(DirtyRegionGeometry.TryUnion(valid, invalid, out result), Is.True);
        Assert.That(result, Is.EqualTo(valid));
        Assert.That(DirtyRegionGeometry.TryUnion(invalid, Rectangle.Empty, out result), Is.False);
        Assert.That(result, Is.EqualTo(Rectangle.Empty));
    }

    [TestCase(int.MinValue, 0, int.MaxValue, 0)]
    [TestCase(0, int.MinValue, 0, int.MaxValue)]
    [TestCase(0, 0, int.MaxValue, 0)]
    [TestCase(0, 0, 0, int.MaxValue)]
    public void UnionRejectsUnrepresentableDimensions(int x1, int y1, int x2, int y2)
    {
        Assert.That(DirtyRegionGeometry.TryUnion(new Rectangle(x1, y1, 1, 1),
            new Rectangle(x2, y2, 1, 1), out Rectangle result), Is.False);
        Assert.That(result, Is.EqualTo(Rectangle.Empty));
    }
}
