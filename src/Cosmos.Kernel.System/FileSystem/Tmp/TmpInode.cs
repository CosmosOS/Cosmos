// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.FileSystem.Tmp;

/// <summary>
/// A file or a directory of the RAM filesystem. A directory holds its children
/// by name, a file the chunks written so far.
/// </summary>
internal sealed class TmpInode : IVfsInode
{
    /// <summary>The filesystem that owns this inode.</summary>
    public TmpSuperblock Superblock { get; }

    /// <summary>Inode number, never reused within the filesystem.</summary>
    public ulong InodeNumber { get; }

    /// <inheritdoc />
    public string Name { get; internal set; }

    /// <summary>File type and permission bits.</summary>
    public VfsMode Mode { get; internal set; }

    /// <summary>Owner user id.</summary>
    public uint Uid { get; internal set; }

    /// <summary>Owner group id.</summary>
    public uint Gid { get; internal set; }

    /// <summary>File size in bytes; 0 for a directory.</summary>
    public long Size { get; internal set; }

    /// <summary>Last access time: the creation, unless it was set since.</summary>
    public VfsTimespec AccessTime { get; internal set; }

    /// <summary>Last time the content changed.</summary>
    public VfsTimespec ModificationTime { get; internal set; }

    /// <summary>Last time the content or the attributes changed.</summary>
    public VfsTimespec ChangeTime { get; internal set; }

    /// <summary>False once the entry was removed: a handle still open on the file
    /// can then no longer add chunks to it, which nothing would give back.</summary>
    public bool IsLinked { get; internal set; } = true;

    /// <summary>The entries of a directory by name; null for a file.</summary>
    public Dictionary<string, TmpInode>? Children { get; }

    /// <summary>The content of a file by chunk index; null for a directory. An index
    /// that is missing below <see cref="Size"/> is a hole and reads as zeros.
    /// The bytes of a chunk past <see cref="Size"/> are always zero.</summary>
    public Dictionary<long, byte[]>? Chunks { get; }

    /// <inheritdoc />
    public IInodeOperations InodeOperations => Superblock.InodeOperations;

    /// <inheritdoc />
    public IFileOperations? FileOperations => Chunks is null ? null : Superblock.FileOperations;

    /// <summary>
    /// Creates an empty file or directory.
    /// </summary>
    /// <param name="superblock">The filesystem that owns the inode.</param>
    /// <param name="inodeNumber">Its inode number.</param>
    /// <param name="name">Leaf name within the parent directory.</param>
    /// <param name="mode">File type and permission bits; the type says which of the two it is.</param>
    public TmpInode(TmpSuperblock superblock, ulong inodeNumber, string name, VfsMode mode)
    {
        Superblock = superblock;
        InodeNumber = inodeNumber;
        Name = name;
        Mode = mode;
        AccessTime = TmpSuperblock.Now();
        ModificationTime = AccessTime;
        ChangeTime = AccessTime;

        if ((mode & VfsMode.FileTypeMask) == VfsMode.Directory)
        {
            Children = new Dictionary<string, TmpInode>(StringComparer.Ordinal);
        }
        else
        {
            Chunks = [];
        }
    }
}
