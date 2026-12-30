// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.FileSystem.Tmp;

namespace Cosmos.Kernel.System.FileSystem;

// TODO: the /dev/null and /dev/full devices, which files.lua of the Lua 5.5 test suite writes to.

/// <summary>
/// Path-level VFS operations: the kernel current directory, the virtual root
/// (the synthesized "/" that exists while nothing is mounted over it, with a
/// "/tmp" kept in RAM), and
/// whole-path create/unlink/rename/remove built on the handle layer —
/// including the semantics open handles depend on (delete-pending unlink,
/// destination-preserving rename).
/// </summary>
public static partial class VfsManager
{
    /// <summary>
    /// The filesystem of <see cref="TemporaryDirectory"/>, in a type of its own
    /// so that it is made the first time a path in there is looked up.
    /// </summary>
    private static class TemporaryStorage
    {
        internal static readonly VfsMount s_mount = Create();

        private static VfsMount Create()
        {
            TmpFileSystemType type = new();
            type.TryMount(default, MountFlags.None, out IVfsSuperblock? superblock);
            return new VfsMount("tmpfs", string.Empty, TemporaryDirectory, type, superblock!, null, MountFlags.None);
        }
    }

    /// <summary>Where <see cref="Path.GetTempPath"/> points, since the kernel has no
    /// environment to set <c>TMPDIR</c> in.</summary>
    private const string TemporaryDirectory = "/tmp";

    /// <summary>Leaf suffix used to move a rename destination aside until the real
    /// rename has succeeded — a replacing rename must not lose the
    /// destination when the rename itself fails.</summary>
    private const string ReplaceBackupSuffix = ".~replace";

    /// <summary>Handles produced by <see cref="TryOpenFile"/>; consulted so unlinking
    /// an open file can defer to the last close.</summary>
    private static readonly List<VfsFileHandle> s_openFileHandles = [];

    /// <summary>Kernel-wide current directory; always a normalized absolute path.</summary>
    /// <remarks>
    /// Internal with the path helpers below it: their only callers are the PAL
    /// adapter in <c>Cosmos.Kernel.Plugs</c>, and a kernel reaches the current
    /// directory through <see cref="global::System.IO.Directory"/>, which that
    /// adapter is plugged under. A second public anchor would just disagree
    /// with whatever cwd the kernel's own shell keeps.
    /// </remarks>
    internal static string CurrentDirectory { get; private set; } = "/";

    /// <summary>Sets <see cref="CurrentDirectory"/>; the target must exist and be a directory.</summary>
    internal static bool TrySetCurrentDirectory(string path)
    {
        string? fullPath = MakeAbsolute(path);
        if (fullPath is null || !TryStat(fullPath, out VfsStat stat))
        {
            return false;
        }

        if (!stat.IsDirectory)
        {
            return false;
        }

        CurrentDirectory = fullPath;
        return true;
    }

    /// <summary>Anchors a relative path at <see cref="CurrentDirectory"/> and strips
    /// trailing separators. Returns null for a null/empty input. Does not
    /// collapse <c>.</c>/<c>..</c> segments.</summary>
    internal static string? MakeAbsolute(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        string result = path[0] == DirectorySeparator
            ? path
            : JoinVfsPath(CurrentDirectory, path);

        int end = result.Length;
        while (end > 1 && result[end - 1] == DirectorySeparator)
        {
            end--;
        }

        return end == result.Length ? result : result.Substring(0, end);
    }

    private static string JoinVfsPath(string parent, string leaf) =>
        parent == s_directorySeparatorString ? parent + leaf : parent + s_directorySeparatorString + leaf;

    /// <summary>Splits an absolute path into its parent path and leaf name
    /// ("/mnt/dir/file" → "/mnt/dir" + "file"; "/file" → "/" + "file").</summary>
    internal static void SplitParentLeaf(string fullPath, out string parentPath, out string leaf)
    {
        int lastSeparator = fullPath.LastIndexOf('/');
        if (lastSeparator <= 0)
        {
            parentPath = s_directorySeparatorString;
            leaf = fullPath.Length > 1 ? fullPath.Substring(1) : string.Empty;
            return;
        }

        parentPath = fullPath.Substring(0, lastSeparator);
        leaf = fullPath.Substring(lastSeparator + 1);
    }

    /// <summary>True for "/", for every active mount point, and for "/tmp" while
    /// no mount covers it.</summary>
    internal static bool IsMountPoint(string fullPath)
    {
        return IsMountPoint(s_mounts, fullPath);
    }

