// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Buffers.Binary;

namespace Cosmos.Kernel.System.Processes.Elf;

// Pure ELF byte encoder shared by the kernel admission gate and the .NET host
// builder. No kernel, VFS, scheduler or native toolchain dependency.
internal static class Gen3StaticElfImage
{
    internal const ulong CodeWord = 0x900B0F0000002AB8; // mov eax,42; ud2; nop
    // mov eax,[rsp]; add eax,40; int 0xf2. The following UD2 is never
    // expected to execute, but prevents fallthrough if a gate returns.
    internal const ulong UserCodeWord = 0xF2CD28C08324048B;
    internal const ulong SyscallCodeWord = 0x0001BF00000001B8;
    internal const ulong BudgetCodeWord = 0x900B0FFBEBC4FF49;
    internal const ulong ScriptCodeWord = 0x4353334700841F0F;
    internal const int ScriptMaxWrites = 8;
    internal const int ScriptDataOffset = 256;
    private const int ScriptWriteLength = 24;
    private const int ScriptExitLength = 14;
    internal const ulong FaultCodeWord = 0x753E801024748B48;
    internal static ReadOnlySpan<byte> FaultProgram =>
    [
        0x48, 0x8b, 0x74, 0x24, 0x10, 0x80, 0x3e, 0x75, 0x74, 0x18, 0x80, 0x3e,
        0x67, 0x74, 0x15, 0x48, 0x89, 0xe0, 0x48, 0x25, 0x00, 0xf0, 0xff, 0xff,
        0x48, 0x2d, 0x00, 0x20, 0x00, 0x00, 0x8a, 0x00, 0x0f, 0x0b, 0x0f, 0x0b,
        0xf4, 0x0f, 0x0b,
    ];
    internal const ulong ExitCodeWord = 0x31FF311024748B48;
    internal static ReadOnlySpan<byte> ExitProgram =>
    [
        0x48, 0x8b, 0x74, 0x24, 0x10, 0x31, 0xff, 0x31, 0xc9, 0x0f, 0xb6, 0x14,
        0x0e, 0x85, 0xd2, 0x74, 0x1e, 0x83, 0xf9, 0x03, 0x73, 0x1f, 0x83, 0xea,
        0x30, 0x83, 0xfa, 0x09, 0x77, 0x17, 0x6b, 0xff, 0x0a, 0x01, 0xd7, 0x81,
        0xff, 0xff, 0x00, 0x00, 0x00, 0x77, 0x0a, 0xff, 0xc1, 0xeb, 0xda, 0x85,
        0xc9, 0x74, 0x02, 0xeb, 0x05, 0xbf, 0xff, 0x00, 0x00, 0x00, 0xb8, 0x3c,
        0x00, 0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b,
    ];
    internal const ulong ArgsCodeWord = 0x0001BD4124248B4C;
    internal const int MaxArguments = 8;
    // Native argv reader, assembled from docs/userland/fixtures/native-args.s.
    internal static ReadOnlySpan<byte> ArgsProgram =>
    [
        0x4c, 0x8b, 0x24, 0x24, 0x41, 0xbd, 0x01, 0x00, 0x00, 0x00, 0x4a, 0x8b,
        0x74, 0xec, 0x08, 0x31, 0xd2, 0x81, 0xfa, 0x00, 0x02, 0x00, 0x00, 0x73,
        0x0a, 0x80, 0x3c, 0x16, 0x00, 0x74, 0x04, 0xff, 0xc2, 0xeb, 0xee, 0xb8,
        0x01, 0x00, 0x00, 0x00, 0xbf, 0x01, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48,
        0x39, 0xd0, 0x75, 0x29, 0x48, 0x8d, 0x35, 0x30, 0x00, 0x00, 0x00, 0xba,
        0x01, 0x00, 0x00, 0x00, 0xb8, 0x01, 0x00, 0x00, 0x00, 0xbf, 0x01, 0x00,
        0x00, 0x00, 0x0f, 0x05, 0x48, 0x39, 0xd0, 0x75, 0x0c, 0x49, 0xff, 0xc5,
        0x4d, 0x39, 0xe5, 0x72, 0xb1, 0x31, 0xff, 0xeb, 0x05, 0xbf, 0x01, 0x00,
        0x00, 0x00, 0xb8, 0x3c, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b, 0x0a,
    ];
    // x64 Linux register/number convention. See docs/userland/fixtures/syscall-probe.s.
    // The fixed diagnostic checks split writes, EBADF, EFAULT, empty write,
    // guard and stack-end crossing, bounded input/short read/EOF, staging exhaustion
    // and ENOSYS before exit(0); any mismatch exits(1).
    internal static ReadOnlySpan<byte> SyscallProgram =>
    [
        0xb8, 0x01, 0x00, 0x00, 0x00, 0xbf, 0x01, 0x00, 0x00, 0x00, 0x48, 0x8d,
        0x35, 0xf0, 0x01, 0x00, 0x00, 0xba, 0x07, 0x00, 0x00, 0x00, 0x0f, 0x05,
        0x48, 0x83, 0xf8, 0x07, 0x0f, 0x85, 0xd1, 0x01, 0x00, 0x00, 0xb8, 0x01,
        0x00, 0x00, 0x00, 0xbf, 0x63, 0x00, 0x00, 0x00, 0xba, 0x01, 0x00, 0x00,
        0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf7, 0x0f, 0x85, 0xb6, 0x01, 0x00,
        0x00, 0xb8, 0x01, 0x00, 0x00, 0x00, 0xbf, 0x01, 0x00, 0x00, 0x00, 0x31,
        0xf6, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf2, 0x0f, 0x85, 0x9e, 0x01, 0x00,
        0x00, 0xb8, 0x01, 0x00, 0x00, 0x00, 0x31, 0xd2, 0x0f, 0x05, 0x48, 0x85,
        0xc0, 0x0f, 0x85, 0x8c, 0x01, 0x00, 0x00, 0xb8, 0x01, 0x00, 0x00, 0x00,
        0x48, 0x8d, 0x35, 0x9c, 0x01, 0x00, 0x00, 0xba, 0x02, 0x00, 0x00, 0x00,
        0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf2, 0x0f, 0x85, 0x6f, 0x01, 0x00, 0x00,
        0x49, 0x89, 0xe4, 0x49, 0x81, 0xe4, 0x00, 0xf0, 0xff, 0xff, 0xb8, 0x01,
        0x00, 0x00, 0x00, 0x49, 0x8d, 0xb4, 0x24, 0xff, 0xef, 0xff, 0xff, 0xba,
        0x02, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf2, 0x0f, 0x85,
        0x47, 0x01, 0x00, 0x00, 0xb8, 0x01, 0x00, 0x00, 0x00, 0x49, 0x8d, 0xb4,
        0x24, 0xff, 0x0f, 0x00, 0x00, 0xba, 0x02, 0x00, 0x00, 0x00, 0x0f, 0x05,
        0x48, 0x83, 0xf8, 0xf2, 0x0f, 0x85, 0x29, 0x01, 0x00, 0x00, 0x31, 0xc0,
        0x31, 0xff, 0x48, 0x8d, 0x35, 0x2c, 0x01, 0x00, 0x00, 0xba, 0x01, 0x00,
        0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf2, 0x0f, 0x85, 0x0d, 0x01,
        0x00, 0x00, 0x31, 0xc0, 0x49, 0x8d, 0xb4, 0x24, 0xff, 0xef, 0xff, 0xff,
        0xba, 0x02, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf2, 0x0f,
        0x85, 0xf2, 0x00, 0x00, 0x00, 0x31, 0xc0, 0x49, 0x8d, 0xb4, 0x24, 0xff,
        0x0f, 0x00, 0x00, 0xba, 0x02, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83,
        0xf8, 0xf2, 0x0f, 0x85, 0xd7, 0x00, 0x00, 0x00, 0x31, 0xc0, 0x31, 0xf6,
        0x0f, 0x05, 0x48, 0x83, 0xf8, 0xf2, 0x0f, 0x85, 0xc7, 0x00, 0x00, 0x00,
        0x31, 0xc0, 0x31, 0xd2, 0x0f, 0x05, 0x48, 0x85, 0xc0, 0x0f, 0x85, 0xb8,
        0x00, 0x00, 0x00, 0x31, 0xc0, 0xbf, 0x63, 0x00, 0x00, 0x00, 0x49, 0x8d,
        0x74, 0x24, 0xfc, 0xba, 0x08, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83,
        0xf8, 0xf7, 0x0f, 0x85, 0x9b, 0x00, 0x00, 0x00, 0x31, 0xc0, 0x31, 0xff,
        0x49, 0x8d, 0x74, 0x24, 0xfc, 0x48, 0xc7, 0x06, 0x00, 0x00, 0x00, 0x00,
        0xba, 0x02, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0x02, 0x75,
        0x7e, 0x31, 0xc0, 0x49, 0x8d, 0x74, 0x24, 0xfe, 0xba, 0x08, 0x00, 0x00,
        0x00, 0x0f, 0x05, 0x48, 0x83, 0xf8, 0x06, 0x75, 0x6a, 0x31, 0xc0, 0x49,
        0x8d, 0x74, 0x24, 0xfc, 0xba, 0x08, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x48,
        0x85, 0xc0, 0x75, 0x57, 0x48, 0xb8, 0x43, 0x6f, 0x73, 0x6d, 0x6f, 0x73,
        0x21, 0x0a, 0x48, 0x39, 0x06, 0x75, 0x48, 0xb8, 0x01, 0x00, 0x00, 0x00,
        0xbf, 0x01, 0x00, 0x00, 0x00, 0xba, 0x08, 0x00, 0x00, 0x00, 0x0f, 0x05,
        0x48, 0x83, 0xf8, 0x08, 0x75, 0x31, 0xb8, 0x01, 0x00, 0x00, 0x00, 0x48,
        0x8d, 0x35, 0x33, 0x00, 0x00, 0x00, 0xba, 0x01, 0x00, 0x00, 0x00, 0x0f,
        0x05, 0x48, 0x83, 0xf8, 0xe4, 0x75, 0x18, 0xb8, 0xff, 0xff, 0xff, 0x7f,
        0x0f, 0x05, 0x48, 0x83, 0xf8, 0xda, 0x75, 0x0b, 0x31, 0xff, 0xb8, 0x3c,
        0x00, 0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b, 0xbf, 0x01, 0x00, 0x00, 0x00,
        0xb8, 0x3c, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b, 0x48, 0x65, 0x6c,
        0x6c, 0x6f, 0x2c, 0x20, 0x43, 0x6f, 0x73, 0x6d, 0x6f, 0x73, 0x21, 0x0a,
    ];
    internal const ulong UserLimit = 0x0000800000000000;
    internal const ulong StackOffset = 0x200000;
    internal const int EntryOffset = 0x100;
    internal const int MaxPrintBytes = 512;

