// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.FileSystem.Tmp;

/// <summary>
/// Superblock callbacks of the RAM filesystem: there is nothing to write back.
/// </summary>
internal sealed class TmpSuperblockOperations : ISuperblockOperations
{
    /// <summary>Filesystem magic reported by statfs, the one of Linux's tmpfs.</summary>
    public const ulong Magic = 0x0102_1994u;

    /// <inheritdoc />
    public bool Sync(IVfsSuperblock superblock) => true;

    /// <inheritdoc />
    public bool StatFs(IVfsSuperblock superblock, out VfsStatFs statFs)
    {
        statFs = default;
        if (superblock is not TmpSuperblock tmp)
        {
            return false;
        }

        statFs.Type = Magic;
        statFs.BlockSize = TmpSuperblock.ChunkBytes;
        statFs.Blocks = (ulong)tmp.MaxChunkCount;
        statFs.FreeBlocks = (ulong)(tmp.MaxChunkCount - tmp.ChunkCount);
        statFs.AvailableBlocks = statFs.FreeBlocks;
        statFs.MaxNameLength = tmp.MaxNameLength;
        statFs.FragmentSize = TmpSuperblock.ChunkBytes;
        return true;
    }

    /// <inheritdoc />
    public void Drop(IVfsSuperblock superblock)
    {
        // The files go with the last reference to the superblock.
    }
}
