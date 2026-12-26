// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;

namespace Cosmos.Kernel.Plugs.System.IO;

/// <summary>
/// Memory mapping state class.
/// </summary>
internal sealed class MappingState
{
    public MappingState(IntPtr address, ulong length, long offset, bool writable, SharedFileMapping? sharedFileMapping, FileDescriptorTable.OpenFileState? openFile)
    {
        Address = address;
        Length = length;
        Offset = offset;
        Writable = writable;
        Shared = sharedFileMapping is not null;
        SharedFileMapping = sharedFileMapping;
        OpenFile = openFile;
    }

    public IntPtr Address { get; }
    public ulong Length { get; }
    public long Offset { get; }
    public bool Writable { get; }
    [MemberNotNullWhen(true, nameof(SharedFileMapping), nameof(OpenFile))]
    public bool Shared { get; }
    public SharedFileMapping? SharedFileMapping { get; }

    /// <summary>
    /// The open file a shared view was mapped from. The view holds a reference
    /// on it until it is unmapped, and writes back through it.
    /// </summary>
    public FileDescriptorTable.OpenFileState? OpenFile { get; }
}
