// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.Graphics;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Graphics;

[TestFixture]
public class TerminalScrollbackTest
{
    [Test]
    public void PagePreservesCellColoursAndLiveContents()
    {
        TerminalScrollback<Cell> history = new();
        history.Reset(1);
        Cell old = new('a', 0x112233, 0x445566);
        Cell current = new('b', 0xAABBCC, 0xDDEEFF);
        Cell[] live = [old, current];
        history.RememberTopRow(live);
        live[0] = current;

        Assert.That(history.Page(1, 2), Is.True);
        Cell displayed = history.DisplayCell(live, 0, 0);
        Assert.That(displayed.Char, Is.EqualTo('a'));
        Assert.That(displayed.ForegroundColor, Is.EqualTo(old.ForegroundColor));
        Assert.That(displayed.BackgroundColor, Is.EqualTo(old.BackgroundColor));
        Assert.That(history.DisplayCell(live, 1, 0).Char, Is.EqualTo('b'));
        Assert.That(live[0].Char, Is.EqualTo('b'));
        Assert.That(history.Page(-1, 2), Is.True);
        Assert.That(history.Offset, Is.Zero);
        Assert.That(history.DisplayCell(live, 0, 0).Char, Is.EqualTo('b'));
    }

    [Test]
    public void RingOverflowAndResizeHaveDefinedBounds()
    {
        TerminalScrollback<int> history = new();
        history.Reset(1);
        int[] live = [0, 0, 0];
        for (int i = 0; i < 600; i++)
        {
            live[0] = i;
            history.RememberTopRow(live);
        }

        while (history.Page(1, 3))
        {
        }

        Assert.That(history.Offset, Is.EqualTo(512));
        Assert.That(history.DisplayCell(live, 0, 0), Is.EqualTo(88));
        live[0] = 600;
        Assert.That(history.RememberTopRow(live), Is.True);
        Assert.That(history.DisplayCell(live, 0, 0), Is.EqualTo(89));

        history.Reset(2);
        Assert.That(history.Offset, Is.Zero);
        Assert.That(history.Page(1, 3), Is.False);
    }

    [Test]
    public void NewOutputKeepsHistoricalViewportAnchoredUntilRingOverwritesIt()
    {
        TerminalScrollback<int> history = new();
        history.Reset(1);
        int[] live = [10, 11];
        history.RememberTopRow(live);
        live[0] = 11;
        live[1] = 12;
        history.Page(1, 2);
        Assert.That(history.DisplayCell(live, 0, 0), Is.EqualTo(10));
        Assert.That(history.RememberTopRow(live), Is.False);
        live[0] = 12;
        live[1] = 13;
        Assert.That(history.DisplayCell(live, 0, 0), Is.EqualTo(10));
        Assert.That(history.DisplayCell(live, 1, 0), Is.EqualTo(11));
        Assert.That(history.ShowLatest(), Is.True);
        Assert.That(history.DisplayCell(live, 0, 0), Is.EqualTo(12));
    }
}
