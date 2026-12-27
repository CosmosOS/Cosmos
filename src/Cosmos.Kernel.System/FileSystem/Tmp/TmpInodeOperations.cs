// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;

namespace Cosmos.Kernel.System.FileSystem.Tmp;

/// <summary>
/// Directory and metadata operations of the RAM filesystem. Names match
/// case-sensitively, and there are no symbolic links.
/// </summary>
internal sealed class TmpInodeOperations : IInodeOperations
{
    /// <summary>Unit of <see cref="VfsStat.Blocks"/>: 512-byte sectors, whatever the block size.</summary>
    private const int SectorBytes = 512;

    /// <inheritdoc />
    public bool Lookup(IVfsInode dir, ReadOnlySpan<char> name, [NotNullWhen(true)] out IVfsInode? child)
    {
        child = null;
        if (dir is TmpInode { Children: { } children } && children.TryGetValue(name.ToString(), out TmpInode? found))
        {
            child = found;
        }

        return child is not null;
    }

    /// <inheritdoc />
    public bool ReadDir(IVfsInode dir, out IReadOnlyList<IVfsInode> entries)
    {
        if (dir is not TmpInode { Children: { } children })
        {
            entries = [];
            return false;
        }

        // A copy: the caller may delete what it lists.
        entries = [.. children.Values];
        return true;
    }

    /// <inheritdoc />
    public bool Create(IVfsInode dir, ReadOnlySpan<char> name, VfsMode mode, [NotNullWhen(true)] out IVfsInode? inode)
        => TryAdd(dir, name, VfsMode.RegularFile | (mode & ~VfsMode.FileTypeMask), out inode);

    /// <inheritdoc />
    public bool Mkdir(IVfsInode dir, ReadOnlySpan<char> name, VfsMode mode, [NotNullWhen(true)] out IVfsInode? inode)
        => TryAdd(dir, name, VfsMode.Directory | (mode & ~VfsMode.FileTypeMask), out inode);

    /// <inheritdoc />
    public bool Symlink(IVfsInode dir, ReadOnlySpan<char> name, ReadOnlySpan<char> target, [NotNullWhen(true)] out IVfsInode? inode)
    {
        inode = null;
        return false;
    }

    /// <inheritdoc />
    public bool Unlink(IVfsInode dir, ReadOnlySpan<char> name)
    {
        string childName = name.ToString();
        if (dir is not TmpInode { Children: { } children } parent
            || !children.TryGetValue(childName, out TmpInode? file)
            || file.Chunks is null)
        {
            return false;
        }

        children.Remove(childName);
        file.IsLinked = false;
        file.Superblock.Resize(file, file.Chunks, 0);
        Touch(parent);
        return true;
    }

    /// <inheritdoc />
    public bool Rmdir(IVfsInode dir, ReadOnlySpan<char> name)
    {
        string childName = name.ToString();
        if (dir is not TmpInode { Children: { } children } parent
            || !children.TryGetValue(childName, out TmpInode? directory)
            || directory.Children is not { Count: 0 })
        {
            return false;
        }

        children.Remove(childName);
        directory.IsLinked = false;
        Touch(parent);
        return true;
    }

    /// <inheritdoc />
    public bool Rename(IVfsInode oldParent, ReadOnlySpan<char> oldName, IVfsInode newParent, ReadOnlySpan<char> newName)
    {
        string oldChildName = oldName.ToString();
        string newChildName = newName.ToString();
        if (oldParent is not TmpInode { Children: { } oldChildren } source
            || newParent is not TmpInode { Children: { } newChildren, IsLinked: true } destination
            || !IsValidName(newChildName)
            || !oldChildren.TryGetValue(oldChildName, out TmpInode? moved)
            || !newChildren.TryAdd(newChildName, moved))
        {
            return false;
        }

        oldChildren.Remove(oldChildName);
        moved.Name = newChildName;
        moved.ChangeTime = TmpSuperblock.Now();
        Touch(source);
        Touch(destination);
        return true;
    }

    /// <inheritdoc />
    public bool GetAttr(IVfsInode inode, out VfsStat stat)
    {
        stat = default;
        if (inode is not TmpInode node)
        {
            return false;
        }

        stat.InodeNumber = node.InodeNumber;
        stat.Mode = node.Mode;
        stat.LinkCount = node.IsLinked ? 1u : 0u;
        stat.Uid = node.Uid;
        stat.Gid = node.Gid;
        stat.Size = (ulong)node.Size;
        stat.PreferredBlockSize = TmpSuperblock.ChunkBytes;
        stat.Blocks = (ulong)(node.Chunks?.Count ?? 0) * (TmpSuperblock.ChunkBytes / SectorBytes);
        stat.AccessTime = node.AccessTime;
        stat.ModificationTime = node.ModificationTime;
        stat.ChangeTime = node.ChangeTime;
        return true;
    }

    /// <inheritdoc />
    public bool SetAttr(IVfsInode inode, SetAttrFlags flags, in VfsStat attributes)
    {
        if (inode is not TmpInode node)
        {
            return false;
        }

        if ((flags & SetAttrFlags.Size) != 0)
        {
            if (node.Chunks is null || attributes.Size > long.MaxValue)
            {
                return false;
            }

            node.Superblock.Resize(node, node.Chunks, (long)attributes.Size);
        }

        if ((flags & SetAttrFlags.Mode) != 0)
        {
            node.Mode = (node.Mode & VfsMode.FileTypeMask) | (attributes.Mode & ~VfsMode.FileTypeMask);
        }

        if ((flags & SetAttrFlags.Uid) != 0)
        {
            node.Uid = attributes.Uid;
        }

        if ((flags & SetAttrFlags.Gid) != 0)
        {
            node.Gid = attributes.Gid;
        }

        if ((flags & SetAttrFlags.AccessTime) != 0)
        {
            node.AccessTime = attributes.AccessTime;
        }

        if ((flags & SetAttrFlags.ModificationTime) != 0)
        {
            node.ModificationTime = attributes.ModificationTime;
        }

        node.ChangeTime = (flags & SetAttrFlags.ChangeTime) != 0 ? attributes.ChangeTime : TmpSuperblock.Now();
        return true;
    }

    private static bool TryAdd(IVfsInode dir, ReadOnlySpan<char> name, VfsMode mode, [NotNullWhen(true)] out IVfsInode? inode)
    {
        inode = null;
        string childName = name.ToString();
        if (dir is not TmpInode { Children: { } children, IsLinked: true } parent
            || !IsValidName(childName)
            || children.ContainsKey(childName))
        {
            return false;
        }

        TmpInode created = parent.Superblock.CreateInode(childName, mode);
        children.Add(childName, created);
        Touch(parent);
        inode = created;
        return true;
    }

    /// <summary>Records that the entries of a directory changed.</summary>
    /// <param name="directory">The directory.</param>
    private static void Touch(TmpInode directory)
    {
        directory.ModificationTime = TmpSuperblock.Now();
        directory.ChangeTime = directory.ModificationTime;
    }

    private static bool IsValidName(string name) => name.Length is > 0 and <= TmpSuperblock.MaxNameChars;
}
