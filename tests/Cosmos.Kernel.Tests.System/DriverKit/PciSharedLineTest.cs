// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Kernel.HAL.DriverKit.Buses.Pci;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.DriverKit;

[TestFixture]
[TestOf(typeof(PciSharedLine))]
public class PciSharedLineTest
{
    /// <summary>Deliveries that fill the samples the line needs before it acts, and the one that starts the clock.</summary>
    private const int DeliveriesToAct = (int)PciSharedLine.SampleInterval * (PciSharedLine.StrikeLimit + 1);

    private static readonly PciLineRoute s_level = new(16, isLevelTriggered: true, isActiveLow: true);
    private static readonly PciLineRoute s_edge = new(16, isLevelTriggered: false, isActiveLow: false);

    /// <summary>A function that asserts the line when told, and stops when its handler runs unless it has none that does.</summary>
    private sealed class Member : IPciLineMember
    {
        public string Name { get; init; } = "function";
        public bool ReportsAssertion { get; init; } = true;
        public bool Acknowledges { get; init; } = true;
        public bool IsAsserting { get; set; }
        public int Runs { get; private set; }
        public bool IsSilenced { get; private set; }

        public void Deliver()
        {
            Runs++;
            if (Acknowledges)
            {
                IsAsserting = false;
            }
        }

        public void Silence()
        {
            IsSilenced = true;
            IsAsserting = false;
        }
    }

    private static PciSharedLine CreateLine(PciLineRoute route, Member first, List<IPciLineMember?> stuck)
    {
        return new PciSharedLine(route, first, line => stuck.Add(line.StuckMember));
    }

    /// <summary>Delivers the line back to back, <paramref name="raise"/> before each time.</summary>
    private static void Deliver(PciSharedLine line, int count, Action? raise = null, long ticksApart = 1)
    {
        long now = Stopwatch.Frequency * 10;
        for (int i = 0; i < count; i++)
        {
            raise?.Invoke();
            now += ticksApart;
            line.Deliver(now);
        }
    }

    [Test]
    public void Deliver_RunsEveryMember()
    {
        Member first = new();
        Member second = new();
        PciSharedLine line = CreateLine(s_level, first, []);
        Assert.That(line.TryAdd(second), Is.True);

        Deliver(line, 3);

        Assert.That((first.Runs, second.Runs), Is.EqualTo((3, 3)));
    }

    [Test]
    public void Remove_KeepsTheOthersRunning()
    {
        Member first = new();
        Member second = new();
        Member third = new();
        PciSharedLine line = CreateLine(s_level, first, []);
        line.TryAdd(second);
        line.TryAdd(third);

        line.Remove(second);
        Deliver(line, 1);

        Assert.That((first.Runs, second.Runs, third.Runs), Is.EqualTo((1, 0, 1)));
        line.Remove(first);
        line.Remove(second);
        Assert.That(line.IsEmpty, Is.False);
        line.Remove(third);
        Assert.That(line.IsEmpty, Is.True);
    }

    [Test]
    public void TryAdd_RefusedOnAnEdgeTriggeredLine()
    {
        PciSharedLine line = CreateLine(s_edge, new Member(), []);

        Assert.That(line.TryAdd(new Member()), Is.False);
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public void TryAdd_RefusedWithAFunctionThatCannotReport(bool firstReports, bool secondReports)
    {
        PciSharedLine line = CreateLine(s_level, new Member { ReportsAssertion = firstReports }, []);

        Assert.That(line.TryAdd(new Member { ReportsAssertion = secondReports }), Is.False);
    }

    [Test]
    public void Deliver_LeavesABusyLineAlone()
    {
        List<IPciLineMember?> stuck = [];
        Member busy = new();
        PciSharedLine line = CreateLine(s_level, busy, stuck);
        line.TryAdd(new Member());

        Deliver(line, DeliveriesToAct * 4, () => busy.IsAsserting = true);

        Assert.That(stuck, Is.Empty);
        Assert.That(busy.IsSilenced, Is.False);
    }

    [Test]
    public void Deliver_ReportsALineNoMemberAsserts()
    {
        List<IPciLineMember?> stuck = [];
        PciSharedLine line = CreateLine(s_level, new Member(), stuck);

        Deliver(line, DeliveriesToAct - 1);
        Assert.That(stuck, Is.Empty, "one sample short of the limit");
        Deliver(line, 1);

        Assert.That(stuck, Is.EqualTo(new IPciLineMember?[] { null }));
        Assert.That(line.IsReportPending, Is.True);
    }

    [Test]
    public void Deliver_SilencesTheMemberItsHandlerDoesNotQuiet()
    {
        List<IPciLineMember?> stuck = [];
        Member good = new();
        Member bad = new() { Acknowledges = false, IsAsserting = true };
        PciSharedLine line = CreateLine(s_level, good, stuck);
        line.TryAdd(bad);

        Deliver(line, DeliveriesToAct);

        Assert.That(stuck, Is.EqualTo(new IPciLineMember?[] { bad }));
        Assert.That((good.IsSilenced, bad.IsSilenced), Is.EqualTo((false, true)));
    }

    [Test]
    public void Deliver_LeavesASlowLineAlone()
    {
        List<IPciLineMember?> stuck = [];
        PciSharedLine line = CreateLine(s_level, new Member(), stuck);

        // A thousand deliveries nobody claims, over more than a second: odd, but the kernel runs.
        Deliver(line, DeliveriesToAct * 2, ticksApart: Stopwatch.Frequency / PciSharedLine.SampleInterval + 1);

        Assert.That(stuck, Is.Empty);
    }

    [Test]
    public void Deliver_DoesNotJudgeAFunctionThatCannotReport()
    {
        List<IPciLineMember?> stuck = [];
        PciSharedLine line = CreateLine(s_level, new Member { ReportsAssertion = false }, stuck);

        Deliver(line, DeliveriesToAct * 2);

        Assert.That(stuck, Is.Empty);
    }
}
