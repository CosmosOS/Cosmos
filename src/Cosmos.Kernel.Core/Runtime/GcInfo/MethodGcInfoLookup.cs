// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// Resolves an instruction pointer to the corresponding method's GCInfo blob and exposes the DWARF
// .eh_frame walk results (CIE pointer, FDE-instruction range, LSDA pointer) every other CFI
// consumer in the kernel needs. Mirrors UnixNativeCodeManager::FindMethodInfo + GetCodeOffset
// (dotnet/runtime/src/coreclr/nativeaot/Runtime/unix/UnixNativeCodeManager.cpp). See issue #346.
//
// This is the single .eh_frame / LSDA-header parser in the kernel:
// - The exception dispatcher uses TryGetMethodLSDA (handler lookup).
// - ExceptionHelper.UnwindOneFrameWithCFI delegates here (CFI unwinding — needs the CIE + FDE
//   instruction range, returned via TryGetMethodCFI).
// - The precise GC stack scan uses TryGetMethodGcInfo.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Bridge;

namespace Cosmos.Kernel.Core.Runtime.GcInfo;

/// <summary>Maps an instruction pointer to its method's GCInfo blob, LSDA, and CFI data.</summary>
internal static unsafe class MethodGcInfoLookup
{
    /// <summary>
    /// One entry in the <c>.eh_frame_hdr</c> binary search table.
    /// Both offsets are relative to the start of the header.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct FdeIndexEntry
    {
        public readonly int StartOffset;
        public readonly int FdeOffset;
    }

    /// <summary>
    /// Fixed portion of a Cosmos <c>.eh_frame</c> FDE with a 32-bit length,
    /// a PC-relative signed 32-bit initial location and a 32-bit address range.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct FdeHeader
    {
        // Length excludes the length field itself.
        public readonly uint Length;
        // Distance backwards from this field to the associated CIE.
        public readonly uint CiePointer;
        // Signed displacement from this field to the start of the code.
        public readonly int InitialLocation;
        public readonly uint AddressRange;
    }

    // LSDA "unwind block" flags (UnixNativeCodeManager.cpp).
    public const byte UBF_FUNC_KIND_MASK = 0x03;
    public const byte UBF_FUNC_KIND_ROOT = 0x00;
    public const byte UBF_FUNC_KIND_FILTER = 0x02;
    public const byte UBF_FUNC_HAS_EHINFO = 0x04;
    public const byte UBF_FUNC_HAS_ASSOCIATED_DATA = 0x10;

    // DWARF exception handling pointer encodings.
    private const byte DW_EH_PE_udata4 = 0x03;
    private const byte DW_EH_PE_sdata4 = 0x0B;
    private const byte DW_EH_PE_pcrel = 0x10;
    private const byte DW_EH_PE_datarel = 0x30;

    /// <summary>Resolved GCInfo location for an instruction pointer.</summary>
    public struct MethodGcInfo
    {
        /// <summary>Pointer to the GCInfo blob (into .dotnet_eh_table).</summary>
        public byte* GcInfo;
        /// <summary>ip minus the main method's start address (the offset GCInfo is indexed by).</summary>
        public uint CodeOffset;
        /// <summary>FDE PC-begin for the (sub)function containing ip — the funclet start for a funclet.</summary>
        public nuint MethodStart;
        /// <summary>FDE PC-end for that (sub)function.</summary>
        public nuint MethodEnd;
        public bool IsFunclet;
        public bool IsFilter;
    }

    /// <summary>
    /// Raw <c>.eh_frame</c> walk result for an instruction pointer — everything callers need to
    /// drive a DWARF CFI unwind: the FDE's PC range, its LSDA pointer, the CIE it references, and
    /// the FDE-instruction range.
    /// </summary>
    internal struct MethodCFIInfo
    {
        /// <summary>FDE PC-begin (start of the (sub)function containing ip).</summary>
        public nuint MethodStart;
        /// <summary>FDE PC-end (= <see cref="MethodStart"/> + range).</summary>
        public nuint MethodEnd;
        /// <summary>Pointer to the augmentation block's LSDA (null if the FDE has no LSDA).</summary>
        public byte* pLSDA;
        /// <summary>Pointer to the FDE's CIE record (32-bit length field at offset 0).</summary>
        public byte* pCIE;
        /// <summary>First byte of FDE call-frame instructions (after the augmentation block).</summary>
        public byte* pFDEInstrs;
        /// <summary>One past the last FDE call-frame instruction byte.</summary>
        public byte* pFDEInstrsEnd;
    }

    /// <summary>Resolve <paramref name="ip"/> to its method's GCInfo. Returns false if no managed FDE/LSDA covers it.</summary>
    public static bool TryGetMethodGcInfo(nuint ip, out MethodGcInfo info)
    {
        if (!TryGetMethodCFI(ip, out MethodCFIInfo cfi))
        {
            info = default;
            return false;
        }

        return TryGetMethodGcInfo(ip, in cfi, out info);
    }

