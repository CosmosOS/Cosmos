namespace Cosmos.Kernel.Contracts.Hosting;

/// <summary>
/// Starts a driver's hosting environment. This interface intentionally does not
/// assume that drivers share an address space with the privileged kernel.
/// </summary>
public interface IKernelDriverHost
{
    /// <summary>Start all drivers configured for the selected hosting environment.</summary>
    void Start();
}