    internal static bool IsValidBase(ulong imageBase) =>
        imageBase >= 4096 && imageBase <= UserLimit - StackOffset - 4096 &&
        (imageBase & 4095) == 0 &&
        (imageBase >> 39) == ((imageBase + StackOffset) >> 39);

    private static byte[] CreateHeader(ulong imageBase, int fileBytes)
    {
        byte[] image = new byte[fileBytes];
        image[0] = 0x7f;
        image[1] = (byte)'E';
        image[2] = (byte)'L';
        image[3] = (byte)'F';
        image[4] = 2;
        image[5] = 1;
        image[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(18), 62);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(24), imageBase + EntryOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(52), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(54), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(64), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(68), 5);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(80), imageBase);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(96), (ulong)image.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(104), 0x800);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(112), 4096);
        return image;
    }

    internal static bool TryCreateDiagnostic(ulong imageBase, out byte[] image,
        bool execute = false, bool syscall = false)
    {
        image = [];
        if ((syscall && !execute) || !IsValidBase(imageBase))
        {
            return false;
        }

        image = CreateHeader(imageBase, syscall ? 0x400 : 0x200);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(EntryOffset), execute ? UserCodeWord : CodeWord);
        if (syscall)
        {
            SyscallProgram.CopyTo(image.AsSpan(EntryOffset));
        }
        else if (execute)
        {
            image[EntryOffset + 8] = 0x0f;
            image[EntryOffset + 9] = 0x0b;
        }
        return true;
    }

    // Only the bounded, position-independent diagnostic command profiles may
    // change slots. Validate every original byte before changing any addresses.
    // The ordinary ELF loader and native execution gate validate the result again.
    internal static bool TryRebaseApprovedCommand(ulong imageBase, ReadOnlySpan<byte> snapshot,
        out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase) || snapshot.Length != 0x400)
        {
            return false;
        }

        ulong entry = BinaryPrimitives.ReadUInt64LittleEndian(snapshot.Slice(24, 8));
        if (entry < EntryOffset)
        {
            return false;
        }

        ulong sourceBase = entry - EntryOffset;
        if (!IsValidBase(sourceBase))
        {
            return false;
        }

        bool loop = IsLoopImage(sourceBase, snapshot);
        if (!loop &&
            !(TryCreateDiagnostic(sourceBase, out byte[] diagnostic, execute: true, syscall: true) &&
              snapshot.SequenceEqual(diagnostic)) &&
            !IsBudgetImage(sourceBase, snapshot) &&
            !IsScriptImage(sourceBase, snapshot) &&
            !IsFaultImage(sourceBase, snapshot) &&
            !IsExitImage(sourceBase, snapshot) &&
            !IsArgsImage(sourceBase, snapshot) &&
            !TryGetPrintMessage(sourceBase, snapshot, out _))
        {
            return false;
        }

        image = snapshot.ToArray();
        // ELF entry and first PT_LOAD virtual address. The loop has a second,
        // zero-filled RW/NX TLS segment whose virtual address follows the code.
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(24), imageBase + EntryOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(80), imageBase);
        if (loop)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(136), imageBase + 4096);
        }
        return true;
    }

    // A separately authored static x64 print command. Its executable code is
    // not the fixed diagnostic. Live execution uses its own bounded profile.
    // A structural profile, independent of command name and message.
    // Native code verifies the instructions again before entering CPL3.
    internal static bool TryGetPrintMessage(ulong imageBase, ReadOnlySpan<byte> snapshot, out string message)
    {
        message = string.Empty;
        const int codeLength = 42;
        if (snapshot.Length != 0x400)
        {
            return false;
        }
        int length = BinaryPrimitives.ReadInt32LittleEndian(snapshot.Slice(EntryOffset + 18, 4));
        if (length <= 0 || length > MaxPrintBytes)
        {
            return false;
        }
        ReadOnlySpan<byte> bytes = snapshot.Slice(EntryOffset + codeLength, length);
        foreach (byte b in bytes)
        {
            if ((b < 32 || b > 126) && b != 9 && b != 10 && b != 13)
            {
                return false;
            }
        }
        if (!TryCreatePrint(imageBase, bytes, out byte[] reference) || !snapshot.SequenceEqual(reference))
        {
            return false;
        }
        char[] chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = (char)bytes[i];
        }
        message = new string(chars);
        return true;
    }

    // A finite native program, not an interpreter in the kernel. The host
    // compiles declarative source to ordinary x64 SYSCALL instructions.
    internal static bool TryCreateScript(ulong imageBase, ReadOnlySpan<string> lines, out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase) || lines.Length == 0 || lines.Length > ScriptMaxWrites + 1)
        {
            return false;
        }
        byte[] candidate = CreateHeader(imageBase, 0x400);
        Span<byte> entry = candidate.AsSpan(EntryOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(entry, ScriptCodeWord);
        int code = 8, data = 0;
        for (int i = 0; i < lines.Length - 1; i++)
        {
            string line = lines[i];
            int fd = line.StartsWith("write ", StringComparison.Ordinal) ? 1 :
                line.StartsWith("stderr ", StringComparison.Ordinal) ? 2 : 0;
            if (fd == 0)
            {
                return false;
            }
            ReadOnlySpan<char> message = line.AsSpan(fd == 1 ? 6 : 7);
            if (message.Length >= MaxPrintBytes || message.Length + 1 > MaxPrintBytes - data)
            {
                return false;
            }
            foreach (char c in message)
            {
                if (c < 32 || c > 126)
                {
                    return false;
                }
                entry[ScriptDataOffset + data++] = (byte)c;
            }
            entry[ScriptDataOffset + data++] = 10;
            int length = message.Length + 1;
            Span<byte> instruction = entry.Slice(code, ScriptWriteLength);
            instruction[0] = 0xb8;
            BinaryPrimitives.WriteInt32LittleEndian(instruction[1..], 1);
            instruction[5] = 0xbf;
            BinaryPrimitives.WriteInt32LittleEndian(instruction[6..], fd);
            instruction[10] = 0x48; instruction[11] = 0x8d; instruction[12] = 0x35;
            BinaryPrimitives.WriteInt32LittleEndian(instruction[13..], ScriptDataOffset + data - length - (code + 17));
            instruction[17] = 0xba;
            BinaryPrimitives.WriteInt32LittleEndian(instruction[18..], length);
            instruction[22] = 0x0f; instruction[23] = 0x05;
            code += ScriptWriteLength;
        }
        string last = lines[^1];
        if (!last.StartsWith("exit ", StringComparison.Ordinal) ||
            !TryGetExpectedExitCode([last[5..]], out int status))
        {
            return false;
        }
        Span<byte> end = entry.Slice(code, ScriptExitLength);
        end[0] = 0xbf;
        BinaryPrimitives.WriteInt32LittleEndian(end[1..], status);
        end[5] = 0xb8;
        BinaryPrimitives.WriteInt32LittleEndian(end[6..], 60);
        end[10] = 0x0f; end[11] = 0x05; end[12] = 0x0f; end[13] = 0x0b;
        image = candidate;
        return true;
    }

    // Independent structural validation of the immutable snapshot, including
    // complete header, all instruction bytes, displacement, lengths and padding.
    internal static bool IsScriptImage(ulong imageBase, ReadOnlySpan<byte> snapshot)
    {
        if (!IsValidBase(imageBase) || snapshot.Length != 0x400 ||
            !snapshot[..EntryOffset].SequenceEqual(CreateHeader(imageBase, 0x400).AsSpan(0, EntryOffset)))
        {
            return false;
        }
        ReadOnlySpan<byte> entry = snapshot[EntryOffset..];
        if (BinaryPrimitives.ReadUInt64LittleEndian(entry) != ScriptCodeWord)
        {
            return false;
        }
        int code = 8, data = 0, writes = 0;
        while (entry[code] != 0xbf)
        {
            if (writes++ == ScriptMaxWrites)
            {
                return false;
            }
            ReadOnlySpan<byte> ins = entry.Slice(code, ScriptWriteLength);
            int fd = BinaryPrimitives.ReadInt32LittleEndian(ins[6..]);
            int length = BinaryPrimitives.ReadInt32LittleEndian(ins[18..]);
            if (ins[0] != 0xb8 || BinaryPrimitives.ReadInt32LittleEndian(ins[1..]) != 1 ||
                ins[5] != 0xbf || (fd != 1 && fd != 2) ||
                ins[10] != 0x48 || ins[11] != 0x8d || ins[12] != 0x35 ||
                BinaryPrimitives.ReadInt32LittleEndian(ins[13..]) != ScriptDataOffset + data - (code + 17) ||
                ins[17] != 0xba || length <= 0 || length > MaxPrintBytes - data ||
                ins[22] != 0x0f || ins[23] != 0x05)
            {
                return false;
            }
            data += length;
            code += ScriptWriteLength;
        }
        ReadOnlySpan<byte> exit = entry.Slice(code, ScriptExitLength);
        if (BinaryPrimitives.ReadUInt32LittleEndian(exit[1..]) > 255 ||
            exit[5] != 0xb8 || BinaryPrimitives.ReadInt32LittleEndian(exit[6..]) != 60 ||
            exit[10] != 0x0f || exit[11] != 0x05 || exit[12] != 0x0f || exit[13] != 0x0b)
        {
            return false;
        }
        foreach (byte b in entry.Slice(code + ScriptExitLength, ScriptDataOffset - code - ScriptExitLength))
        {
            if (b != 0)
            {
                return false;
            }
        }
        foreach (byte b in entry.Slice(ScriptDataOffset, data))
        {
            if (b != 10 && (b < 32 || b > 126))
            {
                return false;
            }
        }
        foreach (byte b in entry[(ScriptDataOffset + data)..])
        {
            if (b != 0)
            {
                return false;
            }
        }
        return true;
    }

    internal static bool TryCreateBudget(ulong imageBase, out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase))
        {
            return false;
        }
        image = CreateHeader(imageBase, 0x400);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(EntryOffset), BudgetCodeWord);
        return true;
    }

    internal static bool IsBudgetImage(ulong imageBase, ReadOnlySpan<byte> snapshot) =>
        TryCreateBudget(imageBase, out byte[] reference) && snapshot.SequenceEqual(reference);

    // Separate RX code and zero-filled RW/NX process-owned TLS page.
    internal const ulong LoopCodeWord = 0x0000002504FF4864;
    internal static ReadOnlySpan<byte> LoopProgram =>
    [
        0x64, 0x48, 0xff, 0x04, 0x25, 0, 0, 0, 0, // inc qword ptr fs:[0]
        0x65, 0x48, 0xff, 0x04, 0x25, 0, 0, 0, 0, // inc qword ptr gs:[0]
        0x49, 0xff, 0xc4,                         // inc r12
        0xeb, 0xe9,                               // jmp entry
        0x0f, 0x0b                                // ud2
    ];
    internal static bool TryCreateLoop(ulong imageBase, out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase))
        {
            return false;
        }
        image = CreateHeader(imageBase, 0x400);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(56), 2);
        // Second PT_LOAD: p_offset=0, file size=0, memory size=one page.
        // Page-aligned zero-fill segment, writable and not executable.
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(120), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(124), 6);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(136), imageBase + 4096);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(160), 4096);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(168), 4096);
        LoopProgram.CopyTo(image.AsSpan(EntryOffset));
        return true;
    }

    internal static bool IsLoopImage(ulong imageBase, ReadOnlySpan<byte> snapshot) =>
        TryCreateLoop(imageBase, out byte[] reference) && snapshot.SequenceEqual(reference);

    internal static bool TryGetInstructionBudget(ReadOnlySpan<string> arguments, out int budget)
    {
        if (!TryGetExpectedExitCode(arguments, out budget) || budget == 0)
        {
            budget = -1;
            return false;
        }
        return true;
    }

    internal static bool TryCreateFault(ulong imageBase, out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase))
        {
            return false;
        }
        image = CreateHeader(imageBase, 0x400);
        FaultProgram.CopyTo(image.AsSpan(EntryOffset));
        return true;
    }

    internal static bool IsFaultImage(ulong imageBase, ReadOnlySpan<byte> snapshot) =>
        TryCreateFault(imageBase, out byte[] reference) && snapshot.SequenceEqual(reference);

    internal static bool TryGetExpectedFaultVector(ReadOnlySpan<string> arguments, out int vector)
    {
        vector = -1;
        if (arguments.Length != 1)
        {
            return false;
        }
        vector = arguments[0] switch
        {
            "ud" => 6,
            "gp" => 13,
            "pf" => 14,
            _ => -1
        };
        return vector >= 0;
    }

    internal static bool TryCreateExit(ulong imageBase, out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase))
        {
            return false;
        }
        image = CreateHeader(imageBase, 0x400);
        ExitProgram.CopyTo(image.AsSpan(EntryOffset));
        return true;
    }

    internal static bool IsExitImage(ulong imageBase, ReadOnlySpan<byte> snapshot) =>
        TryCreateExit(imageBase, out byte[] reference) && snapshot.SequenceEqual(reference);

    internal static bool TryGetExpectedExitCode(ReadOnlySpan<string> arguments, out int code)
    {
        code = -1;
        if (arguments.Length != 1 || string.IsNullOrEmpty(arguments[0]) || arguments[0].Length > 3)
        {
            return false;
        }
        int value = 0;
        foreach (char c in arguments[0])
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
            value = value * 10 + c - '0';
        }
        if (value > 255)
        {
            return false;
        }
        code = value;
        return true;
    }

    internal static bool TryCreateArgs(ulong imageBase, out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase))
        {
            return false;
        }
        image = CreateHeader(imageBase, 0x400);
        ArgsProgram.CopyTo(image.AsSpan(EntryOffset));
        return true;
    }

    internal static bool IsArgsImage(ulong imageBase, ReadOnlySpan<byte> snapshot) =>
        TryCreateArgs(imageBase, out byte[] reference) && snapshot.SequenceEqual(reference);

    internal static bool TryGetExpectedArguments(ReadOnlySpan<string> arguments, out string message)
    {
        message = string.Empty;
        if (arguments.Length == 0 || arguments.Length > MaxArguments)
        {
            return false;
        }
        int total = 0;
        foreach (string argument in arguments)
        {
            if (string.IsNullOrEmpty(argument) || argument.Length >= MaxPrintBytes ||
                argument.Length + 1 > MaxPrintBytes - total)
            {
                return false;
            }
            foreach (char c in argument)
            {
                if (c < 32 || c > 126)
                {
                    return false;
                }
            }
            total += argument.Length + 1;
        }
        foreach (string argument in arguments)
        {
            message += argument + "\n";
        }
        return true;
    }

    internal static bool TryCreatePrint(ulong imageBase, ReadOnlySpan<byte> message, out byte[] image)
    {
        image = [];
        if (!IsValidBase(imageBase) || message.IsEmpty || message.Length > MaxPrintBytes)
        {
            return false;
        }

        // Linux x64 write(1, message, length), exit(0 if full write else 1).
        // All instructions are position independent within the fixed ET_EXEC.
        ReadOnlySpan<byte> code =
        [
            0xB8, 1, 0, 0, 0,                // mov eax, 1
            0xBF, 1, 0, 0, 0,                // mov edi, 1
            0x48, 0x8D, 0x35, 0, 0, 0, 0,    // lea rsi, [rip+disp32]
            0xBA, 0, 0, 0, 0,                // mov edx, length
            0x0F, 0x05,                      // syscall
            0x31, 0xFF,                      // xor edi, edi
            0x48, 0x39, 0xD0,                // cmp rax, rdx
            0x40, 0x0F, 0x95, 0xC7,          // setne dil
            0xB8, 60, 0, 0, 0,               // mov eax, 60
            0x0F, 0x05,                      // syscall
            0x0F, 0x0B                       // ud2 (no fallthrough)
        ];
        image = CreateHeader(imageBase, 0x400);
        Span<byte> entry = image.AsSpan(EntryOffset);
        code.CopyTo(entry);
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(13, 4), code.Length - 17);
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(18, 4), message.Length);
        message.CopyTo(entry[code.Length..]);
        return true;
    }
}
