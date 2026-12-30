// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Drawing;
using Cosmos.Kernel.System.Graphics;
using NUnit.Framework;
using Bitmap = Cosmos.Kernel.System.Graphics.Bitmap;
using Font = Cosmos.Kernel.System.Graphics.Fonts.Font;
using TrueTypeFont = Cosmos.Kernel.System.Graphics.Fonts.TrueTypeFont;

namespace Cosmos.Kernel.Tests.System.Graphics;

[TestFixture]
public sealed class CanvasDirtyRegionTests
{
    // Twenty letters that do not touch, more than the tracker keeps regions.
    private static readonly string s_spacedText = string.Concat(Enumerable.Repeat("A ", 20));

    private static Canvas CleanCanvas(int width = 32, int height = 24)
    {
        Canvas canvas = new(width, height);
        canvas.ClearDirtyRegions();
        return canvas;
    }

    private static void AssertRegions(Canvas canvas, params Rectangle[] expected)
    {
        Assert.That(canvas.DirtyRegions.ToArray(), Is.EquivalentTo(expected));
    }

    [Test]
    public void NewCanvasStartsFullyDirty()
    {
        Canvas canvas = new(32, 24);
        AssertRegions(canvas, new Rectangle(0, 0, 32, 24));
        canvas.ClearDirtyRegions();
        AssertRegions(canvas);
    }

    [TestCase(0, 24)]
    [TestCase(32, 0)]
    [TestCase(0, 0)]
    public void EmptyCanvasCanDrawAndClear(int width, int height)
    {
        Canvas canvas = new(width, height);
        canvas.Clear(Color.Red);
        canvas.DrawPoint(Color.Red, 0, 0);
        canvas.DrawFilledRectangle(Color.Red, 0, 0, 5, 5);
        canvas.GetBuffer();
        canvas.ClearDirtyRegions();
        AssertRegions(canvas);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void PointOverloadsTrackVisibleWrites(int overload)
    {
        Canvas canvas = CleanCanvas();
        switch (overload)
        {
            case 0: canvas.DrawPoint(Color.Red, 3, 5); break;
            case 1: canvas.DrawPoint(0xFF112233u, 3, 5); break;
            case 2: canvas.DrawPoint(0, 3, 5); break; // Raw transparent writes still count.
            default: canvas.DrawPoint(Color.FromArgb(128, Color.Red), 3, 5); break;
        }

        AssertRegions(canvas, new Rectangle(3, 5, 1, 1));
    }

    [Test]
    public void InvisiblePointsAndTransparentColourDoNotInvalidate()
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawPoint(Color.Transparent, 3, 5);
        canvas.DrawPoint(Color.Red, -1, 5);
        canvas.DrawPoint(123u, 32, 0);
        canvas.DrawPoint(123, 0, 24);
        AssertRegions(canvas);
    }

