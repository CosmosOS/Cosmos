// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System.Drawing;
using Cosmos.Kernel.System.Graphics;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Graphics;

[TestFixture]
public sealed class DirtyRegionTrackerTests
{
    [Test]
    public void StartsClean()
    {
        DirtyRegionTracker tracker = new(100, 80);
        Assert.That(tracker.Count, Is.Zero);
        Assert.That(tracker.Regions.Length, Is.Zero);
        Assert.That(tracker.IsFull, Is.False);
    }

    [TestCase(0, 80, 16)]
    [TestCase(-1, 80, 16)]
    [TestCase(100, 0, 16)]
    [TestCase(100, -1, 16)]
    [TestCase(100, 80, 0)]
    [TestCase(100, 80, -1)]
    public void RejectsInvalidSurfaceOrCapacity(int width, int height, int maxRegions)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DirtyRegionTracker(width, height, maxRegions));
    }

    [TestCase(10, 20, 30, 40, 10, 20, 30, 40)]
    [TestCase(-10, -20, 30, 40, 0, 0, 20, 20)]
    [TestCase(90, 70, int.MaxValue, int.MaxValue, 90, 70, 10, 10)]
    [TestCase(99, 79, 1, 1, 99, 79, 1, 1)]
    public void MarksOnlyVisiblePixels(int x, int y, int width, int height,
        int left, int top, int columns, int rows)
    {
        DirtyRegionTracker tracker = new(100, 80);
        tracker.MarkDirty(new Rectangle(x, y, width, height));

        Assert.That(tracker.Count, Is.EqualTo(1));
        Assert.That(tracker.Regions[0], Is.EqualTo(new Rectangle(left, top, columns, rows)));
    }

    [TestCase(100, 0, 1, 1)]
    [TestCase(0, 80, 1, 1)]
    [TestCase(-10, 0, 10, 10)]
    [TestCase(0, 0, 0, 10)]
    [TestCase(0, 0, 10, -1)]
    [TestCase(int.MinValue, 0, int.MaxValue, 10)]
    [TestCase(int.MaxValue, 0, int.MaxValue, 10)]
    public void IgnoresEmptyOrInvisibleRectangles(int x, int y, int width, int height)
    {
        DirtyRegionTracker tracker = new(100, 80);
        tracker.MarkDirty(new Rectangle(x, y, width, height));
        Assert.That(tracker.Count, Is.Zero);
    }

    [TestCase(5, 5, 10, 10, 0, 0, 15, 15)]
    [TestCase(2, 2, 3, 3, 0, 0, 10, 10)]
    [TestCase(0, 0, 10, 10, 0, 0, 10, 10)]
    [TestCase(10, 2, 5, 4, 0, 0, 15, 10)]
    [TestCase(2, 10, 4, 5, 0, 0, 10, 15)]
    public void MergesOverlapContainmentAndSharedEdges(int x, int y, int width, int height,
        int left, int top, int columns, int rows)
    {
        DirtyRegionTracker tracker = new(100, 80);
        tracker.MarkDirty(new Rectangle(0, 0, 10, 10));
        tracker.MarkDirty(new Rectangle(x, y, width, height));

        Assert.That(tracker.Count, Is.EqualTo(1));
        Assert.That(tracker.Regions[0], Is.EqualTo(new Rectangle(left, top, columns, rows)));
    }

    [TestCase(10, 10)]
    [TestCase(11, 0)]
    [TestCase(0, 11)]
    public void KeepsSeparatedOrCornerTouchingRectangles(int x, int y)
    {
        DirtyRegionTracker tracker = new(100, 80);
        Rectangle first = new(0, 0, 10, 10);
        Rectangle second = new(x, y, 5, 5);
        tracker.MarkDirty(first);
        tracker.MarkDirty(second);

        Assert.That(tracker.Regions.ToArray(), Is.EquivalentTo(new[] { first, second }));
    }

    [Test]
    public void BridgingRectangleMergesBothNeighbours()
    {
        DirtyRegionTracker tracker = new(100, 80);
        tracker.MarkDirty(new Rectangle(0, 0, 2, 2));
        tracker.MarkDirty(new Rectangle(4, 0, 2, 2));
        tracker.MarkDirty(new Rectangle(2, 0, 2, 2));

        Assert.That(tracker.Regions.ToArray(), Is.EqualTo(new[] { new Rectangle(0, 0, 6, 2) }));
    }

    [Test]
    public void BoundingUnionRevisitsPreviouslyExaminedRegions()
    {
        DirtyRegionTracker tracker = new(100, 80);
        tracker.MarkDirty(new Rectangle(0, 0, 2, 2));
        tracker.MarkDirty(new Rectangle(4, 0, 2, 5));
        tracker.MarkDirty(new Rectangle(1, 3, 4, 1));

        Assert.That(tracker.Regions.ToArray(), Is.EqualTo(new[] { new Rectangle(0, 0, 6, 5) }));
    }

    [Test]
    public void CapacityIsUsedBeforeFallingBack()
    {
        DirtyRegionTracker tracker = new(100, 80, maxRegions: 2);
        tracker.MarkDirty(new Rectangle(0, 0, 1, 1));
        tracker.MarkDirty(new Rectangle(5, 5, 1, 1));
        Assert.That(tracker.Count, Is.EqualTo(2));
        Assert.That(tracker.IsFull, Is.False);

        tracker.MarkDirty(new Rectangle(10, 10, 1, 1));
        Assert.That(tracker.IsFull, Is.True);
        Assert.That(tracker.Regions.ToArray(), Is.EqualTo(new[] { new Rectangle(0, 0, 100, 80) }));
    }

    [Test]
    public void MergingAtCapacityDoesNotForceFullUpdate()
    {
        DirtyRegionTracker tracker = new(100, 80, maxRegions: 1);
        tracker.MarkDirty(new Rectangle(0, 0, 2, 2));
        tracker.MarkDirty(new Rectangle(2, 0, 2, 2));

        Assert.That(tracker.IsFull, Is.False);
        Assert.That(tracker.Regions.ToArray(), Is.EqualTo(new[] { new Rectangle(0, 0, 4, 2) }));
    }

    [Test]
    public void InvalidMarkAtCapacityDoesNotForceFullUpdate()
    {
        DirtyRegionTracker tracker = new(100, 80, maxRegions: 1);
        tracker.MarkDirty(new Rectangle(0, 0, 2, 2));
        tracker.MarkDirty(new Rectangle(100, 80, 1, 1));

        Assert.That(tracker.IsFull, Is.False);
        Assert.That(tracker.Count, Is.EqualTo(1));
    }

    [Test]
    public void MarkAllDirtyIsIdempotentAndOverridesSmallerRegions()
    {
        DirtyRegionTracker tracker = new(100, 80);
        tracker.MarkDirty(new Rectangle(10, 10, 2, 2));
        tracker.MarkAllDirty();
        tracker.MarkAllDirty();
        tracker.MarkDirty(new Rectangle(5, 5, 1, 1));

        Assert.That(tracker.IsFull, Is.True);
        Assert.That(tracker.Regions.ToArray(), Is.EqualTo(new[] { new Rectangle(0, 0, 100, 80) }));
    }

    [Test]
    public void UnionCoveringSurfaceIsRecognisedAsFull()
    {
        DirtyRegionTracker tracker = new(4, 4);
        tracker.MarkDirty(new Rectangle(0, 0, 2, 4));
        tracker.MarkDirty(new Rectangle(2, 0, 2, 4));

        Assert.That(tracker.IsFull, Is.True);
        Assert.That(tracker.Count, Is.EqualTo(1));
    }

    [Test]
    public void ClearRestoresCleanStateAndAllowsReuse()
    {
        DirtyRegionTracker tracker = new(100, 80);
        tracker.MarkAllDirty();
        tracker.Clear();
        tracker.Clear();
        Assert.That(tracker.Count, Is.Zero);
        Assert.That(tracker.IsFull, Is.False);

        Rectangle next = new(70, 60, 3, 4);
        tracker.MarkDirty(next);
        Assert.That(tracker.Regions.ToArray(), Is.EqualTo(new[] { next }));
    }

    [Test]
    public void MaximumSurfaceEdgesDoNotWrap()
    {
        DirtyRegionTracker tracker = new(int.MaxValue, int.MaxValue);
        tracker.MarkDirty(new Rectangle(int.MaxValue - 2, int.MaxValue - 2, int.MaxValue, int.MaxValue));

        Assert.That(tracker.Regions.ToArray(),
            Is.EqualTo(new[] { new Rectangle(int.MaxValue - 2, int.MaxValue - 2, 2, 2) }));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(4)]
    [TestCase(16)]
    public void AccumulationNeverLosesDirtyPixels(int capacity)
    {
        const int width = 12;
        const int height = 10;
        DirtyRegionTracker tracker = new(width, height, capacity);
        bool[,] expected = new bool[width, height];
        Random random = new(3460);

        for (int step = 0; step < 200; step++)
        {
            if (step % 20 == 0)
            {
                tracker.Clear();
                Array.Clear(expected);
            }

            Rectangle input = new(random.Next(-3, width + 3), random.Next(-3, height + 3),
                random.Next(-1, 5), random.Next(-1, 5));
            tracker.MarkDirty(input);

            Assert.That(tracker.Count, Is.LessThanOrEqualTo(capacity));
            foreach (Rectangle region in tracker.Regions)
            {
                Assert.That(region.X, Is.GreaterThanOrEqualTo(0));
                Assert.That(region.Y, Is.GreaterThanOrEqualTo(0));
                Assert.That(region.Right, Is.LessThanOrEqualTo(width));
                Assert.That(region.Bottom, Is.LessThanOrEqualTo(height));
                Assert.That(region.Width, Is.Positive);
                Assert.That(region.Height, Is.Positive);
            }

            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    expected[x, y] |= input.Contains(x, y);
                    int hits = 0;
                    foreach (Rectangle region in tracker.Regions)
                    {
                        if (region.Contains(x, y))
                        {
                            hits++;
                        }
                    }

                    Assert.That(hits, Is.LessThanOrEqualTo(1), "Tracked rectangles must not overlap");
                    if (expected[x, y])
                    {
                        Assert.That(hits, Is.EqualTo(1), $"Dirty pixel lost at ({x}, {y}) on step {step}");
                    }
                }
            }
        }
    }
}
