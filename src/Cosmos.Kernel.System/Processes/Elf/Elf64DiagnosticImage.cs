// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using Cosmos.Kernel.HAL.Processes;

namespace Cosmos.Kernel.System.Processes.Elf;

// A minimal static ELF64 executable used solely to verify that the actual
// ELF loader populated the executable and initial-stack translations.
// The separate opt-in execution variant has a fixed, bounded user program.
internal static class Elf64DiagnosticImage
{
    internal const ulong CodeWord = 0x900B0F0000002AB8; // mov eax,42; ud2; nop
    // mov eax,[rsp]; add eax,40; int 0xf2. The following UD2 is never
    // expected to execute, but prevents fallthrough if a gate returns.
    internal const ulong UserCodeWord = 0xF2CD28C08324048B;
    internal const ulong SyscallCodeWord = 0x0001BF00000001B8;
    // x64 Linux register/number convention: write(1,message,15), verify
    // return 15; unknown syscall, verify -ENOSYS; exit(0) or exit(1).
    internal static ReadOnlySpan<byte> SyscallProgram =>
    [
        0xb8, 0x01, 0x00, 0x00, 0x00, 0xbf, 0x01, 0x00, 0x00, 0x00, 0x48, 0x8d,
        0x35, 0x33, 0x00, 0x00, 0x00, 0xba, 0x0f, 0x00, 0x00, 0x00, 0x0f, 0x05,
        0x48, 0x83, 0xf8, 0x0f, 0x75, 0x18, 0xb8, 0xff, 0xff, 0xff, 0x7f, 0x0f,
        0x05, 0x48, 0x83, 0xf8, 0xda, 0x75, 0x0b, 0x31, 0xff, 0xb8, 0x3c, 0x00,
        0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b, 0xbf, 0x01, 0x00, 0x00, 0x00, 0xb8,
        0x3c, 0x00, 0x00, 0x00, 0x0f, 0x05, 0x0f, 0x0b, 0x48, 0x65, 0x6c, 0x6c,
        0x6f, 0x2c, 0x20, 0x43, 0x6f, 0x73, 0x6d, 0x6f, 0x73, 0x21, 0x0a,
    ];
    internal const ulong ArgumentCount = 2;
    internal const int StackBytes = 8192;
    internal const ulong ResidentLimit = 3 * 4096;
    internal const ulong TableLimit = 8;
    private const ulong UserLimit = 0x0000800000000000;
    private const ulong StackOffset = 0x200000;
    private const int EntryOffset = 0x100;

    internal static bool TryCreate(ulong imageBase, out byte[] image,
        out ElfLoadPolicy policy, out ulong stackTop, bool execute = false, bool syscall = false)
    {
        image = [];
        policy = default;
        stackTop = 0;
        if ((syscall && !execute) || imageBase < 4096 || imageBase > UserLimit - StackOffset - 4096 ||
            (imageBase & 4095) != 0 ||
            (imageBase >> 39) != ((imageBase + StackOffset) >> 39))
        {
            return false;
        }
        stackTop = imageBase + StackOffset;
        policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, ResidentLimit);
        image = new byte[0x200];
        image[0] = 0x7f;
        image[1] = (byte)'E';
        image[2] = (byte)'L';
        image[3] = (byte)'F';
        image[4] = 2;
        image[5] = 1;
        image[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(18), (ushort)ElfMachine.X64);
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

    // Use the production ELF preparation transaction. The caller owns the
    // sealed PreparedUserProcess and must retire it, including on failure.
    internal static ElfLoadStatus Prepare(ulong imageBase,
        Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata, bool execute = false, bool syscall = false)
    {
        process = null;
        metadata = null;
        if (!TryCreate(imageBase, out byte[] image, out ElfLoadPolicy policy, out ulong stackTop, execute, syscall))
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        // Deterministic auxiliary-vector bytes for a controlled diagnostic image,
        // not entropy for real user applications.
        return Elf64ProcessLoader.PrepareSnapshot(image, policy, ResidentLimit, stackTop, StackBytes,
            [syscall ? "vmsyscall" : execute ? "vmring3" : "vmelf", "diagnostic"], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }
}
