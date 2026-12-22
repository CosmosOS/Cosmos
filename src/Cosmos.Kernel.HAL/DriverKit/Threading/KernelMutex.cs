// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using CoreMutex = Cosmos.Kernel.Core.Scheduler.Mutex;

namespace Cosmos.Kernel.HAL.DriverKit.Threading;

/// <summary>HAL view of the existing recursive Core mutex, without another allocation.</summary>
internal sealed class KernelMutex : CoreMutex
{
    internal new void Acquire() => base.Acquire();

    internal new void Release() => base.Release();
}