    /// <summary>
    /// Resolves the GCInfo for the specified instruction pointer using previously resolved CFI data. 
    /// Returns false if the frame has no LSDA.
    /// </summary>
    internal static bool TryGetMethodGcInfo(nuint ip, in MethodCFIInfo cfi, out MethodGcInfo info)
    {
        if (cfi.pLSDA == null)
        {
            info = default;
            return false;
        }

        byte* pMainLsda = GetMainLSDA(cfi, out nuint methodStartAddress, out byte funcKind);
        info.IsFunclet = funcKind != UBF_FUNC_KIND_ROOT;
        info.IsFilter = funcKind == UBF_FUNC_KIND_FILTER;

        // GetCodeOffset: skip optional associated-data / EH-info pointers at the main LSDA, then the GCInfo blob follows.
        byte* mp = pMainLsda;
        byte mainFlags = *mp++;
        if ((mainFlags & UBF_FUNC_HAS_ASSOCIATED_DATA) != 0)
        {
            mp += sizeof(int);
        }
        if ((mainFlags & UBF_FUNC_HAS_EHINFO) != 0)
        {
            mp += sizeof(int);
        }

        info.GcInfo = mp;
        info.CodeOffset = (uint)(ip - methodStartAddress);
        info.MethodStart = cfi.MethodStart;
        info.MethodEnd = cfi.MethodEnd;
        return true;
    }

    /// <summary>
    /// Resolve <paramref name="ip"/> to its method's start and LSDA. Inside a funclet these are
    /// still the method's, the only LSDA with the EH clauses, whose offsets count from that start:
    /// those of a <c>try</c> written in a <c>catch</c> or a <c>finally</c> are there too.
    /// </summary>
    public static bool TryGetMethodLSDA(nuint ip, out nuint methodStart, out byte* pLSDA, out bool isFunclet)
    {
        methodStart = 0;
        pLSDA = null;
        isFunclet = false;
        if (!TryGetMethodCFI(ip, out MethodCFIInfo cfi) || cfi.pLSDA == null)
        {
            return false;
        }
        pLSDA = GetMainLSDA(cfi, out methodStart, out byte funcKind);
        isFunclet = funcKind != UBF_FUNC_KIND_ROOT;
        return true;
    }

    /// <summary>
    /// The LSDA of the main method body that <paramref name="cfi"/> belongs to: its own, or for a
    /// funclet the one it refers to, with the main body's start.
    /// </summary>
    private static byte* GetMainLSDA(in MethodCFIInfo cfi, out nuint mainStart, out byte funcKind)
    {
        byte* p = cfi.pLSDA;
        funcKind = (byte)(*p++ & UBF_FUNC_KIND_MASK);
        if (funcKind == UBF_FUNC_KIND_ROOT)
        {
            mainStart = cfi.MethodStart;
            return cfi.pLSDA;
        }

        // Funclet: refers to the main function's blob, with its own start-delta.
        byte* pMainLsda = p + *(int*)p;
        p += sizeof(int);
        mainStart = cfi.MethodStart - (nuint)(nint)(*(int*)p);
        return pMainLsda;
    }

