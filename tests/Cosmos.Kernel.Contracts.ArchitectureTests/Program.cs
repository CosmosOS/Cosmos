using System;
using Cosmos.Kernel.Contracts;

internal static class Program
{
    private static int s_checks;

    private static void Check(bool condition, string description)
    {
        s_checks++;
        if (!condition)
        {
            throw new InvalidOperationException("Architecture contract FAILED: " + description);
        }
    }

    private static int Main()
    {
        try
        {
            KernelCapability isolated = KernelCapability.AddressSpaceIsolation
                | KernelCapability.UserModeExecution
                | KernelCapability.SyscallEntry
                | KernelCapability.InterprocessCommunication
                | KernelCapability.IsolatedServiceHosting;

            Check(!KernelArchitectureRequirements.CanActivate(KernelArchitecture.Monolithic, KernelCapability.None), "monolithic cannot claim absent privileged services");
            Check(KernelArchitectureRequirements.CanActivate(KernelArchitecture.Monolithic, KernelCapability.PrivilegedServices), "monolithic requirements");
            Check(!KernelArchitectureRequirements.CanActivate(KernelArchitecture.Microkernel, KernelCapability.PrivilegedServices), "privileged services alone do not create a microkernel");
            Check(!KernelArchitectureRequirements.CanActivate(KernelArchitecture.Microkernel, isolated & ~KernelCapability.SyscallEntry), "no microkernel without a syscall boundary");
            Check(!KernelArchitectureRequirements.CanActivate(KernelArchitecture.Microkernel, isolated & ~KernelCapability.AddressSpaceIsolation), "no microkernel without isolation");
            Check(!KernelArchitectureRequirements.CanActivate(KernelArchitecture.Microkernel, isolated & ~KernelCapability.InterprocessCommunication), "no microkernel without IPC");
            Check(KernelArchitectureRequirements.CanActivate(KernelArchitecture.Microkernel, isolated), "fully verified microkernel capabilities");
            Check(!KernelArchitectureRequirements.CanActivate(KernelArchitecture.Hybrid, isolated), "hybrid requires privileged services too");
            Check(KernelArchitectureRequirements.CanActivate(KernelArchitecture.Hybrid, isolated | KernelCapability.PrivilegedServices), "hybrid requirements");
            Check(!KernelArchitectureRequirements.CanActivate(KernelArchitecture.Custom, isolated | KernelCapability.PrivilegedServices), "custom mode must register its own contract");
            Check(KernelArchitectureRequirements.Missing(KernelArchitecture.Microkernel, KernelCapability.None) == isolated, "complete missing-capability mask");
            Check(KernelArchitectureRequirements.Missing(KernelArchitecture.Microkernel, isolated) == KernelCapability.None, "no missing capabilities");
            Check(KernelArchitectureRequirements.CanActivate(KernelArchitecture.Microkernel, isolated | KernelCapability.ManagedMulticoreScheduling), "additional capabilities tolerated");
            Console.WriteLine("PASS: " + s_checks + " kernel-architecture contract checks.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
