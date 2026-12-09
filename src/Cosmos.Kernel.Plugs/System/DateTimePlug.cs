using Cosmos.BCL.Time;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.System;
#if ARCH_ARM64
using Rtc = Cosmos.Kernel.HAL.ARM64.PL031Rtc;
#else
using Rtc = Cosmos.Kernel.HAL.X64.CmosRtc;
#endif

namespace Cosmos.Kernel.Plugs.System;

/// <summary>
/// Plug for System.DateTime to provide current time functionality.
/// Uses RTC for initial boot time and hardware counter for elapsed time tracking.
/// </summary>
[Plug(typeof(DateTime))]
public static partial class DateTimePlug
{
    /// <summary>
    /// Returns the current time as DateTime ticks from the platform RTC.
    /// </summary>
    private static long GetCurrentTicks()
    {
        if (KernelFeatures.Timer)
        {
            if (Rtc.Instance is null)
            {
                return 0;
            }

            return Rtc.Instance.GetCurrentTicks();
        }
        else
        {
            return 0;
        }
    }

    /// <summary>Gets the current UTC date and time.</summary>
    [PlugMember("get_UtcNow")]
    public static DateTime get_UtcNow()
    {
        long ticks = GetCurrentTicks();
        return DateTimeConversion.UtcFromTicks(ticks);
    }

    /// <summary>
    /// Gets the current local date and time.
    /// Note: Returns UTC time as timezone support is not implemented.
    /// </summary>
    [PlugMember("get_Now")]
    public static DateTime get_Now()
    {
        long ticks = GetCurrentTicks();
        return DateTimeConversion.LocalFromTicks(ticks);
    }

    /// <summary>Gets the current date (time component is 00:00:00).</summary>
    [PlugMember("get_Today")]
    public static DateTime get_Today()
    {
        return get_Now().Date;
    }
}
