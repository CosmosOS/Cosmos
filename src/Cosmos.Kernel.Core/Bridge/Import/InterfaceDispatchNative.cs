// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Bridge;

/// <summary>
/// Native import for the cache of the interface dispatch stub.
/// <c>get_interface_dispatch_cache</c> is exported by Runtime/InterfaceDispatch.s
/// on both architectures, so no arch gating is needed here.
/// </summary>
internal static unsafe partial class InterfaceDispatchNative
{
    /// <summary>The cache of resolved calls <c>RhpInterfaceDispatch</c> looks up
    /// when the dispatch cell holds another type (<c>CachedInterfaceDispatch.Remember</c>
    /// fills it); 0 where the stub has none (ARM64).</summary>
    [LibraryImport("*", EntryPoint = "get_interface_dispatch_cache")]
    [SuppressGCTransition]
    public static partial nuint GetInterfaceDispatchCache();
}
