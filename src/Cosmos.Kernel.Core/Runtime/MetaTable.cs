using System.Runtime;
using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

/// <summary>
/// Contains runtime exports for various metadata and dispatch operations
/// </summary>
internal unsafe class MetaTable
{
    [RuntimeExport("RhGetModuleFileName")]
    internal static int RhGetModuleFileName(IntPtr moduleHandle, out byte* moduleName)
    {
        moduleName = (byte*)0x00;
        return 0;
    }

    [RuntimeExport("RhHandleGetDependent")]
    internal static GCObject* RhHandleGetDependent(IntPtr handle, out GCObject* pSecondary)
    {
        GCObject* primary = GarbageCollector.HandleGetPrimary(handle);
        if (primary != null)
        {
            pSecondary = GarbageCollector.HandleGetSecondary(handle);
        }
        else
        {
            pSecondary = null;
        }

        return primary;
    }

    [RuntimeExport("RhHandleSetDependentSecondary")]
    internal static void RhHandleSetDependentSecondary(IntPtr handle, GCObject* pSecondary)
    {
        GarbageCollector.HandleSetSecondary(handle, pSecondary);
    }

    /// <summary>
    /// The allocator CoreLib calls to create an object of <paramref name="pEEType"/>
    /// (<c>RuntimeHelpers.GetUninitializedObject</c>, <c>Activator</c>): the
    /// finalizable one when the type has a finalizer.
    /// </summary>
    [RuntimeExport("RhGetNewObjectHelper")]
    internal static unsafe IntPtr RhGetNewObjectHelper(MethodTable* pEEType)
    {
        if (pEEType->IsFinalizable)
        {
            return (IntPtr)(delegate*<MethodTable*, void*>)&StartupCodeHelpers.RhpNewFinalizable;
        }

        return (IntPtr)(delegate*<MethodTable*, void*>)&Memory.RhpNewFast;
    }
}
