// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using System.Text;

namespace Cosmos.Kernel.System.Processes.Elf;

// A prepared image of the initial user stack, not a kernel or user pointer.
// The future process adapter must map [StackStart, StackTop) as user RW/NX,
// leave [GuardStart, StackStart) unmapped and set the thread's SP to StackPointer.
internal sealed class Elf64InitialStack
{
    private readonly byte[] _bytes;

    internal Elf64InitialStack(ulong guardStart, ulong stackStart, ulong stackTop,
        ulong stackPointer, byte[] bytes)
    {
        GuardStart = guardStart;
        StackStart = stackStart;
        StackTop = stackTop;
        StackPointer = stackPointer;
        _bytes = bytes;
    }

    internal ulong GuardStart { get; }
    internal ulong StackStart { get; }
    internal ulong StackTop { get; }
    internal ulong StackPointer { get; }
    internal ReadOnlySpan<byte> Bytes => _bytes;
    internal ElfSegmentFlags Permissions => ElfSegmentFlags.Read | ElfSegmentFlags.Write;
}

internal static class Elf64InitialStackBuilder
{
    internal const int RandomBytes = 16;
    internal const int MaxStackBytes = 8 * 1024 * 1024;
    internal const int MaxVectorEntries = 4096;

    private const ulong AtNull = 0;
    private const ulong AtPhdr = 3;
    private const ulong AtPhent = 4;
    private const ulong AtPhnum = 5;
    private const ulong AtPagesz = 6;
    private const ulong AtBase = 7;
    private const ulong AtFlags = 8;
    private const ulong AtEntry = 9;
    private const ulong AtRandom = 25;
    private const int AuxiliaryPairs = 9;
    private const int WordBytes = 8;

    // No replacement encoding: embedded NUL and ill-formed UTF-16 are invalid.
    private static readonly UTF8Encoding s_utf8 = new(false, true);