    internal static bool IsMountPoint(IReadOnlyList<VfsMount> mounts, string fullPath)
    {
        return fullPath == s_directorySeparatorString
            || string.Equals(FindMount(mounts, fullPath)?.MountPoint, fullPath, PathComparison);
    }

    /// <summary>Stats any node by absolute path. "/" always succeeds: when no mount
    /// covers it, a synthesized read-only directory stat is returned so the
    /// root exists even on a system with nothing mounted.</summary>
    public static bool TryStat(string fullPath, out VfsStat stat)
    {
        if (TryResolve(fullPath, out IVfsInode? inode, out _))
        {
            return inode.InodeOperations.GetAttr(inode, out stat);
        }

        if (fullPath == s_directorySeparatorString)
        {
            stat = VirtualRootStat();
            return true;
        }

        stat = default;
        return false;
    }

    /// <summary>First path segments of all mount points and "tmp": the directory
    /// names a listing of the virtual root shows while no filesystem is mounted
    /// at "/".</summary>
    internal static string[] GetVirtualRootEntries() => GetVirtualRootEntries(s_mounts);

    internal static string[] GetVirtualRootEntries(IReadOnlyList<VfsMount> mounts)
    {
        List<string> collected = new(mounts.Count);
        for (int i = 0; i < mounts.Count; i++)
        {
            string mountPoint = mounts[i].MountPoint;
            if (mountPoint == s_directorySeparatorString)
            {
                continue;
            }

            int nextSeparator = mountPoint.IndexOf(DirectorySeparator, 1);
            string firstSegment = nextSeparator < 0
                ? mountPoint.Substring(1)
                : mountPoint.Substring(1, nextSeparator - 1);

            bool known = false;
            foreach (string previous in collected)
            {
                if (string.Equals(previous, firstSegment, PathComparison))
                {
                    known = true;
                    break;
                }
            }

            if (!known)
            {
                collected.Add(firstSegment);
            }
        }

        string temporary = TemporaryDirectory.Substring(1);
        if (!collected.Exists(entry => string.Equals(entry, temporary, PathComparison)))
        {
            collected.Add(temporary);
        }

        return [.. collected];
    }

    /// <summary>Creates a regular file at <paramref name="fullPath"/>; the parent
    /// directory must already exist on a mounted filesystem that is not
    /// read-only.</summary>
    public static bool TryCreateFile(string fullPath, VfsMode permissions)
    {
        SplitParentLeaf(fullPath, out string parentPath, out string leaf);
        if (leaf.Length == 0 || IsReadOnlyPath(parentPath))
        {
            return false;
        }

        if (!TryOpenDirectory(parentPath, out IVfsDirectoryHandle? parent))
        {
            return false;
        }

        VfsMode mode = (permissions & VfsMode.PermissionMask) | VfsMode.RegularFile;
        return parent.TryCreateFile(leaf, mode, out _);
    }

    /// <summary>Creates a directory at <paramref name="fullPath"/>; the parent
    /// directory must already exist on a mounted filesystem that is not
    /// read-only.</summary>
    public static bool TryCreateDirectory(string fullPath, VfsMode permissions)
    {
        SplitParentLeaf(fullPath, out string parentPath, out string leaf);
        if (leaf.Length == 0 || IsReadOnlyPath(parentPath))
        {
            return false;
        }

        if (!TryOpenDirectory(parentPath, out IVfsDirectoryHandle? parent))
        {
            return false;
        }

        VfsMode mode = (permissions & VfsMode.PermissionMask) | VfsMode.Directory;
        return parent.TryCreateDirectory(leaf, mode, out _);
    }

    /// <summary>Removes the file at <paramref name="fullPath"/>. When open handles
    /// still reference the node the removal is deferred to the last close
    /// (delete-pending) instead — FAT-style drivers free the data clusters
    /// immediately on unlink, out from under any live handle. Refused on a
    /// read-only mount.</summary>
    public static bool TryUnlink(string fullPath)
    {
        if (IsReadOnlyPath(fullPath))
        {
            return false;
        }

        if (MarkPendingIfOpen(fullPath))
        {
            return true;
        }

        SplitParentLeaf(fullPath, out string parentPath, out string leaf);
        if (!TryOpenDirectory(parentPath, out IVfsDirectoryHandle? parent))
        {
            return false;
        }

        return parent.TryUnlink(leaf);
    }

