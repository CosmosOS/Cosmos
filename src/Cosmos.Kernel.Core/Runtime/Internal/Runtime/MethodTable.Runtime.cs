// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Runtime;

namespace Internal.Runtime;

internal unsafe partial struct MethodTable
{
    internal MethodTable* GetArrayEEType()
    {
        void* pGetArrayEEType = ModuleHelpers.RhpGetClasslibFunctionFromEEType((MethodTable*)Unsafe.AsPointer(ref this), ClassLibFunctionId.GetSystemArrayEEType);
        return ((delegate*<MethodTable*>)pGetArrayEEType)();
    }
    /*
    internal Exception GetClasslibException(ExceptionIDs id)
    {
        if (IsParameterizedType)
        {
            return RelatedParameterType->GetClasslibException(id);
        }

        return EH.GetClasslibExceptionFromEEType(id, (MethodTable*)Unsafe.AsPointer(ref this));
    }
    */
    internal IntPtr GetClasslibFunction(ClassLibFunctionId id)
    {
        return (IntPtr)ModuleHelpers.RhpGetClasslibFunctionFromEEType((MethodTable*)Unsafe.AsPointer(ref this), id);
    }
}

#if NET11_0_OR_GREATER
/// <summary>
/// A section of a module, as the ILC of .NET 11 lists them after the module's
/// header (the <c>ModuleInfoRow</c> of <c>TypeManager.h</c>).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ModuleInfoRow
{
    internal ReadyToRunSectionType SectionId;
    internal int Length;
    internal nint Start;
};
#else
/// <summary>
/// A section of a module, as the ILC of .NET 10 lists them: by its start and its end.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ModuleInfoRowNet10
{
    internal ReadyToRunSectionType SectionId;
    internal int Flags;
    internal nint Start;
    internal nint End;
};
#endif
