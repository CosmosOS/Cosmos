// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;

namespace Cosmos.Kernel.Plugs.System.IO;

/// <summary>
/// Memory mapping state class.
/// </summary>
internal sealed class MappingState
{
    public MappingState(IntPtr address, ulong length, int fd, long offset, bool writable, SharedFileMapping? sharedFileMapping)
    {
        Address = address;
        Length = length;
        Fd = fd;
        Offset = offset;
        Writable = writable;
        Shared = sharedFileMapping is not null;
        SharedFileMapping = sharedFileMapping;
    }

    public IntPtr Address { get; set; }
    public ulong Length { get; }
    public int Fd { get; }
    public long Offset { get; }
    public bool Writable { get; }
    [MemberNotNullWhen(true, nameof(SharedFileMapping))]
    public bool Shared { get; }
    public SharedFileMapping? SharedFileMapping { get; }
}
