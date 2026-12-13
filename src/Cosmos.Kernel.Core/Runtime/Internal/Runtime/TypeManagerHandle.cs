// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Runtime;

namespace Internal.Runtime
{
    /// <summary>
    /// TypeManagerHandle represents an AOT module in MRT based runtimes.
    /// These handles are a pointer to a TypeManager
    /// </summary>
    internal readonly unsafe partial struct TypeManagerHandle(TypeManager* handleValue)
    {
        internal readonly TypeManager* _handleValue = handleValue;

        public TypeManager* AsTypeManager() => _handleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct TypeManagerSlot
    {
        public TypeManagerHandle TypeManager;
        public int ModuleIndex;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal unsafe struct TypeManager
    {
        public IntPtr OsHandle;
        public ReadyToRunHeader* Header;
        public IntPtr m_pStaticsGCDataSection;
        public IntPtr m_pThreadStaticsDataSection;
        public void** m_pClasslibFunctions;
        public uint m_nClasslibFunctions;

        public TypeManager(IntPtr osModule, ReadyToRunHeader* pHeader, void** pClasslibFunctions, uint nClasslibFunctions)
        {
            int length;
            OsHandle = osModule;
            Header = pHeader;
            m_pClasslibFunctions = pClasslibFunctions;
            m_nClasslibFunctions = nClasslibFunctions;
            m_pStaticsGCDataSection = GetModuleSection(ReadyToRunSectionType.GCStaticRegion, out length);
            m_pThreadStaticsDataSection = GetModuleSection(ReadyToRunSectionType.ThreadStaticRegion, out length);
        }

        public IntPtr GetModuleSection(ReadyToRunSectionType sectionId, out int length)
        {
            length = 0;

            // The rows follow the header, in the layout of the compiler that built the module.
            if (TargetRuntime.IsNet11)
            {
                ModuleInfoRow* rows = (ModuleInfoRow*)(Header + 1);
                for (int i = 0; i < Header->NumberOfSections; i++)
                {
                    if (rows[i].SectionId == sectionId)
                    {
                        length = rows[i].Length;
                        return rows[i].Start;
                    }
                }
            }
            else
            {
                ModuleInfoRowNet10* rows = (ModuleInfoRowNet10*)(Header + 1);
                for (int i = 0; i < Header->NumberOfSections; i++)
                {
                    if (rows[i].SectionId == sectionId)
                    {
                        length = (int)(rows[i].End - rows[i].Start);
                        return rows[i].Start;
                    }
                }
            }

            return IntPtr.Zero;
        }

        public void* GetClassLibFunction(ClassLibFunctionId functionId)
        {
            uint id = (uint)functionId;

            if (id >= m_nClasslibFunctions)
            {
                return (void*)IntPtr.Zero;
            }

            return m_pClasslibFunctions[id];
        }
    }

    internal enum ClassLibFunctionId
    {
        GetRuntimeException = 0,
        FailFast = 1,
        ThreadEntryPoint = 2,
        AppendExceptionStackFrame = 3,
        ResolveDispatch = 4,
        GetSystemArrayEEType = 5,
        OnFirstChance = 6,
        OnUnhandledException = 7,
        ObjectiveCMarshalTryGetTaggedMemory = 8,
        ObjectiveCMarshalGetIsTrackedReferenceCallback = 9,
        ObjectiveCMarshalGetOnEnteredFinalizerQueueCallback = 10,
        ObjectiveCMarshalGetUnhandledExceptionPropagationHandler = 11,
    }
}
