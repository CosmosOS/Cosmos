// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Kernel.System.Diagnostics;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Diagnostics;

[TestFixture]
public sealed class BootTimingTest
{
    [Test]
    public void TracksNamedMilestonesAndStopsAtFirstShellReadiness()
    {
        // The host-test process has no generated Cosmos entry point; supply
        // the same high-resolution timestamp that managed Main captures.
        BootTiming.Begin(Stopwatch.GetTimestamp());
        int before = BootTiming.StageCount;

        BootTiming.Mark("Driver manifest registered");
        Assert.That(BootTiming.StageCount, Is.EqualTo(before + 1));
        Assert.That(BootTiming.StageName(before), Is.EqualTo("Driver manifest registered"));
        Assert.That(BootTiming.StageDurationMilliseconds(before), Is.GreaterThanOrEqualTo(0));
        Assert.That(BootTiming.ElapsedMilliseconds(before), Is.GreaterThanOrEqualTo(0));

        Assert.That(BootTiming.Complete("Primary shell accepting input"), Is.True);
        Assert.That(BootTiming.IsComplete, Is.True);
        Assert.That(BootTiming.TotalMilliseconds, Is.GreaterThanOrEqualTo(0));
        int completedCount = BootTiming.StageCount;
        double completedElapsed = BootTiming.TotalMilliseconds;

        Assert.That(BootTiming.Complete("Second shell"), Is.False);
        BootTiming.Mark("Late event");
        Assert.That(BootTiming.StageCount, Is.EqualTo(completedCount));
        Assert.That(BootTiming.TotalMilliseconds, Is.EqualTo(completedElapsed));
        Assert.Throws<ArgumentOutOfRangeException>(() => BootTiming.StageName(completedCount));
    }
}