    // All inputs must be immutable for the duration of this call.
    // random is supplied by the future kernel CSPRNG, never derived from a clock.
    // Build revalidates the same file snapshot so the stack cannot use a stale
    // plan or an unvalidated program-header offset.
    internal static ElfLoadStatus Build(ReadOnlySpan<byte> image, ElfLoadPolicy policy,
        ulong stackTop, int stackBytes, ReadOnlySpan<string> arguments,
        ReadOnlySpan<string> environment, ReadOnlySpan<byte> random,
        out Elf64InitialStack? stack)
    {
        stack = null;
        ElfLoadStatus status = Elf64Parser.Parse(image, policy, out Elf64LoadPlan? plan);
        if (status != ElfLoadStatus.Success)
        {
            return status;
        }
        if (plan is null)
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        ulong page = policy.PageSize;
        if (stackBytes <= 0 || (ulong)stackBytes % page != 0 ||
            stackTop % page != 0 || stackTop > policy.UserEnd ||
            stackTop < (ulong)stackBytes + page ||
            stackTop - (ulong)stackBytes - page < policy.UserStart ||
            random.Length != RandomBytes)
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        if (stackBytes > MaxStackBytes || arguments.Length > MaxVectorEntries ||
            environment.Length > MaxVectorEntries)
        {
            return ElfLoadStatus.ResourceLimit;
        }

        ulong stackStart = stackTop - (ulong)stackBytes;
        ulong guardStart = stackStart - page;
        foreach (ElfLoadSegment segment in plan.Segments)
        {
            if (guardStart < segment.PageStart + segment.PageBytes && segment.PageStart < stackTop)
            {
                return ElfLoadStatus.InvalidPolicy;
            }
        }

        // Bound the pointer table before allocating our staging buffer.
        int tableBytes = (1 + arguments.Length + 1 + environment.Length + 1 +
            AuxiliaryPairs * 2) * WordBytes;
        if (tableBytes > stackBytes - RandomBytes)
        {
            return ElfLoadStatus.ResourceLimit;
        }

        var bytes = new byte[stackBytes];
        var argv = new ulong[arguments.Length];
        var envp = new ulong[environment.Length];
        int cursor = bytes.Length;
        try
        {
            // NUL-terminated UTF-8 strings, represented by target virtual addresses.
            for (int i = environment.Length - 1; i >= 0; i--)
            {
                status = PutString(environment[i], bytes, stackStart, ref cursor, out envp[i]);
                if (status != ElfLoadStatus.Success)
                {
                    return status;
                }
            }
            for (int i = arguments.Length - 1; i >= 0; i--)
            {
                status = PutString(arguments[i], bytes, stackStart, ref cursor, out argv[i]);
                if (status != ElfLoadStatus.Success)
                {
                    return status;
                }
            }
        }
        catch (EncoderFallbackException)
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        // AT_RANDOM points to 16 opaque bytes, independent of text encoding.
        if (cursor < RandomBytes)
        {
            return ElfLoadStatus.ResourceLimit;
        }
        cursor -= RandomBytes;
        random.CopyTo(bytes.AsSpan(cursor, RandomBytes));
        ulong randomAddress = stackStart + (ulong)cursor;

        // A valid ET_EXEC may omit the program headers from PT_LOAD.
        // In that case give AT_PHDR a readable, aligned copy on the initial stack.
        ulong phdrAddress;
        if (plan.ProgramHeaderAddress is ulong mappedPhdr)
        {
            phdrAddress = mappedPhdr;
        }
        else
        {
            int phdrBytes = plan.ProgramHeaderCount * Elf64Parser.ProgramHeaderSize;
            if (cursor < phdrBytes)
            {
                return ElfLoadStatus.ResourceLimit;
            }
            cursor = (cursor - phdrBytes) & ~(WordBytes - 1);
            int phoff = (int)BinaryPrimitives.ReadUInt64LittleEndian(image.Slice(32, WordBytes));
            image.Slice(phoff, phdrBytes).CopyTo(bytes.AsSpan(cursor, phdrBytes));
            phdrAddress = stackStart + (ulong)cursor;
        }

        if (cursor < tableBytes)
        {
            return ElfLoadStatus.ResourceLimit;
        }

        // Both ELF64 System V entry ABIs require a 16-byte-aligned initial SP.
        int tableStart = (cursor - tableBytes) & ~15;
        int word = tableStart;
        PutWord(bytes, ref word, (ulong)argv.Length);
        foreach (ulong address in argv)
        {
            PutWord(bytes, ref word, address);
        }
        PutWord(bytes, ref word, 0);
        foreach (ulong address in envp)
        {
            PutWord(bytes, ref word, address);
        }
        PutWord(bytes, ref word, 0);
        PutPair(bytes, ref word, AtPhdr, phdrAddress);
        PutPair(bytes, ref word, AtPhent, Elf64Parser.ProgramHeaderSize);
        PutPair(bytes, ref word, AtPhnum, plan.ProgramHeaderCount);
        PutPair(bytes, ref word, AtPagesz, page);
        PutPair(bytes, ref word, AtBase, 0); // No dynamic interpreter.
        PutPair(bytes, ref word, AtFlags, 0);
        PutPair(bytes, ref word, AtEntry, plan.EntryPoint);
        PutPair(bytes, ref word, AtRandom, randomAddress);
        PutPair(bytes, ref word, AtNull, 0);

        stack = new Elf64InitialStack(guardStart, stackStart, stackTop, stackStart + (ulong)tableStart, bytes);
        return ElfLoadStatus.Success;
    }

    private static ElfLoadStatus PutString(string value, byte[] bytes, ulong stackStart,
        ref int cursor, out ulong address)
    {
        address = 0;
        if (value is null || value.IndexOf('\0') >= 0)
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        // UTF-8 never requires fewer bytes than the source UTF-16 code units.
        // Reject obviously excessive values before walking them for their size.
        if (value.Length >= cursor)
        {
            return ElfLoadStatus.ResourceLimit;
        }
        int count = s_utf8.GetByteCount(value);
        if (count >= cursor)
        {
            return ElfLoadStatus.ResourceLimit;
        }
        cursor -= count + 1;
        s_utf8.GetBytes(value.AsSpan(), bytes.AsSpan(cursor, count));
        bytes[cursor + count] = 0;
        address = stackStart + (ulong)cursor;
        return ElfLoadStatus.Success;
    }

    private static void PutWord(byte[] bytes, ref int position, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(position, WordBytes), value);
        position += WordBytes;
    }

    private static void PutPair(byte[] bytes, ref int position, ulong key, ulong value)
    {
        PutWord(bytes, ref position, key);
        PutWord(bytes, ref position, value);
    }
}
