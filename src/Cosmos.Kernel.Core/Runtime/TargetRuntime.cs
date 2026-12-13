using System.Diagnostics.CodeAnalysis;

namespace Cosmos.Kernel.Core.Runtime;

/// <summary>
/// The .NET whose NativeAOT compiler builds the kernel: the target framework of the kernel's
/// project, net10.0 or net11.0. The runtime the kernel implements follows it, since .NET 11
/// changed the interface dispatch cells, the rows of a module's sections and the registers the
/// ARM64 write barriers keep.
/// </summary>
/// <remarks>
/// Cosmos.Sdk sets the switch from the target framework, and ILC drops the code of the other
/// version, so a net10.0 kernel holds no call into what only .NET 11 has, and the reverse.
/// </remarks>
internal static class TargetRuntime
{
    /// <summary>Whether the kernel is compiled by the NativeAOT compiler of .NET 11, else .NET 10.</summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.Core.Runtime.TargetRuntime.IsNet11")]
    public static bool IsNet11 =>
        AppContext.TryGetSwitch("Cosmos.Kernel.Core.Runtime.TargetRuntime.IsNet11", out bool isNet11) && isNet11;
}
