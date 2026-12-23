// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Adapted from the Cosmospolitan CABI ELF loader (ProjectLithos).

namespace Cosmos.Kernel.System.Processes.Elf;

internal enum ElfMachine : ushort
{
    X64 = 62,
    Arm64 = 183
}

[Flags]
internal enum ElfSegmentFlags : uint
{
    Execute = 1,
    Write = 2,
    Read = 4
}

internal enum ElfLoadStatus
{
    Success,
    InvalidPolicy,
    InvalidExecutable,
    WrongMachine,
    UnsupportedExecutable,
    ResourceLimit,
    MappingFailed,
    FileOpenFailed,
    FileReadFailed,
    NotRegularFile,
    FileChanged
}

// UserEnd is exclusive; all addresses are target virtual addresses, not host pointers.
internal readonly record struct ElfLoadPolicy(
    ElfMachine Machine, ulong UserStart, ulong UserEnd, ulong PageSize, ulong MaximumMappedBytes);

internal readonly record struct ElfLoadSegment(
    ulong VirtualAddress, ulong FileOffset, ulong FileSize, ulong MemorySize,
    ulong PageStart, ulong PageBytes, ElfSegmentFlags Flags);

internal sealed class Elf64LoadPlan
{
    private readonly ElfLoadSegment[] _segments;

    internal Elf64LoadPlan(ulong entryPoint, ulong mappedBytes, ushort programHeaderCount,
        ulong? programHeaderAddress, ElfLoadSegment[] segments)
    {
        EntryPoint = entryPoint;
        MappedBytes = mappedBytes;
        ProgramHeaderCount = programHeaderCount;
        ProgramHeaderAddress = programHeaderAddress;
        _segments = segments;
    }

    internal ulong EntryPoint { get; }
    internal ulong MappedBytes { get; }
    internal ushort ProgramHeaderCount { get; }
    // Null when the program header table is not in a loadable segment;
    // the future startup-stack builder must arrange its own readable copy.
    internal ulong? ProgramHeaderAddress { get; }
    internal ReadOnlySpan<ElfLoadSegment> Segments => _segments;
}
