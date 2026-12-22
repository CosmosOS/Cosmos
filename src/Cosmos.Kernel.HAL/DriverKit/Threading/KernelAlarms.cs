// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.HAL.DriverKit.Threading;

/// <summary>Forward alarm requests to the existing Core scheduler.</summary>
internal static class KernelAlarms
{
    internal static ulong Add(TimeSpan delay, Action callback) => AlarmSystem.Add(delay, callback);

    internal static ulong AddRecurring(TimeSpan period, Action callback) => AlarmSystem.AddRecurring(period, callback);

    internal static bool Remove(ulong id) => AlarmSystem.Remove(id);
}
