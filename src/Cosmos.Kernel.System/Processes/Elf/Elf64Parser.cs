// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Adapted from the Cosmospolitan CABI ELF loader (ProjectLithos).

using System.Buffers.Binary;

namespace Cosmos.Kernel.System.Processes.Elf;

// Phase 6 (#3358): validate a static executable before making any kernel mappings.
// No native code, page-table access, file I/O or private Cosmospolitan ABI note is required.
internal static class Elf64Parser
{
    internal const int HeaderSize = 64;
    internal const int ProgramHeaderSize = 56;
    internal const int MaxProgramHeaders = 128;
    internal const int MaxLoadSegments = 32;

    private const uint PtNull = 0;
    private const uint PtLoad = 1;
    private const uint PtDynamic = 2;
    private const uint PtInterp = 3;
    private const uint PtNote = 4;
    private const uint PtPhdr = 6;
    private const uint PtTls = 7;
    private const uint PtGnuEhFrame = 0x6474e550;
    private const uint PtGnuStack = 0x6474e551;
    private const uint PtGnuRelro = 0x6474e552;

    internal static ElfLoadStatus Parse(ReadOnlySpan<byte> image, ElfLoadPolicy policy,
        out Elf64LoadPlan? plan)
    {
        // The out value remains null on all failure paths.
        plan = null;
        ulong page = policy.PageSize;
        if (policy.Machine is not (ElfMachine.X64 or ElfMachine.Arm64) ||
            page < 4096 || page > 65536 || !IsPowerOfTwo(page) ||
            policy.UserStart < page || policy.UserStart >= policy.UserEnd ||
            policy.UserEnd > (policy.Machine == ElfMachine.X64 ? 0x0000800000000000UL : 0x0001000000000000UL) ||
            (policy.UserStart & (page - 1)) != 0 || (policy.UserEnd & (page - 1)) != 0 ||
            policy.MaximumMappedBytes == 0)
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        if (image.Length < HeaderSize || image[0] != 0x7f || image[1] != (byte)'E' ||
            image[2] != (byte)'L' || image[3] != (byte)'F' ||
            image[4] != 2 || image[5] != 1 || image[6] != 1 ||
            (image[7] != 0 && image[7] != 3) || image[8] != 0 ||
            U32(image, 20) != 1 || U32(image, 48) != 0 ||
            U16(image, 52) != HeaderSize || U16(image, 54) != ProgramHeaderSize)
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        // ET_EXEC only: no dynamic relocation or position-independent image support yet.
        if (U16(image, 16) != 2)
        {
            return ElfLoadStatus.UnsupportedExecutable;
        }

        if (U16(image, 18) != (ushort)policy.Machine)
        {
            return ElfLoadStatus.WrongMachine;
        }

        ulong entry = U64(image, 24);
        ulong phoff = U64(image, 32);
        ushort phnum = U16(image, 56);
        ulong tableBytes = (ulong)phnum * ProgramHeaderSize;
        if (phnum == 0 || phoff < HeaderSize || !Inside(phoff, tableBytes, (ulong)image.Length))
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        if (phnum > MaxProgramHeaders)
        {
            return ElfLoadStatus.ResourceLimit;
        }

        var segments = new ElfLoadSegment[MaxLoadSegments];
        int count = 0;
        ulong mappedBytes = 0;
        ulong mask = page - 1;
        bool entryValid = false;
        bool stackSeen = false;
        ulong? declaredPhdrAddress = null;

        for (int i = 0; i < phnum; i++)
        {
            // The entire table is in the image and image.Length is an int.
            ReadOnlySpan<byte> header = image.Slice((int)(phoff + (ulong)i * ProgramHeaderSize), ProgramHeaderSize);
            uint type = U32(header, 0);
            uint rawFlags = U32(header, 4);
            ulong offset = U64(header, 8);
            ulong address = U64(header, 16);
            ulong fileSize = U64(header, 32);
            ulong memorySize = U64(header, 40);
            ulong alignment = U64(header, 48);

            switch (type)
            {
                case PtNull:
                    continue;
                case PtInterp:
                case PtDynamic:
                case PtTls:
                    return ElfLoadStatus.UnsupportedExecutable;
                case PtGnuStack:
                    // A writable stack is necessary; an executable stack violates W^X.
                    if (stackSeen || rawFlags != (uint)(ElfSegmentFlags.Read | ElfSegmentFlags.Write) ||
                        fileSize != 0 || memorySize != 0)
                    {
                        return ElfLoadStatus.InvalidExecutable;
                    }
                    stackSeen = true;
                    continue;
                case PtPhdr:
                    if (declaredPhdrAddress.HasValue || offset != phoff || fileSize != tableBytes ||
                        memorySize != tableBytes)
                    {
                        return ElfLoadStatus.InvalidExecutable;
                    }
                    declaredPhdrAddress = address;
                    continue;
                case PtGnuRelro:
                    // Applying a RELRO range requires a final protection step not present yet.
                    if (memorySize != 0)
                    {
                        return ElfLoadStatus.UnsupportedExecutable;
                    }
                    goto case PtNote;
                case PtGnuEhFrame:
                case PtNote:
                    if (!Inside(offset, fileSize, (ulong)image.Length))
                    {
                        return ElfLoadStatus.InvalidExecutable;
                    }
                    continue;
                case PtLoad:
                    break;
                default:
                    // Fail closed on formats requiring semantics we have not implemented.
                    return ElfLoadStatus.UnsupportedExecutable;
            }

            const uint read = (uint)ElfSegmentFlags.Read;
            const uint writeExecute = (uint)(ElfSegmentFlags.Write | ElfSegmentFlags.Execute);
            if (memorySize == 0 || fileSize > memorySize ||
                !Inside(offset, fileSize, (ulong)image.Length) ||
                (rawFlags & ~7u) != 0 || (rawFlags & read) == 0 ||
                (rawFlags & writeExecute) == writeExecute ||
                (alignment > 1 && (!IsPowerOfTwo(alignment) || ((address ^ offset) & (alignment - 1)) != 0)) ||
                ((address ^ offset) & mask) != 0 ||
                address < policy.UserStart || !Inside(address, memorySize, policy.UserEnd))
            {
                return ElfLoadStatus.InvalidExecutable;
            }

            ulong start = address & ~mask;
            // End cannot overflow: Inside above proves address + memorySize <= UserEnd,
            // and UserEnd itself is a lower-half, page-aligned address.
            ulong end = (address + memorySize + mask) & ~mask;
            ulong bytes = end - start;
            if (start < policy.UserStart || end > policy.UserEnd)
            {
                return ElfLoadStatus.InvalidExecutable;
            }

            if (count == MaxLoadSegments || bytes > policy.MaximumMappedBytes - mappedBytes)
            {
                return ElfLoadStatus.ResourceLimit;
            }

            for (int j = 0; j < count; j++)
            {
                ElfLoadSegment existing = segments[j];
                if (start < existing.PageStart + existing.PageBytes && existing.PageStart < end)
                {
                    return ElfLoadStatus.InvalidExecutable;
                }
            }

            var flags = (ElfSegmentFlags)rawFlags;
            segments[count++] = new ElfLoadSegment(address, offset, fileSize, memorySize, start, bytes, flags);
            mappedBytes += bytes;
            // Entry must refer to executable file bytes, not BSS or page padding.
            if ((flags & ElfSegmentFlags.Execute) != 0 && entry >= address && entry - address < fileSize)
            {
                entryValid = true;
            }
        }

        if (count == 0 || !entryValid || (policy.Machine == ElfMachine.Arm64 && (entry & 3) != 0))
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        ulong? phdrAddress = null;
        for (int i = 0; i < count; i++)
        {
            ElfLoadSegment segment = segments[i];
            if (phoff >= segment.FileOffset && Inside(phoff - segment.FileOffset, tableBytes, segment.FileSize))
            {
                ulong candidate = segment.VirtualAddress + (phoff - segment.FileOffset);
                if (declaredPhdrAddress.HasValue && candidate != declaredPhdrAddress.Value)
                {
                    continue;
                }
                phdrAddress = candidate;
                break;
            }
        }
        if (declaredPhdrAddress.HasValue && phdrAddress != declaredPhdrAddress)
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        Array.Resize(ref segments, count);
        plan = new Elf64LoadPlan(entry, mappedBytes, phnum, phdrAddress, segments);
        return ElfLoadStatus.Success;
    }

    private static bool IsPowerOfTwo(ulong value) => value != 0 && (value & (value - 1)) == 0;
    private static bool Inside(ulong start, ulong size, ulong limit) => start <= limit && size <= limit - start;
    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    private static ulong U64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset, 8));
}
