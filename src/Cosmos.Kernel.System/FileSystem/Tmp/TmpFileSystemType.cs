// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.System.FileSystem.Tmp;

/// <summary>
/// The driver behind the <c>/tmp</c> of <see cref="VfsManager"/>. It is not
/// registered under a name, so it takes none from a kernel that has a RAM disk
/// of its own.
/// </summary>
internal sealed class TmpFileSystemType : IVfsFileSystemType
{
    /// <summary>Share of the RAM the files can fill, as a divisor: half, as Linux's tmpfs.</summary>
    private const ulong RamDivisor = 2;

    /// <summary>
    /// Creates an empty filesystem; it has no backing store to look for.
    /// </summary>
    /// <param name="source">Ignored.</param>
    /// <param name="flags">Ignored: the VFS enforces them.</param>
    /// <param name="superblock">The new filesystem.</param>
    /// <returns>Always true.</returns>
    public bool TryMount(ReadOnlySpan<char> source, MountFlags flags, [NotNullWhen(true)] out IVfsSuperblock? superblock)
    {
        superblock = new TmpSuperblock((long)(PageAllocator.TotalPageCount * PageAllocator.PageSize / RamDivisor / TmpSuperblock.ChunkBytes));
        return true;
    }

    /// <inheritdoc />
    public bool TryFormat(ReadOnlySpan<char> source, IVfsFormatOptions? options) => false;

    /// <inheritdoc />
    public bool TryDestroy(ReadOnlySpan<char> source) => false;
}
