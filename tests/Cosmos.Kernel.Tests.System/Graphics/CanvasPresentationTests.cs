// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Drawing;
using System.Runtime.InteropServices;
using Cosmos.Kernel.HAL.Devices.Display;
using Cosmos.Kernel.HAL.DriverKit.Engine;
using Cosmos.Kernel.HAL.DriverKit.Resources;
using Cosmos.Kernel.System.Graphics;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Graphics;

/// <summary>What <see cref="Canvas.Display"/> does to the pending regions, on a display whose framebuffer is an array.</summary>
[TestFixture]
public sealed class CanvasPresentationTests
{
    private const int Width = 64;
    private const int Height = 48;

    [Test]
    public void CompleteDisplayLeavesNothingPending()
    {
        using ArrayDisplay display = new();
        Canvas canvas = display.CreateCanvas();
        canvas.DrawPoint(Color.Red, 3, 5);
        canvas.Display();
        Assert.That(display.PixelAt(3, 5), Is.EqualTo(Color.Red.ToArgb()));
        Assert.That(canvas.DirtyRegions.ToArray(), Is.Empty);
    }

    // The flush stands for a thread that draws while another is in Display.
    [Test]
    public void DrawDuringDisplayStaysPending()
    {
        using ArrayDisplay display = new();
        Canvas canvas = display.CreateCanvas();
        display.OnFlush = () => canvas.DrawPoint(Color.Red, 3, 5);
        canvas.Display();
        Assert.That(display.PixelAt(3, 5), Is.Zero);
        Assert.That(canvas.DirtyRegions.ToArray(), Is.EqualTo(new[] { new Rectangle(3, 5, 1, 1) }));
    }

    // Display swallows the first exception, a display being withdrawn, and
    // lets the second one out.
    [TestCase(true)]
    [TestCase(false)]
    public void FailedDisplayKeepsTheSurfacePending(bool withdrawn)
    {
        using ArrayDisplay display = new();
        Canvas canvas = display.CreateCanvas();
        canvas.Display();
        display.OnFlush = () => throw (withdrawn ? new InvalidOperationException() : new NotSupportedException());
        if (withdrawn)
        {
            canvas.Display();
        }
        else
        {
            Assert.Throws<NotSupportedException>(canvas.Display);
        }

        Assert.That(canvas.DirtyRegions.ToArray(), Is.EqualTo(new[] { new Rectangle(0, 0, Width, Height) }));
    }

    // Each round, one Display runs while the drawers draw, in halves of the
    // canvas that do not overlap. Once all of them are done, a pixel that is
    // not on the display has to be in a pending region.
    [Test]
    public void DrawingWhileAnotherThreadDisplaysLosesNothing(
        [Values("points", "circle", "rectangle", "canvas")] string shape, [Values(1, 2)] int drawers)
    {
        const int rounds = 1000;
        using ArrayDisplay display = new();
        Canvas canvas = display.CreateCanvas();
        using Barrier barrier = new(drawers + 1);
        Exception? thrown = null;
        Thread[] threads = new Thread[drawers];
        for (int i = 0; i < drawers; i++)
        {
            int left = i * (Width / 2);
            threads[i] = new Thread(() =>
            {
                Canvas layer = new(24, 40);
                for (int round = 1; round <= rounds; round++)
                {
                    barrier.SignalAndWait();
                    try
                    {
                        Draw(canvas, layer, shape, Color.FromArgb(255, Color.FromArgb(round * 0x9E3779)), left);
                    }
                    catch (Exception exception)
                    {
                        thrown = exception;
                    }

                    barrier.SignalAndWait();
                }
            });
            threads[i].Start();
        }

        int lost = 0;
        for (int round = 1; round <= rounds; round++)
        {
            barrier.SignalAndWait();
            Thread.SpinWait(round % 100);
            canvas.Display();
            barrier.SignalAndWait();

            // Reading a broken tracker can throw too, and the drawers wait for
            // the next round either way.
            try
            {
                lost += CountLostPixels(canvas, display);
            }
            catch (Exception exception)
            {
                thrown = exception;
            }

            canvas.Display();
        }

        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        Assert.That(thrown, Is.Null);
        Assert.That(lost, Is.Zero, "pixels neither on the display nor pending");
    }

    // The block draws are translucent, which takes them longer than a copy: long
    // enough for a Display to fall inside.
    private static void Draw(Canvas canvas, Canvas layer, string shape, Color color, int left)
    {
        switch (shape)
        {
            case "points":
                for (int i = 0; i < 24 * 40; i++)
                {
                    canvas.DrawPoint(color, left + (i % 24), 4 + (i / 24));
                }

                break;
            case "circle":
                canvas.DrawFilledCircle(color, left + 15, 24, 14);
                break;
            case "rectangle":
                canvas.DrawFilledRectangle(Color.FromArgb(128, color), left, 4, 24, 40);
                break;
            default:
                layer.Clear(color);
                canvas.DrawCanvas(layer, left, 4, opacity: 128);
                break;
        }
    }

    private static int CountLostPixels(Canvas canvas, ArrayDisplay display)
    {
        Rectangle[] pending = canvas.DirtyRegions.ToArray();
        int lost = 0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (canvas.GetRawPointColor(x, y) != display.PixelAt(x, y) && !Array.Exists(pending, region => region.Contains(x, y)))
                {
                    lost++;
                }
            }
        }

        return lost;
    }

    private sealed class ArrayDisplay : IDisplay, IDisposable
    {
        private readonly int[] _pixels = new int[Width * Height];
        private GCHandle _handle;

        public string Name => "array";

        public DisplayMode Mode { get; } = new(Width, Height, Width * sizeof(int), 32);

        public DeviceRegion? Framebuffer { get; }

        internal Action? OnFlush { get; set; }

        internal ArrayDisplay()
        {
            _handle = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
            Framebuffer = new DeviceRegion((ulong)_handle.AddrOfPinnedObject(), Width * Height * sizeof(int), default);
        }

        public void Flush(int x, int y, int width, int height) => OnFlush?.Invoke();

        public void Dispose() => _handle.Free();

        internal int PixelAt(int x, int y) => _pixels[(y * Width) + x];

        internal Canvas CreateCanvas() => new(new DisplayDevice(new PublishedDevice(default, Name, this, null, default)), null);
    }
}
