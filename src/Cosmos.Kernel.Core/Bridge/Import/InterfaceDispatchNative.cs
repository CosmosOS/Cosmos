// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Bridge;

/// <summary>
/// Native imports of the interface dispatch stub, Runtime/net&lt;version&gt;/InterfaceDispatch.s
/// on both architectures, so no arch gating is needed here.
/// </summary>
internal static unsafe partial class InterfaceDispatchNative
{
#if !NET11_0_OR_GREATER
    /// <summary>The address of <c>RhpInitialDynamicInterfaceDispatch</c>, the stub
    /// a .NET 10 dispatch cell starts with: it resolves the call through
    /// <c>RhpCidResolve</c>. Only the stub of .NET 10 exports it.</summary>
    [LibraryImport("*", EntryPoint = "get_initial_dynamic_interface_dispatch")]
    [SuppressGCTransition]
    public static partial nuint GetInitialDynamicInterfaceDispatch();
#endif

    /// <summary>The cache of resolved calls the stub looks up when the call is not
    /// the one the dispatch cell holds (<c>CachedInterfaceDispatch.Remember</c>
    /// fills it); 0 where the stub has none (ARM64).</summary>
    [LibraryImport("*", EntryPoint = "get_interface_dispatch_cache")]
    [SuppressGCTransition]
    public static partial nuint GetInterfaceDispatchCache();
}
