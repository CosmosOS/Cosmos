using System;

namespace Cosmos.Kernel.Contracts;

/// <summary>
/// A feature is reported only after it is operational and verified by the
/// implementation. Declaring a capability does not implement it.
/// </summary>
[Flags]
public enum KernelCapability : ulong
{
    None = 0,
    PrivilegedServices = 1UL << 0,
    AddressSpaceIsolation = 1UL << 1,
    UserModeExecution = 1UL << 2,
    SyscallEntry = 1UL << 3,
    InterprocessCommunication = 1UL << 4,
    IsolatedServiceHosting = 1UL << 5,
    ManagedMulticoreScheduling = 1UL << 6,
    ManagedGcRendezvous = 1UL << 7,
}
