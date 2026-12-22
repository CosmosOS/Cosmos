// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.HAL.DriverKit.Threading;

/// <summary>
/// HAL bridge for starting kernel workers from higher layers. The Core scheduler
/// is owned by Core and its start handshake must not be reimplemented in System.
/// The type is internal; HAL explicitly grants System friend access.
/// </summary>
internal static class KernelThreadLauncher
{
    /// <summary>
    /// Start one worker and wait for the scheduler's bounded start handshake.
    /// False means the worker cannot run and its start has been abandoned.
    /// </summary>
    internal static bool TryStart(Action entry) => KernelThread.TryStart(entry);

    /// <summary>
    /// Sleep a scheduler-owned worker without putting the idle thread to
    /// sleep. Returns false when the caller must use a platform timer instead.
    /// This boundary keeps the System audio player independent of Core types.
    /// </summary>
    internal static bool TrySleep(uint milliseconds)
    {
        SchedulerThread? current = SchedulerManager.IsReady
            ? SchedulerManager.CurrentCpuState?.CurrentThread
            : null;
        if (current is null || current.IsIdle)
        {
            return false;
        }

        SchedulerManager.Sleep(milliseconds);
        return true;
    }
}
