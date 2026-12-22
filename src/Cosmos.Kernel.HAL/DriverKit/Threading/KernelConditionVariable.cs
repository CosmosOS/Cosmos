// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.HAL.DriverKit.Threading;

/// <summary>HAL view of the existing Core condition variable and its atomic mutex wait.</summary>
internal sealed class KernelConditionVariable : ConditionVariable
{
    internal bool WaitTimeout(KernelMutex mutex, uint timeoutMs) => base.WaitTimeout(mutex, timeoutMs);

    internal new void SignalAll() => base.SignalAll();
}
