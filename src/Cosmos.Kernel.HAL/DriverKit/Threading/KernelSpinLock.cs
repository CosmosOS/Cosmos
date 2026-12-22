// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using CoreSpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.HAL.DriverKit.Threading;

/// <summary>In-place Core spinlock storage for System's existing critical sections.</summary>
internal struct KernelSpinLock
{
    private CoreSpinLock _lock;

    internal void Acquire() => _lock.Acquire();

    internal void Release() => _lock.Release();
}
