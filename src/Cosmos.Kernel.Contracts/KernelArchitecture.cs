namespace Cosmos.Kernel.Contracts;

/// <summary>
/// Architecture families the Cosmos construction kit intends to support.
/// Listing a family here does not provide its implementation or enable it in the build.
/// </summary>
public enum KernelArchitecture
{
    /// <summary>OS mechanisms and selected services execute in privileged kernel space.</summary>
    Monolithic = 0,

    /// <summary>Privileged kernel mechanisms serve isolated user-space services.</summary>
    Microkernel = 1,

    /// <summary>Services are selectively placed in privileged or unprivileged space.</summary>
    Hybrid = 2,

    /// <summary>The developer provides a kernel implementation satisfying a defined ABI.</summary>
    Custom = 3,
}
