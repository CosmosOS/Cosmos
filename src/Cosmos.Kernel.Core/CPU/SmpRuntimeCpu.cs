// This code is licensed under the BSD 3-Clause license (see LICENSE for details).
using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.CPU;

/// <summary>
/// Reports the executing hardware processor's scheduler ordinal. Unlike the
/// diagnostic AP index, logical CPU zero always denotes the BSP. Runtime
/// state must be installed before a secondary CPU enters managed code.
/// </summary>
internal static partial class SmpRuntimeCpu
{
    internal const uint UnknownCpu = uint.MaxValue;

#if ARCH_ARM64
    // ARM64 managed execution is still BSP-only; the x86 APIC bridge does
    // not exist in the ARM64 native bootstrap. Do not fabricate AP identities.
    internal static uint GetCurrentLogicalCpuId() => 0;
#else
    [LibraryImport("*", EntryPoint = "__cosmos_smp_current_logical_cpu_id")]
    [SuppressGCTransition]
    private static partial uint ReadNativeLogicalCpu();

    internal static uint GetCurrentLogicalCpuId() => ReadNativeLogicalCpu();
#endif
}