    /// <summary>Removes the directory at <paramref name="fullPath"/> (driver
    /// enforces emptiness). Refused on a read-only mount.</summary>
    public static bool TryRemoveDirectory(string fullPath)
    {
        if (IsReadOnlyPath(fullPath))
        {
            return false;
        }

        SplitParentLeaf(fullPath, out string parentPath, out string leaf);
        if (!TryOpenDirectory(parentPath, out IVfsDirectoryHandle? parent))
        {
            return false;
        }

        return parent.TryRemoveDirectory(leaf);
    }

    /// <summary>
    /// Renames <paramref name="oldFullPath"/> to <paramref name="newFullPath"/>,
    /// replacing an existing destination of the same kind (an existing
    /// destination directory must be empty). Refuses mount points, renames
    /// into the source's own subtree, and cross-mount renames. The
    /// destination survives a failed rename, and a destination that is still
    /// open goes delete-pending instead of being dropped under its handles.
    /// </summary>
    /// <param name="oldFullPath">Absolute path of the entry to move.</param>
    /// <param name="newFullPath">Absolute path it should have afterwards.</param>
    /// <returns><see langword="false"/> when either path is a mount point, the
    /// source does not exist, the destination is inside the source's own
    /// subtree, the two sit on different mounts, the mount is read-only, the
    /// two are of different kinds, the destination is a directory that is not
    /// empty, or the driver refuses the move. Renaming a path onto itself
    /// succeeds.</returns>
    public static bool TryRename(string oldFullPath, string newFullPath)
    {
        if (IsMountPoint(oldFullPath) || IsMountPoint(newFullPath))
        {
            return false;
        }

        if (!TryStat(oldFullPath, out VfsStat oldStat))
        {
            return false;
        }

        // Renaming a path onto itself is a no-op, but only once the source is
        // known to exist: taking the shortcut first reported success for a
        // path that resolves to nothing, where rename(2) reports ENOENT.
        if (string.Equals(oldFullPath, newFullPath, StringComparison.Ordinal))
        {
            return true;
        }

        bool oldIsDirectory = oldStat.IsDirectory;
        if (oldIsDirectory && newFullPath.Length > oldFullPath.Length && MountCovers(oldFullPath, newFullPath))
        {
            return false;
        }

        VfsMount? oldMount = FindMount(oldFullPath);
        VfsMount? newMount = FindMount(newFullPath);
        if (newMount is null || !ReferenceEquals(oldMount, newMount) || newMount.IsReadOnly)
        {
            return false;
        }

        SplitParentLeaf(oldFullPath, out string oldParentPath, out string oldLeaf);
        SplitParentLeaf(newFullPath, out string newParentPath, out string newLeaf);

        if (!TryOpenDirectory(oldParentPath, out IVfsDirectoryHandle? oldParent)
            || !TryOpenDirectory(newParentPath, out IVfsDirectoryHandle? newParent))
        {
            return false;
        }

        bool destinationExists = TryStat(newFullPath, out VfsStat newStat);

        // FAT lookups are case-insensitive, so the destination stat can
        // resolve to the SOURCE entry itself (case-only rename). Dropping it
        // would destroy the file — detect the case and hand the pair
        // straight to the driver. Raw driver InodeNumber (first cluster) identifies
        // every non-empty node; the path comparison covers empty files.
        bool sameEntry = destinationExists
            && ((oldStat.InodeNumber != 0 && newStat.InodeNumber == oldStat.InodeNumber)
                || string.Equals(oldFullPath, newFullPath, PathComparison));

        if (destinationExists && !sameEntry)
        {
            bool newIsDirectory = newStat.IsDirectory;
            if (oldIsDirectory != newIsDirectory)
            {
                return false;
            }

            if (newIsDirectory
                && TryOpenDirectory(newFullPath, out IVfsDirectoryHandle? target)
                && target.TryReadDir(out IReadOnlyList<IVfsInode> entries) && entries.Count > 0)
            {
                return false;
            }

            // The FAT driver refuses existing destinations, so move the
            // destination aside first and only discard it once the real
            // rename has succeeded.
            string backupLeaf = $"{newLeaf}{ReplaceBackupSuffix}";
            if (!newParent.TryRename(newLeaf, newParent, backupLeaf))
            {
                return false;
            }

            if (!oldParent.TryRename(oldLeaf, newParent, newLeaf))
            {
                // Best-effort restore; the destination survives the failure.
                newParent.TryRename(backupLeaf, newParent, newLeaf);
                return false;
            }

            DropDisplacedEntry(newParent, newParentPath, backupLeaf, newIsDirectory, newFullPath);
            return true;
        }

        return oldParent.TryRename(oldLeaf, newParent, newLeaf);
    }