    /// <summary>
    /// Finds the FDE containing <paramref name="ip"/>.
    /// </summary>
    internal static bool TryGetMethodCFI(nuint ip, out MethodCFIInfo info)
    {
        info = default;

        byte* ehFrameStart = EhFrameNative.GetStart();
        byte* ehFrameEnd = EhFrameNative.GetEnd();
        if (ehFrameStart == null || ehFrameStart >= ehFrameEnd)
        {
            return false;
        }

        // If se enabled .eh_frame_hdr generation, then we do a first lookup on the index.
        if (CosmosFeatures.ExceptionFrameIndexEnabled)
        {
            byte* headerEnd;
            byte* header = EhFrameNative.GetHeader(&headerEnd);
            // An index miss can also mean an omitted entry or an overlapping range.
            // Only a decoded FDE covering this IP can finish the lookup early.
            if (TryFindIndexedRecord(ip, ehFrameStart, ehFrameEnd, header, headerEnd, out byte* candidate) &&
                TryDecodeFde(candidate, ip, out info))
            {
                return true;
            }
        }

        // Fallback to .eh_frame Scan
        return TryScanEhFrame(ip, ehFrameStart, ehFrameEnd, ref info);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryScanEhFrame(nuint ip, byte* ehFrameStart, byte* ehFrameEnd, ref MethodCFIInfo info)
    {
        byte* record = ehFrameStart;
        while (ehFrameEnd - record >= 8)
        {
            uint length = ((FdeHeader*)record)->Length;
            if (length < 4 || length == uint.MaxValue || length > ehFrameEnd - record - 4)
            {
                break;
            }

            byte* current = record;
            record += 4L + length;

            // Require the fixed fields and an augmentation length byte before reading the range.
            // Only a possible hit needs the CIE offset check.
            if (length >= sizeof(FdeHeader) - sizeof(uint) + 1 && CoversIp(current, ip) &&
                IsFde(current, ehFrameStart, length) &&
                TryDecodeFde(current, ip, out info))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the physical FDE whose start is the last one at or below the IP.
    /// The caller checks coverage before following any funclet's main-method LSDA.
    /// </summary>
    private static bool TryFindIndexedRecord(nuint ip, byte* start, byte* end,
        byte* header, byte* headerEnd, out byte* record)
    {
        record = null;

        // Validate the exception frame header.
        if (header == null || headerEnd <= header || headerEnd - header < 12 ||
            header[0] != 1 ||
            header[1] != (DW_EH_PE_pcrel | DW_EH_PE_sdata4) ||
            header[2] != DW_EH_PE_udata4 ||
            header[3] != (DW_EH_PE_datarel | DW_EH_PE_sdata4))
        {
            return false;
        }

        // Verify that the header references the .eh_frame section.
        if (header + 4 + *(int*)(header + 4) != start)
        {
            return false;
        }

        byte* table = header + 12;
        uint count = *(uint*)(header + 8);
        if (count == 0 || count > (headerEnd - table) / sizeof(FdeIndexEntry))
        {
            return false;
        }

        FdeIndexEntry* entries = (FdeIndexEntry*)table;

        // Upper bound: the last entry with PC-begin <= ip is the candidate.
        uint low = 0;
        uint high = count;
        while (low < high)
        {
            uint mid = low + ((high - low) >> 1);
            if ((nuint)(header + entries[mid].StartOffset) <= ip)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        if (low == 0)
        {
            return false;
        }

        ref readonly FdeIndexEntry candidate = ref entries[low - 1];
        byte* fde = header + candidate.FdeOffset;
        if (fde < start || fde >= end || end - fde < 8)
        {
            return false;
        }

        uint length = ((FdeHeader*)fde)->Length;
        if (length == uint.MaxValue || length > end - fde - 4 || !IsFde(fde, start, length) ||
            fde + 8 + ((FdeHeader*)fde)->InitialLocation != header + candidate.StartOffset)
        {
            return false;
        }

        record = fde;
        return true;
    }

    private static bool IsFde(byte* record, byte* start, uint length)
    {
        // CIE offset, initial PC, range and at least one augmentation length byte.
        uint cieOffset = ((FdeHeader*)record)->CiePointer;
        return length >= 13 && cieOffset > 4 && cieOffset <= record + 4 - start;
    }

    // Skip the decoder for unrelated records in the sequential scan.
    // The shared decoder still checks coverage for indexed candidates.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CoversIp(byte* record, nuint ip)
    {
        nuint begin = (nuint)(record + 8 + ((FdeHeader*)record)->InitialLocation);
        return ip >= begin && ip < begin + ((FdeHeader*)record)->AddressRange;
    }

    /// <summary>Decodes a bounded FDE.</summary>
    private static bool TryDecodeFde(byte* record, nuint ip, out MethodCFIInfo info)
    {
        info = default;
        nuint begin = (nuint)(record + 8 + ((FdeHeader*)record)->InitialLocation);
        nuint limit = begin + ((FdeHeader*)record)->AddressRange;
        if (ip < begin || ip >= limit)
        {
            return false;
        }

        byte* end = record + 4 + ((FdeHeader*)record)->Length;
        byte* p = record + sizeof(FdeHeader);
        if (!TryReadULEB128(ref p, end, out uint size))
        {
            return false;
        }

        info.MethodStart = begin;
        info.MethodEnd = limit;
        info.pCIE = record + 4 - ((FdeHeader*)record)->CiePointer;
        if (size != 0 && *(int*)p != 0)
        {
            info.pLSDA = p + *(int*)p;
        }
        info.pFDEInstrs = p + size;
        info.pFDEInstrsEnd = end;
        return true;
    }

    /// <summary>
    /// A boundchecked implementation of <see cref="ReadULEB128"/>
    /// </summary>
    /// <returns>
    /// true if the integer was decoded successfully, false if the encoding is truncated or exceeds 32 bits.
    /// </returns>
    private static bool TryReadULEB128(ref byte* p, byte* end, out uint size)
    {
        size = 0;
        for (int shift = 0; ; shift += 7)
        {
            if (p >= end || (shift == 28 && *p > 0x0F))
            {
                return false;
            }
            byte b = *p++;
            size |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                break;
            }
        }

        return size <= end - p && (size == 0 || size >= sizeof(int));
    }

    /// <summary>
    /// Read a DWARF unsigned LEB128 integer at <paramref name="p"/>, advancing the pointer.
    /// Canonical copy for the whole kernel (<c>ExceptionHelper</c>'s CFI parsers use this too).
    /// </summary>
    internal static uint ReadULEB128(ref byte* p)
    {
        uint result = 0;
        int shift = 0;
        byte b;
        do
        {
            b = *p++;
            result |= (uint)(b & 0x7F) << shift;
            shift += 7;
        }
        while ((b & 0x80) != 0);
        return result;
    }
}
