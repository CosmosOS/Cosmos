// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Drawing;
using Cosmos.Kernel.System.Graphics;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Graphics;

[TestFixture]
public class CanvasTest
{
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
    }
}