    // ---------------- open-handle tracking ----------------

    internal static void RegisterOpenFile(VfsFileHandle handle)
    {
        s_openFileHandles.Add(handle);
    }

    /// <summary>Called from <see cref="VfsFileHandle.Dispose"/> on tracked handles;
    /// executes a deferred unlink once the last handle on the node closes.</summary>
    internal static void OnOpenFileClosed(VfsFileHandle handle)
    {
        s_openFileHandles.Remove(handle);

        string? pending = handle.PendingUnlinkPath;
        if (pending is not null && !AnyOpenHandlePendingOn(pending))
        {
            RemoveEntryDirect(pending);
        }
    }

    /// <summary>When any open handle references the node at <paramref name="fullPath"/>,
    /// marks those handles delete-pending and returns true (the caller
    /// reports success without touching the filesystem yet).</summary>
    private static bool MarkPendingIfOpen(string fullPath)
    {
        IVfsInode? inode = null;
        if (TryResolve(fullPath, out IVfsInode? resolved, out _))
        {
            inode = resolved;
        }

        bool any = false;
        for (int i = 0; i < s_openFileHandles.Count; i++)
        {
            VfsFileHandle handle = s_openFileHandles[i];

            // Empty FAT files are not in the driver's inode cache, so the
            // resolved inode can be a fresh object — the path comparison is
            // the reliable fallback there (OrdinalIgnoreCase for FAT-style
            // case-insensitive namespaces).
            if (string.Equals(handle.OpenedPath, fullPath, PathComparison)
                || (inode is not null && ReferenceEquals(handle.Inode, inode)))
            {
                handle.PendingUnlinkPath = fullPath;
                any = true;
            }
        }

        return any;
    }

    private static bool AnyOpenHandlePendingOn(string fullPath)
    {
        for (int i = 0; i < s_openFileHandles.Count; i++)
        {
            if (string.Equals(s_openFileHandles[i].PendingUnlinkPath, fullPath, PathComparison))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Removes a directory entry without the public-path guards; used for
    /// deferred (delete-pending) removals where all checks already ran.</summary>
    private static void RemoveEntryDirect(string fullPath)
    {
        SplitParentLeaf(fullPath, out string parentPath, out string leaf);
        if (TryOpenDirectory(parentPath, out IVfsDirectoryHandle? parent))
        {
            parent.TryUnlink(leaf);
        }
    }

    /// <summary>Discards the destination entry a successful replacing rename moved
    /// aside; handles still open on it go delete-pending instead.</summary>
    private static void DropDisplacedEntry(
        IVfsDirectoryHandle parent, string parentPath, string backupLeaf, bool isDirectory, string originalFullPath)
    {
        if (isDirectory)
        {
            // Verified empty before the rename; a failure here only leaks a
            // stray entry, the rename itself already succeeded.
            parent.TryRemoveDirectory(backupLeaf);
            return;
        }

        string backupPath = JoinVfsPath(parentPath, backupLeaf);

        IVfsInode? backupInode = null;
        if (parent.TryLookup(backupLeaf, out IVfsNodeHandle? backupNode))
        {
            using (backupNode)
            {
                backupInode = backupNode.Inode;
            }
        }

        bool pending = false;
        for (int i = 0; i < s_openFileHandles.Count; i++)
        {
            VfsFileHandle handle = s_openFileHandles[i];
            if (string.Equals(handle.OpenedPath, originalFullPath, PathComparison)
                || (backupInode is not null && ReferenceEquals(handle.Inode, backupInode)))
            {
                handle.PendingUnlinkPath = backupPath;
                pending = true;
            }
        }

        if (!pending)
        {
            parent.TryUnlink(backupLeaf);
        }
    }

    private static VfsStat VirtualRootStat()
    {
        VfsStat stat = default;
        stat.Mode = VfsMode.Directory
            | VfsMode.OwnerRead | VfsMode.OwnerWrite | VfsMode.OwnerExecute
            | VfsMode.GroupRead | VfsMode.GroupExecute
            | VfsMode.OtherRead | VfsMode.OtherExecute;
        stat.LinkCount = 1;
        return stat;
    }
}
