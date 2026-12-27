// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics;
using Cosmos.Kernel.System;
using Cosmos.TestRunner.Framework;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.ClockWithoutTimer;

public partial class Kernel : Cosmos.Kernel.System.Kernel
{
    protected override void BeforeRun()
    {
        TR.Start("Clock without timer interrupts", expectedTests: 3);
        TR.Run("FeatureSwitches", () =>
        {
            Assert.False(KernelFeatures.Timer, "Timer must be disabled");
            Assert.True(KernelFeatures.Interrupts == ExpectedInterrupts, "Incorrect interrupt configuration");
        });

        TR.Run("DateTime_ValidAndConsistent", () =>
        {
            DateTime utc = DateTime.UtcNow;
            Assert.True(utc.Year >= 2025, "UTC must be current, not either existing fallback epoch");
            Assert.True(utc.Kind == DateTimeKind.Utc, "UtcNow must be UTC");
            DateTime before = DateTime.Now;
            DateTime today = DateTime.Today;
            DateTime after = DateTime.Now;
            Assert.True(before.Kind == DateTimeKind.Local, "Now must be Local");
            Assert.True(today.Kind == DateTimeKind.Local, "Today must be Local");
            Assert.True(today == before.Date || today == after.Date, "Today must be midnight, including rollover");
            Assert.True(before.Ticks >= utc.Ticks, "Local clock uses UTC until timezone support is available");
        });

        TR.Run("ClockAndTickCount_Advance", () =>
        {
            DateTime start = DateTime.UtcNow;
            long tickStart = Environment.TickCount64;
            // Poll the hardware counter: Thread.Sleep would require the scheduler.
            long counterStart = Stopwatch.GetTimestamp();
            long wait = Stopwatch.Frequency / 10;
            Assert.True(wait > 0, "Counter frequency must be positive");
#if ARCH_X64
            // The clock and Stopwatch both divide by this frequency, so the
            // comparisons below hold with a wrong one.
            Assert.True(Stopwatch.Frequency != 1_000_000_000, "TSC must be calibrated, not left at its 1 GHz default");
#endif
            while (Stopwatch.GetTimestamp() - counterStart < wait) { }

            Assert.True(DateTime.UtcNow - start >= TimeSpan.FromMilliseconds(50), "Wall clock must advance by at least 50ms");
            Assert.True(Environment.TickCount64 - tickStart >= 50, "TickCount64 must advance by at least 50ms");
        });

        TR.Finish();
    }

    protected override void Run() => Stop();

    protected override void AfterRun()
    {
        TR.Complete();
        Cosmos.Kernel.System.Power.Halt();
    }
}
