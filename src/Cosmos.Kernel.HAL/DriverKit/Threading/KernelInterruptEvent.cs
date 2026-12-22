// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.HAL.DriverKit.Threading;

/// <summary>HAL-owned view of Core's existing interrupt event, retaining one event allocation.</summary>
internal sealed class KernelInterruptEvent : InterruptEvent
{
    internal new void Wait() => base.Wait();

    internal new bool Wait(ulong maxIterations) => base.Wait(maxIterations);

    internal new bool Wait(uint timeoutMilliseconds) => base.Wait(timeoutMilliseconds);

    internal new bool TryConsume() => base.TryConsume();

    internal new void Signal() => base.Signal();

    internal new bool IsSignaled => base.IsSignaled;
}
