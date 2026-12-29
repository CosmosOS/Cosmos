using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime;

/// <summary>
/// Contains runtime exports for various metadata and dispatch operations
/// </summary>
internal unsafe class MetaTable
{
    private static readonly byte[] s_moduleName = "COSMOS"u8.ToArray();
    [RuntimeExport("RhGetModuleFileName")]
    internal static int RhGetModuleFileName(IntPtr moduleHandle, out byte* moduleName)
    {
        moduleName = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(s_moduleName));
        return s_moduleName.Length;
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

#if NET11_0_OR_GREATER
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
#else
    /// <summary>
    /// The allocation or cast helper CoreLib of .NET 10 asks for a type, by
    /// <paramref name="kind"/>; <c>RhGetNewObjectHelper</c> replaces it in .NET 11.
    /// </summary>
    [RuntimeExport("RhGetRuntimeHelperForType")]
    internal static unsafe IntPtr RhGetRuntimeHelperForType(MethodTable* pEEType, RuntimeHelperKind kind)
    {
        switch (kind)
        {
            case RuntimeHelperKind.AllocateObject:
                if (pEEType->IsFinalizable)
                {
                    return (IntPtr)(delegate*<MethodTable*, void*>)&StartupCodeHelpers.RhpNewFinalizable;
                }
                else
                {
                    return (IntPtr)(delegate*<MethodTable*, void*>)&Memory.RhpNewFast;
                }

            case RuntimeHelperKind.IsInst:
                if (pEEType->HasGenericVariance || pEEType->IsParameterizedType || pEEType->IsFunctionPointer)
                {
                    return (IntPtr)(delegate*<object, MethodTable**, int, object?>)&Casting.RhTypeCast_IsInstanceOfAny;
                }
                else if (pEEType->IsInterface)
                {
                    return (IntPtr)(delegate*<object, MethodTable*, bool>)&Casting.RhTypeCast_IsInstanceOfInterface;
                }
                else
                {
                    return (IntPtr)(delegate*<object, MethodTable*, object?>)&Casting.RhTypeCast_IsInstanceOfClass;
                }

            case RuntimeHelperKind.CastClass:
                if (pEEType->HasGenericVariance || pEEType->IsParameterizedType || pEEType->IsFunctionPointer)
                {
                    return (IntPtr)(delegate*<object, MethodTable*, object>)&Casting.RhTypeCast_CheckCastAny;
                }
                else if (pEEType->IsInterface)
                {
                    return (IntPtr)(delegate*<object, MethodTable*, object?>)&Casting.RhTypeCast_CheckCastInterface;
                }
                else
                {
                    return (IntPtr)(delegate*<object, MethodTable*, object>)&Casting.RhTypeCast_CheckCastClass;
                }

            case RuntimeHelperKind.AllocateArray:
                return (IntPtr)(delegate*<MethodTable*, int, void*>)&Memory.RhpNewArrayFast;

            default:
                return IntPtr.Zero;
        }
    }
#endif
}

#if !NET11_0_OR_GREATER
/// <summary>
/// The helper <see cref="MetaTable.RhGetRuntimeHelperForType"/> returns, as CoreLib of .NET 10
/// numbers them (<c>RuntimeConstants.cs</c>, gone in .NET 11).
/// </summary>
internal enum RuntimeHelperKind
{
    AllocateObject,
    IsInst,
    CastClass,
    AllocateArray,
}
#endif
