// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using System.Threading;

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>
/// Measures managed kernel entry to the first primary-shell input read.
/// Milestones are timestamped on the boot path without printing or allocating
/// a fresh object for each mark. The record remains available after boot.
/// </summary>
/// <remarks>
/// Starts in generated CosmosEntryPoint.Main, *after* native runtime startup;
/// it intentionally excludes firmware, bootloader and NativeAOT startup time.
/// Stopwatch is backed by the platform's monotonic counter. Its frequency
/// must be calibrated by platform initialization before managed Main runs.
/// </remarks>
public static class BootTiming
{
    private const int MaxStages = 24;
    private const double MillisecondsPerSecond = 1000.0;

    private static readonly string[] s_names = new string[MaxStages];
    private static readonly long[] s_timestamps = new long[MaxStages];
    private static int s_count;
    private static long s_startTimestamp;
    private static long s_frequency;
    private static bool s_started;
    private static bool s_finished;

    /// <summary>Whether the generated managed entry has started timing.</summary>
    public static bool HasStarted => s_started;

    /// <summary>Whether the primary shell has displayed its prompt and is about to read input.</summary>
    public static bool IsComplete => Volatile.Read(ref s_finished);

    /// <summary>Number of stages retained, including entry and shell readiness.</summary>
    public static int StageCount => s_count;

    /// <summary>Start the timer at the first timestamp captured by generated Main.</summary>
    /// <param name="startTimestamp">Stopwatch ticks captured before driver registration.</param>
    public static void Begin(long startTimestamp)
    {
        if (s_started)
        {
            return;
        }

        s_startTimestamp = startTimestamp;
        s_frequency = Stopwatch.Frequency;
        s_started = true;
        s_names[0] = "Managed kernel entry";
        s_timestamps[0] = startTimestamp;
        s_count = 1;
    }

    /// <summary>Record a completed boot milestone, ignoring calls after shell readiness.</summary>
    /// <param name="name">A constant name for the completed milestone.</param>
    public static void Mark(string name)
    {
        if (!s_started || IsComplete || s_count >= MaxStages - 1)
        {
            return;
        }

        int index = s_count;
        s_names[index] = name;
        s_timestamps[index] = Stopwatch.GetTimestamp();
        s_count = index + 1;
    }

    /// <summary>Record shell readiness exactly once and freeze the final time.</summary>
    /// <param name="name">The name of the shell-readiness milestone.</param>
    /// <returns>True only for the call that completed the measurement.</returns>
    public static bool Complete(string name)
    {
        if (!s_started || IsComplete || s_count >= MaxStages)
        {
            return false;
        }

        long finishedAt = Stopwatch.GetTimestamp();
        int index = s_count;
        s_names[index] = name;
        s_timestamps[index] = finishedAt;
        s_count = index + 1;
        Volatile.Write(ref s_finished, true);
        return true;
    }

    /// <summary>Return a stage name by its zero-based position.</summary>
    /// <param name="index">Index between zero and StageCount minus one.</param>
    public static string StageName(int index)
    {
        ValidateIndex(index);
        return s_names[index];
    }

    /// <summary>Milliseconds elapsed from managed kernel entry to the stage.</summary>
    /// <param name="index">Index between zero and StageCount minus one.</param>
    public static double ElapsedMilliseconds(int index)
    {
        ValidateIndex(index);
        return ToMilliseconds(s_timestamps[index] - s_startTimestamp);
    }

    /// <summary>Milliseconds spent between the preceding stage and this stage.</summary>
    /// <param name="index">Index between zero and StageCount minus one.</param>
    public static double StageDurationMilliseconds(int index)
    {
        ValidateIndex(index);
        if (index == 0)
        {
            return 0;
        }

        return ToMilliseconds(s_timestamps[index] - s_timestamps[index - 1]);
    }

    /// <summary>Finished kernel-to-shell duration, or zero until shell readiness.</summary>
    public static double TotalMilliseconds => IsComplete ? ElapsedMilliseconds(s_count - 1) : 0;

    private static double ToMilliseconds(long ticks)
    {
        if (ticks <= 0 || s_frequency <= 0)
        {
            return 0;
        }

        return ticks * (MillisecondsPerSecond / s_frequency);
    }

    private static void ValidateIndex(int index)
    {
        if ((uint)index >= (uint)s_count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
    }
}
