using System;

namespace Cosmos.Kernel.Contracts;

/// <summary>
/// Strict admission requirements for each kernel family. This is a contract,
/// not a boot-mode selector or evidence that a mode has been implemented.
/// Features must be reported by the real boot/runtime implementation after
/// verification, never inferred from the requested architecture.
/// </summary>
public static class KernelArchitectureRequirements
{
    /// <summary>Return the minimum capabilities needed for the chosen family.</summary>
    public static KernelCapability Required(KernelArchitecture architecture)
    {
        const KernelCapability isolated = KernelCapability.AddressSpaceIsolation
            | KernelCapability.UserModeExecution
            | KernelCapability.SyscallEntry
            | KernelCapability.InterprocessCommunication
            | KernelCapability.IsolatedServiceHosting;

        return architecture switch
        {
            KernelArchitecture.Monolithic => KernelCapability.PrivilegedServices,
            KernelArchitecture.Microkernel => isolated,
            KernelArchitecture.Hybrid => isolated | KernelCapability.PrivilegedServices,
            // A custom kernel must supply and validate its own independent ABI.
            // There is deliberately no automatic "supported" answer.
            KernelArchitecture.Custom => throw new NotSupportedException(
                "A custom kernel requires a separately registered capability contract."),
            _ => throw new ArgumentOutOfRangeException(nameof(architecture)),
        };
    }

    /// <summary>
    /// Checks whether every required feature has been verified by the running
    /// implementation. Extra features do not invalidate a supported mode.
    /// </summary>
    public static bool CanActivate(KernelArchitecture architecture, KernelCapability verified)
    {
        if (architecture == KernelArchitecture.Custom)
        {
            return false;
        }
        KernelCapability required = Required(architecture);
        return (verified & required) == required;
    }

    /// <summary>List unmet requirements without asserting that they exist.</summary>
    public static KernelCapability Missing(KernelArchitecture architecture, KernelCapability verified)
    {
        return Required(architecture) & ~verified;
    }
}
