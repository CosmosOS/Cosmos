using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.CPU;

/// <summary>
/// Native AP bring-up diagnostics. APs run freestanding native work, NOT
/// managed thread delegates. This distinction is essential: the managed
/// scheduler, GC and thread-local runtime are not yet multi-CPU safe.
/// </summary>
public static partial class SmpHardwareDiagnostics
{
    /// <summary>Maximum number of CPUs recorded by the first-stage bootstrap.</summary>
    public const uint MaxRecordedCpus = 64;

    [LibraryImport("*", EntryPoint = "__cosmos_smp_discovered_count")]
    [SuppressGCTransition]
    private static partial uint DiscoveredNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_online_count")]
    [SuppressGCTransition]
    private static partial uint OnlineNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_cpu_started")]
    [SuppressGCTransition]
    private static partial uint StartedNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_cpu_processor_id")]
    [SuppressGCTransition]
    private static partial uint ProcessorNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_cpu_apic_id")]
    [SuppressGCTransition]
    private static partial uint ApicNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_begin_probe")]
    [SuppressGCTransition]
    private static partial ulong BeginProbeNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_cpu_completed")]
    [SuppressGCTransition]
    private static partial ulong CompletedNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_cpu_digest")]
    [SuppressGCTransition]
    private static partial ulong DigestNative(uint cpuIndex);

    /// <summary>Number of CPUs Limine supplied (bounded by MaxRecordedCpus).</summary>
    public static uint DiscoveredCount => DiscoveredNative();

    /// <summary>Number of CPUs that entered BSP or AP native execution.</summary>
    public static uint OnlineCount => OnlineNative();

