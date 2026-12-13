// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory.Heap;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime
{
    /// <summary>
    /// The interface dispatch cell of .NET 10: the stub a call jumps to, then the interface,
    /// or the cache once resolved; the slot is in the terminating cell after it.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct InterfaceDispatchCell
    {
        public nuint m_pStub;  // Pointer to dispatch stub function
        public nuint m_pCache; // Cache pointer (interface type or cached MethodTable)

        // Flags stored in low bits of m_pCache (from rhbinder.h)
        public const int IDC_CachePointerMask = 0x3;
        public const int IDC_CachePointerPointsAtCache = 0x0;
        public const int IDC_CachePointerIsInterfacePointerOrMetadataToken = 0x1;
        public const int IDC_CachePointerIsIndirectedInterfaceRelativePointer = 0x2;
        public const int IDC_CachePointerIsInterfaceRelativePointer = 0x3;
        // Small values with flags==0 are VTable byte offsets, not cache pointers (from rhbinder.h)
        public const nuint IDC_MaxVTableOffsetPlusOne = 0x1000;
    }

    /// <summary>
    /// Information about a .NET 10 dispatch cell
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DispatchCellInfo
    {
        public DispatchCellType CellType;
        public MethodTable* InterfaceType;
        public ushort InterfaceSlot;
        public byte HasCache;
        public uint MetadataToken;
        public uint VTableOffset;
    }

    internal enum DispatchCellType : byte
    {
        InterfaceAndSlot = 0x0,
        MetadataToken = 0x1,
        VTableOffset = 0x2,
    }

    /// <summary>
    /// The dispatch of a kernel compiled by the NativeAOT compiler of .NET 10, whose dispatch
    /// cells carry the interface and the slot they call (<see cref="TargetRuntime"/>).
    /// </summary>
    internal static unsafe partial class CachedInterfaceDispatch
    {
        /// <summary>
        /// The target of a call through the .NET 10 cell <paramref name="pCell"/> on
        /// <paramref name="pObject"/>, from the interface and the slot the cell names; zero when
        /// the type implements no such method.
        /// </summary>
        private static IntPtr ResolveNet10Cell(object pObject, IntPtr pCell)
        {
            RhpGetDispatchCellInfo(pCell, out DispatchCellInfo cellInfo);
            return RhResolveDispatchWorker(pObject, ref cellInfo);
        }

        private static IntPtr RhResolveDispatchWorker(object pObject, ref DispatchCellInfo cellInfo)
        {
            // Type of object we're dispatching on.
            MethodTable* pInstanceType = pObject.GetMethodTable();

            if (cellInfo.CellType == DispatchCellType.InterfaceAndSlot)
            {
                IntPtr pTargetCode = DispatchResolve.FindInterfaceMethodImplementationTarget(pInstanceType,
                                                                              cellInfo.InterfaceType,
                                                                              cellInfo.InterfaceSlot,
                                                                              flags: default,
                                                                              ppGenericContext: null);
                return pTargetCode;
            }
            else if (cellInfo.CellType == DispatchCellType.VTableOffset)
            {
                // Dereference VTable
                return *(IntPtr*)(((byte*)pInstanceType) + cellInfo.VTableOffset);
            }
            else
            {
                // MetadataToken dispatch not supported in Cosmos
                Serial.WriteString("[CID] BadCellType\n");
                throw new NotSupportedException("Metadata token dispatch not supported");
            }
        }

        /// <summary>
        /// Get information about a dispatch cell
        /// </summary>
        private static void RhpGetDispatchCellInfo(IntPtr pCell, out DispatchCellInfo cellInfo)
        {
            cellInfo = default;

            InterfaceDispatchCell* pDispatchCell = (InterfaceDispatchCell*)pCell;

            // Extract the cache pointer and check flags
            nuint cachePointer = pDispatchCell[0].m_pCache;

            int flags = (int)(cachePointer & InterfaceDispatchCell.IDC_CachePointerMask);

            // VTable offset fast-path (from rhbinder.h IDC_MaxVTableOffsetPlusOne):
            // A small m_pCache value with flags==0 encodes a VTable byte offset directly,
            // not a pointer to a cache structure.
            if (cachePointer < InterfaceDispatchCell.IDC_MaxVTableOffsetPlusOne &&
                flags == InterfaceDispatchCell.IDC_CachePointerPointsAtCache)
            {
                cellInfo.CellType = DispatchCellType.VTableOffset;
                cellInfo.VTableOffset = (uint)cachePointer;
                return;
            }

            // Find the slot number - walk forward to find terminating cell (m_pStub == 0)
            InterfaceDispatchCell* currentCell = pDispatchCell;
            while (currentCell->m_pStub != 0)
            {
                currentCell++;
            }
            nuint cachePointerValueFlags = currentCell->m_pCache;

            // Extract cell type and slot from terminating cell
            DispatchCellType cellType = (DispatchCellType)(cachePointerValueFlags >> 16);
            ushort interfaceSlot = (ushort)(cachePointerValueFlags & 0xFFFF);

            cellInfo.CellType = cellType;
            cellInfo.InterfaceSlot = interfaceSlot;

            if (flags == InterfaceDispatchCell.IDC_CachePointerIsInterfacePointerOrMetadataToken)
            {
                // Cell contains interface type pointer (direct)
                cellInfo.InterfaceType = (MethodTable*)(cachePointer & ~(nuint)InterfaceDispatchCell.IDC_CachePointerMask);
                cellInfo.HasCache = 0;
            }
            else if (flags == InterfaceDispatchCell.IDC_CachePointerPointsAtCache)
            {
                // Cell has been cached - contains MethodTable pointer (direct)
                cellInfo.InterfaceType = (MethodTable*)(cachePointer & ~(nuint)InterfaceDispatchCell.IDC_CachePointerMask);
                cellInfo.HasCache = 1;
            }
            else if (flags == InterfaceDispatchCell.IDC_CachePointerIsInterfaceRelativePointer ||
                     flags == InterfaceDispatchCell.IDC_CachePointerIsIndirectedInterfaceRelativePointer)
            {
                // Calculate address of m_pCache field (8 bytes after cell start)
                nuint cacheFieldAddress = (nuint)pCell + 8;

                // Cast cachePointer to signed int32 BEFORE masking, then add to field address
                int signedOffset = (int)cachePointer;
                nuint interfacePointerValue = cacheFieldAddress + (nuint)(nint)signedOffset;

                // NOW mask off the low bits
                interfacePointerValue &= ~(nuint)InterfaceDispatchCell.IDC_CachePointerMask;

                // Check which subcase: direct (0x3) or indirected (0x2)
                MethodTable* actualInterfaceType;
                if (flags == InterfaceDispatchCell.IDC_CachePointerIsInterfaceRelativePointer)
                {
                    // 0x3: The calculated address IS the MethodTable (direct)
                    actualInterfaceType = (MethodTable*)interfacePointerValue;
                }
                else
                {
                    // 0x2: The calculated address points to the MethodTable (indirected)
                    actualInterfaceType = *(MethodTable**)interfacePointerValue;
                }

                cellInfo.InterfaceType = actualInterfaceType;
                cellInfo.HasCache = 0;
            }
            else
            {
                // Unknown format - should not happen
                cellInfo.InterfaceType = (MethodTable*)(cachePointer & ~(nuint)InterfaceDispatchCell.IDC_CachePointerMask);
                cellInfo.HasCache = 0;
            }
        }

        /// <summary>
        /// Create a new interface dispatch cell. The type loader of .NET 10 asks for one per
        /// interface call in the generic dictionaries it builds at runtime (a shared generic
        /// method or type instantiated over types the compiler did not see, as a generic virtual
        /// method can be); shared code then calls through the cell's stub. The type loader of
        /// .NET 11 resolves such a call through CoreLib and never asks.
        /// </summary>
        [RuntimeExport("RhNewInterfaceDispatchCell")]
        internal static IntPtr RhNewInterfaceDispatchCell(MethodTable* pInterface, int slotNumber)
        {
            // The stub this returns to is only in the .NET 10 InterfaceDispatch.s.
            if (TargetRuntime.IsNet11)
            {
                return IntPtr.Zero;
            }

            // Allocate two cells (8 bytes * 2 = 16 bytes on 32-bit, 16 bytes * 2 = 32 bytes on 64-bit),
            // through the heap's locked entry rather than the small heap directly.
            InterfaceDispatchCell* pCell = (InterfaceDispatchCell*)
                Heap.Alloc((uint)(sizeof(InterfaceDispatchCell) * 2));

            if (pCell == null)
            {
                return IntPtr.Zero;
            }

            // Initialize the dispatch cell
            // Cell[0].m_pStub is the stub a call through the cell jumps to: it resolves the target
            // with RhpCidResolve. (A null stub sends the call to address 0.)
            // Cell[0].m_pCache contains the interface type pointer with flag bit set
            pCell[0].m_pStub = InterfaceDispatchNative.GetInitialDynamicInterfaceDispatch();
            pCell[0].m_pCache = ((nuint)pInterface) | InterfaceDispatchCell.IDC_CachePointerIsInterfacePointerOrMetadataToken;

            // Cell[1] contains slot number
            pCell[1].m_pStub = 0;
            pCell[1].m_pCache = (nuint)slotNumber;

            return (IntPtr)pCell;
        }
    }
}
