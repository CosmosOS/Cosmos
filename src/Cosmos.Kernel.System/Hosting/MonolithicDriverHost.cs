using Cosmos.Kernel.Contracts.Hosting;
using Cosmos.Kernel.HAL.DriverKit.Engine;

namespace Cosmos.Kernel.System.Hosting;

/// <summary>
/// Current Gen3 driver host. This adapter keeps the original monolithic
/// driver-engine startup semantics, making the boundary explicit without
/// pretending a protected user-mode driver implementation already exists.
/// </summary>
internal sealed class MonolithicDriverHost : IKernelDriverHost
{
    public void Start()
    {
        DriverEngine.Start();
    }
}