    /// <summary>Whether the CPU has entered native Cosmos execution.</summary>
    /// <param name="cpuIndex">Zero-based processor index reported by Limine.</param>
    public static bool HasStarted(uint cpuIndex) => StartedNative(cpuIndex) != 0;
    /// <summary>Returns the firmware-provided processor identifier.</summary>
    /// <param name="cpuIndex">Zero-based processor index.</param>
    public static uint ProcessorId(uint cpuIndex) => ProcessorNative(cpuIndex);
    /// <summary>Returns the local APIC identifier recorded for this CPU.</summary>
    /// <param name="cpuIndex">Zero-based processor index.</param>
    public static uint ApicId(uint cpuIndex) => ApicNative(cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_begin_targeted_probe")]
    [SuppressGCTransition]
    private static partial ulong BeginTargetedNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_bsp_index")]
    [SuppressGCTransition]
    private static partial uint BspNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_expected_digest")]
    [SuppressGCTransition]
    private static partial ulong ExpectedNative(uint cpuIndex, ulong epoch);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_completed_jobs")]
    [SuppressGCTransition]
    private static partial ulong CompletedJobsNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_pending_epoch")]
    [SuppressGCTransition]
    private static partial ulong PendingNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_cpu_observed_apic_id")]
    [SuppressGCTransition]
    private static partial uint ObservedNative(uint cpuIndex);

    /// <summary>Epoch currently issued to a CPU's native work mailbox.</summary>
    public static ulong PendingEpoch(uint cpuIndex) => PendingNative(cpuIndex);

    /// <summary>Local APIC identifier read with CPUID by that executing CPU.</summary>
    public static uint ObservedApicId(uint cpuIndex) => ObservedNative(cpuIndex);

    /// <summary>Limine CPU index for the bootstrap processor.</summary>
    public static uint BootstrapCpuIndex => BspNative();

    /// <summary>Dispatch a workload exclusively to one application processor; 0 means invalid/offline/BSP.</summary>
    public static ulong BeginTargetedProbe(uint cpuIndex) => BeginTargetedNative(cpuIndex);

    /// <summary>Compute the deterministic expected result independently on the BSP.</summary>
    public static ulong ExpectedDigest(uint cpuIndex, ulong epoch) => ExpectedNative(cpuIndex, epoch);

    /// <summary>Number of native workloads completed by a specific processor.</summary>
    public static ulong CompletedJobs(uint cpuIndex) => CompletedJobsNative(cpuIndex);

    /// <summary>Dispatches one finite native workload to all online APs.</summary>
    public static ulong BeginProbe() => BeginProbeNative();

    /// <summary>Epoch of the last native workload completed by this CPU.</summary>
    public static ulong CompletedEpoch(uint cpuIndex) => CompletedNative(cpuIndex);

    /// <summary>Computation result generated by the AP (not by the BSP).</summary>
    public static ulong Digest(uint cpuIndex) => DigestNative(cpuIndex);
    [LibraryImport("*", EntryPoint = "__cosmos_smp_begin_atomic_probe")]
    [SuppressGCTransition]
    private static partial ulong BeginAtomicNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_atomic_total")]
    [SuppressGCTransition]
    private static partial ulong AtomicTotalNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_atomic_done")]
    [SuppressGCTransition]
    private static partial ulong AtomicDoneNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_atomic_iterations")]
    [SuppressGCTransition]
    private static partial uint AtomicIterationsNative();

    /// <summary>Issue a shared-memory atomic increment workload on each online AP.</summary>
    /// <returns>A new epoch, or zero when no AP is available or mailboxes are busy.</returns>
    public static ulong BeginAtomicProbe() => BeginAtomicNative();

    /// <summary>Atomically observed total increments by all APs in the latest probe.</summary>
    public static ulong AtomicTotal => AtomicTotalNative();

    /// <summary>Number of increments requested from each AP in an atomic probe.</summary>
    public static uint AtomicIterations => AtomicIterationsNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_irq_snapshot")]
    [SuppressGCTransition]
    private static partial uint InterruptSnapshotNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_irq_features")]
    [SuppressGCTransition]
    private static partial uint InterruptFeaturesNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_irq_idtr_base")]
    [SuppressGCTransition]
    private static partial ulong InterruptIdtrBaseNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_irq_idtr_limit")]
    [SuppressGCTransition]
    private static partial uint InterruptIdtrLimitNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_irq_if_enabled")]
    [SuppressGCTransition]
    private static partial uint InterruptIfNative(uint cpuIndex);

    /// <summary>True when this processor has published a read-only interrupt-capability snapshot.</summary>
    public static bool HasInterruptSnapshot(uint cpuIndex) => InterruptSnapshotNative(cpuIndex) != 0;

    /// <summary>True when CPUID reports a local APIC on the executing processor.</summary>
    public static bool SupportsLocalApic(uint cpuIndex) => (InterruptFeaturesNative(cpuIndex) & 1u) != 0;

    /// <summary>True when CPUID reports x2APIC capability on the executing processor.</summary>
    public static bool SupportsX2Apic(uint cpuIndex) => (InterruptFeaturesNative(cpuIndex) & 2u) != 0;

    /// <summary>IDT base captured by SIDT on the specified processor; this does not certify a usable IDT.</summary>
    public static ulong InterruptTableBase(uint cpuIndex) => InterruptIdtrBaseNative(cpuIndex);

    /// <summary>IDT limit captured by SIDT on the specified processor; this does not certify a usable IDT.</summary>
    public static uint InterruptTableLimit(uint cpuIndex) => InterruptIdtrLimitNative(cpuIndex);

    /// <summary>Whether RFLAGS.IF was set when the processor took its snapshot.</summary>
    public static bool InterruptFlagAtStartup(uint cpuIndex) => InterruptIfNative(cpuIndex) != 0;

    /// <summary>Contributed increments recorded by a particular AP in the latest probe.</summary>
    /// <param name="cpuIndex">Zero-based processor index.</param>
    public static ulong AtomicContribution(uint cpuIndex) => AtomicDoneNative(cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_softirq_request_enable")]
    [SuppressGCTransition]
    private static partial void EnableSoftwareInterruptNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_softirq_cpu_ready")]
    [SuppressGCTransition]
    private static partial uint SoftwareInterruptReadyNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_softirq_send")]
    [SuppressGCTransition]
    private static partial ulong SendSoftwareInterruptNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_softirq_received")]
    [SuppressGCTransition]
    private static partial ulong SoftwareInterruptReceivedNative();

    /// <summary>Arm an AP-local IDT self-test without enabling external interrupts or changing APIC mode.</summary>
    public static void EnableSoftwareInterruptTest() => EnableSoftwareInterruptNative();

    /// <summary>Whether an AP has installed its software-interrupt test IDT.</summary>
    public static bool IsSoftwareInterruptReady(uint cpuIndex) => SoftwareInterruptReadyNative(cpuIndex) != 0;

    /// <summary>Request one AP-local software interrupt through that CPU's mailbox; returns the work epoch.</summary>
    public static ulong RequestSoftwareInterrupt(uint cpuIndex) => SendSoftwareInterruptNative(cpuIndex);

    /// <summary>Total AP-local software interrupts acknowledged by their respective handlers.</summary>
    public static ulong SoftwareInterruptCount => SoftwareInterruptReceivedNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_supported")]
    [SuppressGCTransition]
    private static partial uint IpiSupportedNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_request_enable")]
    [SuppressGCTransition]
    private static partial void EnableIpiNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_cpu_ready")]
    [SuppressGCTransition]
    private static partial uint IpiReadyNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_send")]
    [SuppressGCTransition]
    private static partial ulong SendIpiNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_received")]
    [SuppressGCTransition]
    private static partial ulong ReceivedIpiNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_last_apic_id")]
    [SuppressGCTransition]
    private static partial uint LastIpiApicNative();

    /// <summary>Whether an enabled x2APIC controller or safely mapped xAPIC controller can send IPIs.</summary>
    public static bool IsIpiTestSupported => IpiSupportedNative() != 0;

    /// <summary>Opt in to a dedicated native AP interrupt test. Does not enable managed SMP.</summary>
    public static void EnableIpiTest() => EnableIpiNative();

    /// <summary>Whether an AP installed the dedicated test IDT and enabled interrupts.</summary>
    public static bool IsIpiTestReady(uint cpuIndex) => IpiReadyNative(cpuIndex) != 0;

    /// <summary>Send one fixed-vector test interrupt to a specific AP. Zero means refused.</summary>
    public static ulong SendTestIpi(uint cpuIndex) => SendIpiNative(cpuIndex);

    /// <summary>Number of test interrupts acknowledged by native AP handlers.</summary>
    public static ulong IpiReceivedCount => ReceivedIpiNative();

    /// <summary>Hardware APIC ID read by the last test interrupt handler.</summary>
    public static uint LastIpiReceiverApicId => LastIpiApicNative();
    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_received_for_apic")]
    [SuppressGCTransition]
    private static partial ulong IpiReceivedForApicNative(uint apicId);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_ipi_spurious_received")]
    [SuppressGCTransition]
    private static partial ulong IpiSpuriousReceivedNative();

    /// <summary>Test IPIs acknowledged by the specified hardware APIC ID (IDs 0..255).</summary>
    public static ulong IpiReceivedForApicId(uint apicId) => IpiReceivedForApicNative(apicId);

    /// <summary>Count of spurious AP-local interrupts observed after IPI test activation.</summary>
    public static ulong IpiSpuriousReceivedCount => IpiSpuriousReceivedNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_park_begin")]
    [SuppressGCTransition]
    private static partial ulong ParkBeginNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_park_arrived")]
    [SuppressGCTransition]
    private static partial ulong ParkArrivedNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_park_end")]
    [SuppressGCTransition]
    private static partial uint ParkEndNative(ulong epoch);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_park_current")]
    [SuppressGCTransition]
    private static partial ulong ParkCurrentNative();

    /// <summary>Begin native AP quiescence; zero means another job/stop is active. Not a managed GC safepoint.</summary>
    public static ulong BeginNativePark() => ParkBeginNative();

    /// <summary>Last native park epoch acknowledged by an AP.</summary>
    public static ulong NativeParkArrived(uint cpuIndex) => ParkArrivedNative(cpuIndex);

    /// <summary>Resume all parked native APs; must match the active epoch.</summary>
    public static bool EndNativePark(ulong epoch) => ParkEndNative(epoch) != 0u;

    /// <summary>Active native stop epoch, or zero.</summary>
    public static ulong CurrentNativePark => ParkCurrentNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_heap_begin_probe")]
    [SuppressGCTransition]
    private static partial ulong HeapBeginNative();

    [LibraryImport("*", EntryPoint = "__cosmos_smp_heap_probe_pass")]
    [SuppressGCTransition]
    private static partial uint HeapPassedNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_heap_collections")]
    [SuppressGCTransition]
    private static partial ulong HeapCollectionsNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_heap_allocations")]
    [SuppressGCTransition]
    private static partial ulong HeapAllocationsNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_heap_reclamations")]
    [SuppressGCTransition]
    private static partial ulong HeapReclamationsNative(uint cpuIndex);

    [LibraryImport("*", EntryPoint = "__cosmos_smp_heap_live")]
    [SuppressGCTransition]
    private static partial uint HeapLiveNative(uint cpuIndex);

    /// <summary>Launch a native-only per-CPU heap/collection experiment, not managed GC.</summary>
    public static ulong BeginNativeHeapProbe() => HeapBeginNative();

    /// <summary>True when the AP's most recent native local-heap validation succeeded.</summary>
    public static bool NativeHeapProbePassed(uint cpuIndex) => HeapPassedNative(cpuIndex) != 0u;

    /// <summary>Number of native per-CPU fixed-slot collection cycles completed.</summary>
    public static ulong NativeHeapCollections(uint cpuIndex) => HeapCollectionsNative(cpuIndex);

    /// <summary>Native per-CPU fixed-slot allocations completed.</summary>
    public static ulong NativeHeapAllocations(uint cpuIndex) => HeapAllocationsNative(cpuIndex);

    /// <summary>Native per-CPU fixed-slot slots reclaimed.</summary>
    public static ulong NativeHeapReclamations(uint cpuIndex) => HeapReclamationsNative(cpuIndex);

    /// <summary>Current native per-CPU fixed-slot objects retained.</summary>
    public static uint NativeHeapLive(uint cpuIndex) => HeapLiveNative(cpuIndex);
}
