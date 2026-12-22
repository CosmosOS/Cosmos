// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Runtime;

namespace Cosmos.Kernel.HAL.Boot;

/// <summary>Read-only access to the existing NativeAOT embedded-resource lookup.</summary>
internal static class ResourceLookup
{
    internal static ReadOnlySpan<byte> GetResourceAsSpan(string resourceName) =>
        ResourceManager.GetResourceAsSpan(resourceName);
}
