namespace Cosmos.BCL.Time;

/// <summary>
/// Kernel-neutral conversion of platform-provided clock ticks to BCL DateTime.
/// Obtaining the ticks remains the responsibility of the active kernel host.
/// </summary>
public static class DateTimeConversion
{
    private static readonly long s_epochTicks = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    /// <summary>Project valid clock ticks to UTC, using the Unix epoch when unavailable.</summary>
    public static DateTime UtcFromTicks(long ticks)
    {
        return new DateTime(ticks > 0 ? ticks : s_epochTicks, DateTimeKind.Utc);
    }

    /// <summary>
    /// Preserve the current Cosmos behaviour of marking platform ticks as local.
    /// True timezone conversion must be supplied by a later OS time service.
    /// </summary>
    public static DateTime LocalFromTicks(long ticks)
    {
        return new DateTime(ticks > 0 ? ticks : s_epochTicks, DateTimeKind.Local);
    }
}
