// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Architecture boundary: DevKernel -> Kernel.System -> Kernel.Core.
// These operations execute native diagnostics only; they do not schedule
// managed code on secondary processors.
using Native = Cosmos.Kernel.Core.CPU.SmpHardwareDiagnostics;

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>
/// Supported System-layer view of native SMP bring-up and self-tests.
/// Secondary CPUs are not managed runtime execution targets yet.
/// </summary>
public static class SmpHardwareDiagnostics
{
    /// <summary>Read the native SMP DiscoveredCount diagnostic through the System boundary.</summary>
    public static uint DiscoveredCount => Native.DiscoveredCount;

    /// <summary>Read the native SMP OnlineCount diagnostic through the System boundary.</summary>
    public static uint OnlineCount => Native.OnlineCount;

    /// <summary>Forward the native SMP HasStarted operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static bool HasStarted(uint cpuIndex) => Native.HasStarted(cpuIndex);

    /// <summary>Forward the native SMP ProcessorId operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static uint ProcessorId(uint cpuIndex) => Native.ProcessorId(cpuIndex);

    /// <summary>Forward the native SMP ApicId operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static uint ApicId(uint cpuIndex) => Native.ApicId(cpuIndex);

    /// <summary>Forward the native SMP PendingEpoch operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong PendingEpoch(uint cpuIndex) => Native.PendingEpoch(cpuIndex);

    /// <summary>Forward the native SMP ObservedApicId operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static uint ObservedApicId(uint cpuIndex) => Native.ObservedApicId(cpuIndex);

    /// <summary>Read the native SMP BootstrapCpuIndex diagnostic through the System boundary.</summary>
    public static uint BootstrapCpuIndex => Native.BootstrapCpuIndex;

    /// <summary>Forward the native SMP BeginTargetedProbe operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong BeginTargetedProbe(uint cpuIndex) => Native.BeginTargetedProbe(cpuIndex);

    /// <summary>Forward the native SMP ExpectedDigest operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    /// <param name="epoch">Native SMP argument.</param>
    public static ulong ExpectedDigest(uint cpuIndex, ulong epoch) => Native.ExpectedDigest(cpuIndex, epoch);

    /// <summary>Forward the native SMP CompletedJobs operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong CompletedJobs(uint cpuIndex) => Native.CompletedJobs(cpuIndex);

    /// <summary>Forward the native SMP BeginProbe operation through the System boundary.</summary>
    public static ulong BeginProbe() => Native.BeginProbe();

    /// <summary>Forward the native SMP CompletedEpoch operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong CompletedEpoch(uint cpuIndex) => Native.CompletedEpoch(cpuIndex);

    /// <summary>Forward the native SMP Digest operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong Digest(uint cpuIndex) => Native.Digest(cpuIndex);

    /// <summary>Forward the native SMP BeginAtomicProbe operation through the System boundary.</summary>
    public static ulong BeginAtomicProbe() => Native.BeginAtomicProbe();

    /// <summary>Read the native SMP AtomicTotal diagnostic through the System boundary.</summary>
    public static ulong AtomicTotal => Native.AtomicTotal;

    /// <summary>Read the native SMP AtomicIterations diagnostic through the System boundary.</summary>
    public static uint AtomicIterations => Native.AtomicIterations;

    /// <summary>Forward the native SMP HasInterruptSnapshot operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static bool HasInterruptSnapshot(uint cpuIndex) => Native.HasInterruptSnapshot(cpuIndex);

    /// <summary>Forward the native SMP SupportsLocalApic operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static bool SupportsLocalApic(uint cpuIndex) => Native.SupportsLocalApic(cpuIndex);

    /// <summary>Forward the native SMP SupportsX2Apic operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static bool SupportsX2Apic(uint cpuIndex) => Native.SupportsX2Apic(cpuIndex);

    /// <summary>Forward the native SMP InterruptTableBase operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong InterruptTableBase(uint cpuIndex) => Native.InterruptTableBase(cpuIndex);

    /// <summary>Forward the native SMP InterruptTableLimit operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static uint InterruptTableLimit(uint cpuIndex) => Native.InterruptTableLimit(cpuIndex);

    /// <summary>Forward the native SMP InterruptFlagAtStartup operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static bool InterruptFlagAtStartup(uint cpuIndex) => Native.InterruptFlagAtStartup(cpuIndex);

    /// <summary>Forward the native SMP AtomicContribution operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong AtomicContribution(uint cpuIndex) => Native.AtomicContribution(cpuIndex);

    /// <summary>Forward the native SMP EnableSoftwareInterruptTest operation through the System boundary.</summary>
    public static void EnableSoftwareInterruptTest() => Native.EnableSoftwareInterruptTest();

    /// <summary>Forward the native SMP IsSoftwareInterruptReady operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static bool IsSoftwareInterruptReady(uint cpuIndex) => Native.IsSoftwareInterruptReady(cpuIndex);

    /// <summary>Forward the native SMP RequestSoftwareInterrupt operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong RequestSoftwareInterrupt(uint cpuIndex) => Native.RequestSoftwareInterrupt(cpuIndex);

    /// <summary>Read the native SMP SoftwareInterruptCount diagnostic through the System boundary.</summary>
    public static ulong SoftwareInterruptCount => Native.SoftwareInterruptCount;

    /// <summary>Read the native SMP IsIpiTestSupported diagnostic through the System boundary.</summary>
    public static bool IsIpiTestSupported => Native.IsIpiTestSupported;

    /// <summary>Forward the native SMP EnableIpiTest operation through the System boundary.</summary>
    public static void EnableIpiTest() => Native.EnableIpiTest();

    /// <summary>Forward the native SMP IsIpiTestReady operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static bool IsIpiTestReady(uint cpuIndex) => Native.IsIpiTestReady(cpuIndex);

    /// <summary>Forward the native SMP SendTestIpi operation through the System boundary.</summary>
    /// <param name="cpuIndex">Native SMP argument.</param>
    public static ulong SendTestIpi(uint cpuIndex) => Native.SendTestIpi(cpuIndex);

    /// <summary>Read the native SMP IpiReceivedCount diagnostic through the System boundary.</summary>
    public static ulong IpiReceivedCount => Native.IpiReceivedCount;

    /// <summary>Read the native SMP LastIpiReceiverApicId diagnostic through the System boundary.</summary>
    public static uint LastIpiReceiverApicId => Native.LastIpiReceiverApicId;
}
