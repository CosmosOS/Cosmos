// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Drawing;
using Cosmos.Kernel.System.Graphics;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Graphics;

[TestFixture]
public class CanvasTest
{
    public class DrawRectangle : CanvasTest
    {
        [TestCase(10, 10, 20, 20, 76)]
        [TestCase(10, 10, 100, 100, 91)]
        [TestCase(10, 10, int.MaxValue - 9, int.MaxValue - 9, 91)]
        [TestCase(10, 10, int.MaxValue - 8, int.MaxValue - 8, 91)]
        [TestCase(10, 10, int.MaxValue, int.MaxValue, 91)]
        [TestCase(10, 10, int.MaxValue, 10, 116)]
        [TestCase(10, 10, 10, int.MaxValue, 84)]
        [TestCase(-5, -5, 10, 10, 9)]
        [TestCase(-10, -10, 100, 100, 0)]
        [TestCase(63, 47, int.MaxValue, int.MaxValue, 1)]
        [TestCase(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, 0)]
        [TestCase(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue, 0)]
        [TestCase(10, 10, 1, 1, 1)]
        [TestCase(10, 10, 1, int.MaxValue, 38)]
        [TestCase(10, 10, int.MaxValue, 1, 54)]
        [TestCase(10, 10, 2, 2, 4)]
        [TestCase(10, 10, 0, 20, 0)]
        [TestCase(10, 10, 20, -1, 0)]
        public void ClipsOriginalEdgesAndPaintsEachPixelOnce(int x, int y, int width, int height, int expectedCount)
        {
            const int canvasWidth = 64;
            const int canvasHeight = 48;
            long right = (long)x + width - 1;
            long bottom = (long)y + height - 1;

            foreach (Color color in new[] { Color.Red, Color.FromArgb(128, 255, 0, 0) })
            {
                Canvas canvas = new(canvasWidth, canvasHeight);
                Canvas reference = new(1, 1);
                reference.DrawPoint(color, 0, 0);
                int expectedPixel = reference.GetRawPointColor(0, 0);

                canvas.DrawRectangle(color, x, y, width, height);

                int painted = 0;
                for (int py = 0; py < canvasHeight; py++)
                {
                    for (int px = 0; px < canvasWidth; px++)
                    {
                        bool onOutline = width > 0 && height > 0 &&
                            px >= x && px <= right && py >= y && py <= bottom &&
                            (px == x || px == right || py == y || py == bottom);
                        int actual = canvas.GetRawPointColor(px, py);
                        Assert.That(actual, Is.EqualTo(onOutline ? expectedPixel : 0),
                            $"Pixel ({px}, {py}), alpha {color.A}");
                        if (actual != 0)
                        {
                            painted++;
                        }
                    }
                }

                Assert.That(painted, Is.EqualTo(expectedCount));
            }
        }
    }

    public class DrawFilledRectangle : CanvasTest
    {
        // 10 + int.MaxValue wraps to a negative edge when it is added as an int.
        [Test]
        public void WhenTheFarEdgesPassIntMaxValue_FillsTheVisiblePart()
        {
            Canvas canvas = new(64, 48);

            canvas.DrawFilledRectangle(Color.Red, 10, 10, int.MaxValue, int.MaxValue);

            int red = Color.Red.ToArgb();
            Assert.That(canvas.GetBuffer()!.Count(pixel => pixel == red), Is.EqualTo(54 * 38));
            Assert.That(canvas.GetRawPointColor(10, 10), Is.EqualTo(red));
            Assert.That(canvas.GetRawPointColor(63, 47), Is.EqualTo(red));
        }

        // Whether alpha blending is actually performed on DrawFilledRectangle
        [Test]
        public void BlendsColorsWithExistingPixels()
        {
            Canvas canvas = new(64, 48);

            Color translucent = Color.FromArgb(128, Color.Red);

            canvas.DrawFilledRectangle(Color.Red, 5, 5, 5, 5);
            canvas.DrawFilledRectangle(translucent, 10, 5, 5, 5);
            canvas.DrawFilledRectangle(Color.Empty, 15, 5, 5, 5);

            int red = Color.Red.ToArgb();
            int translucentArgb = translucent.ToArgb();
            int emptyArgb = Color.Empty.ToArgb();

            Assert.That(canvas.GetRawPointColor(5, 5), Is.EqualTo(red));
            Assert.That(canvas.GetRawPointColor(10, 5), Is.EqualTo(translucentArgb));
            Assert.That(canvas.GetRawPointColor(15, 5), Is.EqualTo(emptyArgb));
        }

        // A new canvas is transparent, and there a raw fill and a blend leave
        // the same pixel. Over an opaque background they differ.
        [Test]
        public void BlendsOverAnOpaqueCanvasAsDrawPointDoes()
        {
            Color translucent = Color.FromArgb(128, Color.Red);
            Canvas canvas = new(64, 48);
            canvas.Clear(Color.Blue);
            canvas.DrawPoint(translucent, 0, 0);

            canvas.DrawFilledRectangle(translucent, 10, 5, 5, 5);
            canvas.DrawFilledRectangle(Color.Transparent, 20, 5, 5, 5);

            Assert.That(canvas.GetRawPointColor(10, 5), Is.EqualTo(canvas.GetRawPointColor(0, 0)));
            Assert.That(canvas.GetRawPointColor(20, 5), Is.EqualTo(Color.Blue.ToArgb()));
        }
    }
}