    [Test]
    public void AdjacentAndSeparatedPointsUseTheTracker()
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawPoint(Color.Red, 3, 5);
        canvas.DrawPoint(Color.Red, 4, 5);
        canvas.DrawPoint(Color.Red, 20, 10);
        AssertRegions(canvas, new Rectangle(3, 5, 2, 1), new Rectangle(20, 10, 1, 1));
    }

    [Test]
    public void ClearInvalidatesEntireSurface()
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawPoint(Color.Red, 3, 5);
        canvas.Clear(Color.Blue);
        AssertRegions(canvas, new Rectangle(0, 0, 32, 24));
    }

    [TestCase(-3, -2, 8, 6, 0, 0, 5, 4)]
    [TestCase(30, 22, int.MaxValue, int.MaxValue, 30, 22, 2, 2)]
    [TestCase(5, 6, 4, -1, 5, 6, 4, 4)]
    public void FilledRectanglesTrackClippedBounds(int x, int y, int width, int height,
        int left, int top, int columns, int rows)
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawFilledRectangle(Color.Blue, x, y, width, height);
        AssertRegions(canvas, new Rectangle(left, top, columns, rows));
    }

    [Test]
    public void InvisibleRectanglesDoNotInvalidate()
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawFilledRectangle(Color.Red, 32, 0, 1, 1);
        canvas.DrawFilledRectangle(Color.Red, 0, 0, 0, 6);
        canvas.DrawFilledRectangle(Color.Red, int.MinValue, 0, int.MaxValue, 10);
        AssertRegions(canvas);
    }

    [Test]
    public void TransparentFilledRectangleDoesNotInvalidate()
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawFilledRectangle(Color.Transparent, 3, 5, 4, 6);
        AssertRegions(canvas);
        Assert.That(canvas.GetRawPointColor(3, 5), Is.Zero);
    }

    [Test]
    public void TranslucentFilledRectangleBlendsAndTracksClippedDestination()
    {
        Canvas canvas = CleanCanvas();
        canvas.Clear(Color.Blue);
        canvas.ClearDirtyRegions();
        Color foreground = Color.FromArgb(128, Color.Red);

        Canvas reference = CleanCanvas(1, 1);
        reference.Clear(Color.Blue);
        reference.DrawPoint(foreground, 0, 0);

        canvas.DrawFilledRectangle(foreground, 30, 22, 4, 4);
        AssertRegions(canvas, new Rectangle(30, 22, 2, 2));
        Assert.That(canvas.GetRawPointColor(30, 22), Is.EqualTo(reference.GetRawPointColor(0, 0)));
        Assert.That(canvas.GetRawPointColor(31, 23), Is.EqualTo(reference.GetRawPointColor(0, 0)));
        Assert.That(canvas.GetRawPointColor(29, 22), Is.EqualTo(Color.Blue.ToArgb()));
    }

    [Test]
    public void OutlineSurroundingCanvasWithoutVisibleEdgesDoesNotInvalidate()
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawRectangle(Color.Red, -1, -1, 34, 26);
        AssertRegions(canvas);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ArrayDrawsTrackClippedDestination(bool raw)
    {
        Canvas canvas = CleanCanvas();
        if (raw)
        {
            canvas.DrawArray(new int[13], -1, 22, 4, 3, 1);
        }
        else
        {
            canvas.DrawArray(new Color[12], -1, 22, 4, 3);
        }

        AssertRegions(canvas, new Rectangle(0, 22, 3, 2));
    }

    [Test]
    public void PartialArrayWriteBeforeExceptionRemainsTracked()
    {
        Canvas canvas = CleanCanvas();
        int[] pixels = { 1, 2 };
        Assert.Catch<ArgumentException>(() => canvas.DrawArray(pixels, 3, 5, 2, 2));
        Assert.That(canvas.GetRawPointColor(3, 5), Is.EqualTo(1));
        AssertRegions(canvas, new Rectangle(3, 5, 2, 2));
    }

    [Test]
    public void CopiesTrackDestinationNotSource()
    {
        Canvas canvas = CleanCanvas();
        canvas.CopyPixels(-1, 0, 10, 12, 4, 3);
        AssertRegions(canvas, new Rectangle(11, 12, 3, 3));
    }

    [Test]
    public void MoveTracksBothDestinationAndErasedSource()
    {
        Canvas canvas = CleanCanvas();
        canvas.MovePixel(3, 5, 20, 15);
        AssertRegions(canvas, new Rectangle(3, 5, 1, 1), new Rectangle(20, 15, 1, 1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CanvasBlitsTrackDestinationWithoutExposingSource(bool scaled)
    {
        Canvas source = CleanCanvas(4, 3);
        source.Clear(Color.Red);
        source.ClearDirtyRegions();
        Canvas canvas = CleanCanvas();
        if (scaled)
        {
            canvas.DrawCanvas(source, 30, 20, 8, 6);
            AssertRegions(canvas, new Rectangle(30, 20, 2, 4));
        }
        else
        {
            canvas.DrawCanvas(source, 30, 20);
            AssertRegions(canvas, new Rectangle(30, 20, 2, 3));
        }

        AssertRegions(source);
    }

    [TestCase(0, 2, 3)]
    [TestCase(1, 2, 4)]
    [TestCase(2, 2, 4)]
    [TestCase(3, 2, 2)]
    public void ImageDrawsTrackClippedDestination(int operation, int columns, int rows)
    {
        Canvas canvas = CleanCanvas();
        Bitmap image = new(4, 3, ColorDepth.ColorDepth32);
        Array.Fill(image.RawData, Color.Red.ToArgb());
        switch (operation)
        {
            case 0: canvas.DrawImage(image, 30, 20); break;
            case 1: canvas.DrawImage(image, 30, 20, 8, 6); break;
            case 2: canvas.DrawImage(image, new Rectangle(30, 20, 8, 6), new Rectangle(1, 0, 2, 3)); break;
            default: canvas.CroppedDrawImage(image, 30, 20, 2, 2); break;
        }

        AssertRegions(canvas, new Rectangle(30, 20, columns, rows));
    }

    [Test]
    public void ZeroOpacityAndOffscreenBlitsDoNotInvalidate()
    {
        Canvas canvas = CleanCanvas();
        Canvas source = new(4, 3);
        Bitmap image = new(4, 3, ColorDepth.ColorDepth32);
        canvas.DrawCanvas(source, 0, 0, opacity: 0);
        canvas.DrawCanvas(source, 0, 0, 8, 6, opacity: 0);
        canvas.DrawImage(image, 0, 0, opacity: 0);
        canvas.DrawImage(image, 0, 0, 8, 6, opacity: 0);
        canvas.DrawImage(image, 32, 0);
        canvas.DrawImage(image, 0, 24, 8, 6);
        AssertRegions(canvas);
    }

    [TestCase("line")]
    [TestCase("rectangle")]
    [TestCase("circle")]
    [TestCase("filled circle")]
    [TestCase("ellipse")]
    [TestCase("filled ellipse")]
    [TestCase("arc")]
    [TestCase("polygon")]
    [TestCase("triangle")]
    [TestCase("text")]
    public void CompoundDrawingNeverMissesPaintedPixels(string operation)
    {
        Canvas canvas = CleanCanvas(64, 48);
        Color color = Color.Red;
        switch (operation)
        {
            case "line": canvas.DrawLine(color, 8, 8, 20, 16); break;
            case "rectangle": canvas.DrawRectangle(color, 8, 8, 10, 6); break;
            case "circle": canvas.DrawCircle(color, 15, 15, 5); break;
            case "filled circle": canvas.DrawFilledCircle(color, 15, 15, 5); break;
            case "ellipse": canvas.DrawEllipse(color, 15, 15, 5, 3); break;
            case "filled ellipse": canvas.DrawFilledEllipse(color, 15, 15, 5, 3); break;
            case "arc": canvas.DrawArc(color, 15, 15, 5, 3, 0, 90); break;
            case "polygon": canvas.DrawPolygon(color, new Point(8, 8), new Point(12, 9), new Point(11, 14)); break;
            case "triangle": canvas.DrawTriangle(color, 8, 8, 12, 9, 11, 14); break;
            default: canvas.DrawString("AA", new TestFont(), color, 8, 8); break;
        }

        Rectangle[] regions = canvas.DirtyRegions.ToArray();
        int painted = 0;
        for (int y = 0; y < canvas.Height; y++)
        {
            for (int x = 0; x < canvas.Width; x++)
            {
                if (canvas.GetRawPointColor(x, y) != 0)
                {
                    painted++;
                    Assert.That(Array.Exists(regions, region => region.Contains(x, y)), Is.True,
                        $"Untracked pixel ({x}, {y})");
                }
            }
        }

        Assert.That(painted, Is.Positive);
        Assert.That(regions, Is.Not.Empty);
        Assert.That(regions, Does.Not.Contain(new Rectangle(0, 0, 64, 48)));
    }

    [TestCase("line", 10, 10, 60, 50)]
    [TestCase("circle", 10, 10, 81, 81)]
    [TestCase("ellipse", 10, 20, 81, 61)]
    [TestCase("arc", 10, 20, 81, 61)]
    [TestCase("text", 10, 10, 80, 2)]
    public void ShapeDrawnPointByPointMarksItsBoxOnce(string shape, int left, int top, int columns, int rows)
    {
        Canvas canvas = CleanCanvas(128, 100);
        switch (shape)
        {
            case "line": canvas.DrawLine(Color.Red, 10, 10, 69, 59); break;
            case "circle": canvas.DrawCircle(Color.Red, 50, 50, 40); break;
            case "ellipse": canvas.DrawEllipse(Color.Red, 50, 50, 40, 30); break;
            case "arc": canvas.DrawArc(Color.Red, 50, 50, 40, 30); break;
            default: canvas.DrawString(s_spacedText, new TestFont(), Color.Red, 10, 10); break;
        }

        AssertRegions(canvas, new Rectangle(left, top, columns, rows));
    }

    [Test]
    public void TrueTypeTextDoesNotInvalidateEntireSurface()
    {
        string path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Graphics", "Fonts", "Fixtures", "DejaVuSans-Test.ttf");
        TrueTypeFont font = new(File.ReadAllBytes(path));
        Canvas canvas = CleanCanvas(640, 100);
        canvas.DrawString(s_spacedText, font, Color.Red, 10, 10);
        Assert.That(canvas.DirtyRegions.ToArray(), Has.Length.EqualTo(1));
        Assert.That(canvas.DirtyRegions[0].Height, Is.LessThan(canvas.Height));
    }

    // The tracker keeps the edges of the last region in 16 bits: 12 is 65548
    // cut to them.
    [Test]
    public void PointsAreTrackedPast16BitCoordinates()
    {
        Canvas canvas = CleanCanvas(70000, 1);
        canvas.DrawFilledRectangle(Color.Red, 65546, 0, 10, 1);
        canvas.DrawPoint(Color.Red, 12, 0);
        AssertRegions(canvas, new Rectangle(65546, 0, 10, 1), new Rectangle(12, 0, 1, 1));
    }

    [Test]
    public void ModeChangeInvalidatesNewBoundsEvenWithSameArea()
    {
        Canvas canvas = CleanCanvas(32, 24);
        canvas.DrawPoint(Color.Red, 31, 23);
        canvas.Mode = new Mode(24, 32, ColorDepth.ColorDepth32);
        AssertRegions(canvas, new Rectangle(0, 0, 24, 32));
        canvas.ClearDirtyRegions();
        canvas.DrawPoint(Color.Red, 23, 31);
        AssertRegions(canvas, new Rectangle(23, 31, 1, 1));
    }

    [Test]
    public void ExposedBufferRemainsFullyDirtyAfterResetAndSameAreaModeChange()
    {
        Canvas canvas = CleanCanvas();
        int[] buffer = canvas.GetBuffer()!;
        AssertRegions(canvas, new Rectangle(0, 0, 32, 24));
        canvas.ClearDirtyRegions();
        buffer[0] = 123;
        Assert.That(canvas.GetRawPointColor(0, 0), Is.EqualTo(123));
        AssertRegions(canvas, new Rectangle(0, 0, 32, 24));

        canvas.Mode = new Mode(24, 32, ColorDepth.ColorDepth32);
        canvas.ClearDirtyRegions();
        buffer[0] = 456;
        Assert.That(canvas.GetRawPointColor(0, 0), Is.EqualTo(456));
        AssertRegions(canvas, new Rectangle(0, 0, 24, 32));
    }

    [Test]
    public void ReplacingExposedBufferReenablesFineTracking()
    {
        Canvas canvas = CleanCanvas();
        int[] oldBuffer = canvas.GetBuffer()!;
        canvas.Mode = new Mode(10, 10, ColorDepth.ColorDepth32);
        AssertRegions(canvas, new Rectangle(0, 0, 10, 10));
        canvas.ClearDirtyRegions();
        oldBuffer[0] = 123;
        Assert.That(canvas.GetRawPointColor(0, 0), Is.Zero);
        canvas.DrawPoint(Color.Red, 5, 5);
        AssertRegions(canvas, new Rectangle(5, 5, 1, 1));
    }

    [Test]
    public void OffscreenDisplayDoesNotConsumeInvalidations()
    {
        Canvas canvas = CleanCanvas();
        canvas.DrawPoint(Color.Red, 3, 5);
        canvas.Display();
        AssertRegions(canvas, new Rectangle(3, 5, 1, 1));
    }

    [Test]
    public void ReadOnlyPixelAndImageOperationsDoNotExposeBuffer()
    {
        Canvas canvas = CleanCanvas();
        canvas.GetPointColor(0, 0);
        canvas.GetRawPointColor(0, 0);
        canvas.GetImage(0, 0, 2, 2);
        AssertRegions(canvas);
    }

    private sealed class TestFont : Font
    {
        internal TestFont() : base(2, 2, CreateData())
        {
        }

        private static byte[] CreateData()
        {
            byte[] data = new byte[256 * 2];
            data['A' * 2] = 0xC0;
            data[('A' * 2) + 1] = 0x80;
            return data;
        }
    }
}
