// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.Storage;
using SchedSpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.System.FileSystem;

/// <summary>
/// Central entry point for registering filesystem drivers and resolving VFS paths.
/// Path-level operations (current directory, create/unlink/rename/remove,
/// virtual root) live in the <c>VfsManager.Paths.cs</c> partial.
/// </summary>
public static partial class VfsManager
{
    private sealed class VfsOpenFile : IVfsOpenFile
    {
        public string Name { get; }

        public IVfsInode Inode { get; }

        public IFileOperations Operations { get; }

        public long Position { get; set; }

        public VfsOpenFile(string name, IVfsInode inode, IFileOperations operations)
        {
            Name = name;
            Inode = inode;
            Operations = operations;
            Position = 0;
        }
    }

    private static readonly Dictionary<string, IVfsFileSystemType> s_registeredTypes = new(StringComparer.OrdinalIgnoreCase);
    // VFS paths are slash-separated on every host, independently of the
    // host BCL's Path.DirectorySeparatorChar.
    private const char DirectorySeparator = '/';
    private static readonly string s_directorySeparatorString = "/";
    internal const StringComparison PathComparison = StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// The mount table. Replaced on every change, never changed in place:
    /// the kit worker, tearing down the node of a USB disk that was pulled
    /// out, detaches its mounts while another thread may be resolving a
    /// path, and that thread keeps walking the whole table it read.
    /// </summary>
    private static VfsMount[] s_mounts = [];

    /// <summary>Serializes the replacement of <see cref="s_mounts"/>.</summary>
    private static SchedSpinLock s_mountLock;

    /// <summary>
    /// All currently active mounts in registration order. The list returned
    /// never changes; read the property again for a newer one. The
    /// <c>/tmp</c> the VFS keeps in RAM is not one of them: it is part of the
    /// root that exists with nothing mounted, and a mount that covers
    /// <c>/tmp</c> hides it.
    /// </summary>
    public static IReadOnlyList<VfsMount> Mounts => s_mounts;

    /// <summary>
    /// Register a filesystem driver by name.
    /// </summary>
    /// <returns><c>true</c> when registration succeeds; <c>false</c> if name is invalid, driver is null, or already registered.</returns>
    public static bool RegisterFileSystem(string name, IVfsFileSystemType fileSystemType)
    {
        return !string.IsNullOrWhiteSpace(name)
               && fileSystemType is not null
               && s_registeredTypes.TryAdd(name, fileSystemType);
    }

    /// <summary>
    /// Resolves a registered driver by name. Guards the key the way
    /// <see cref="RegisterFileSystem"/> does, because the backing dictionary
    /// throws on a null key and no member here may throw for a name that
    /// simply names no driver.
    /// </summary>
    private static bool TryGetFileSystem(string name, [NotNullWhen(true)] out IVfsFileSystemType? fileSystemType)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            fileSystemType = null;
            return false;
        }

        return s_registeredTypes.TryGetValue(name, out fileSystemType);
    }

    /// <summary>
    /// Mount a registered filesystem driver at a mount point.
    /// </summary>
    /// <param name="name">Registered filesystem name.</param>
    /// <param name="source">Driver-specific backing store identifier.</param>
    /// <param name="flags">Mount flags.</param>
    /// <param name="mountPoint">Mount point (normalized to leading /, no trailing /).</param>
    /// <param name="mount">Resulting mount data.</param>
    /// <returns><c>true</c> on success, <c>false</c> if driver is missing or mount fails.</returns>
    public static bool TryMount(string name, ReadOnlySpan<char> source, MountFlags flags, string mountPoint, [NotNullWhen(true)] out VfsMount? mount)
    {
        return TryMount(name, source, flags, mountPoint, null, out mount);
    }

    /// <summary>
    /// Mount a registered filesystem driver on <paramref name="partition"/>.
    /// </summary>
    /// <param name="name">Registered filesystem name.</param>
    /// <param name="partition">The partition to mount, from <see cref="StorageManager.Partitions"/>.</param>
    /// <param name="flags">Mount flags.</param>
    /// <param name="mountPoint">Mount point (normalized to leading /, no trailing /).</param>
    /// <param name="mount">Resulting mount data.</param>
    /// <returns><c>true</c> on success, <c>false</c> if the driver is missing, the partition is not registered, its disk is pulled out before the mount is made, or the mount fails.</returns>
    /// <remarks>
    /// The driver still receives the index as its source string:
    /// <see cref="IVfsFileSystemType.TryMount"/> takes a driver-specific source
    /// string rather than a <see cref="Partition"/>, so the same contract also
    /// serves an empty source (the driver's injected device) and other
    /// non-partition sources. Resolving it here rather than at the call site is
    /// what closes the window in which a rescan renumbers the list.
    /// </remarks>
    public static bool TryMount(string name, Partition partition, MountFlags flags, string mountPoint, [NotNullWhen(true)] out VfsMount? mount)
    {
        mount = null;

        int index = IndexOfPartition(partition);
        if (index < 0)
        {
            return false;
        }

        return TryMount(name, index.ToString(), flags, mountPoint, partition, out mount);
    }

    private static bool TryMount(string name, ReadOnlySpan<char> source, MountFlags flags, string mountPoint, Partition? partition, [NotNullWhen(true)] out VfsMount? mount)
    {
        mount = null;

        if (!TryGetFileSystem(name, out IVfsFileSystemType? fileSystemType))
        {
            return false;
        }

        string normalizedMountPoint = NormalizeMountPoint(mountPoint);
        // Reject known duplicates before opening the driver. Check again under
        // the mount-table lock before publication to cover concurrent mounts.
        if (FindExactMount(s_mounts, normalizedMountPoint) is not null)
        {
            return false;
        }

        if (!fileSystemType.TryMount(source, flags, out IVfsSuperblock? superblock))
        {
            return false;
        }

        // A volume the driver cannot write is read-only whatever the caller
        // asked for, so the mount records what it will enforce.
        MountFlags effectiveFlags = superblock.IsReadOnly ? flags | MountFlags.ReadOnly : flags;
        VfsMount made = new(name, source.ToString(), normalizedMountPoint, fileSystemType, superblock, partition, effectiveFlags);
        bool added;
        s_mountLock.Acquire();
        try
        {
            // The disk may have been pulled out while the driver read it.
            // Asked under the lock DetachMounts takes, and the storage
            // manager marks a disk as leaving before it detaches its
            // mounts: either this mount is in the table for that detach to
            // find, or the mark is already set here.
            added = FindExactMount(s_mounts, normalizedMountPoint) is null &&
                (partition is null || StorageManager.AcceptsMounts(partition.Host));
            if (added)
            {
                s_mounts = [.. s_mounts, made];
            }
        }
        finally
        {
            s_mountLock.Release();
        }

        if (!added)
        {
            // Do not flush a rejected, unpublished superblock: a different
            // mount may now own the volume, or the device may have gone.
            return false;
        }

        mount = made;
        return true;
    }

    /// <summary>
    /// The position of <paramref name="partition"/> in
    /// <see cref="StorageManager.Partitions"/>, or -1 when it is not
    /// registered. That position is the source string the drivers parse.
    /// </summary>
    private static int IndexOfPartition(Partition partition)
    {
        IReadOnlyList<Partition> partitions = StorageManager.Partitions;
        for (int i = 0; i < partitions.Count; i++)
        {
            if (ReferenceEquals(partitions[i], partition))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Format the backing store for a registered driver. The driver decides
    /// what <paramref name="source"/> means (partition index, injected device,
    /// etc.) and casts <paramref name="options"/> to its own option type.
    /// </summary>
    /// <param name="name">Registered filesystem name.</param>
    /// <param name="source">Driver-specific backing-store identifier.</param>
    /// <param name="options">Driver-specific format options, or null for its defaults.</param>
    /// <returns><see langword="false"/> when no driver is registered under
    /// <paramref name="name"/>, when that driver already has
    /// <paramref name="source"/> mounted, or when the driver itself refuses
    /// the format.</returns>
    public static bool TryFormat(string name, ReadOnlySpan<char> source, IVfsFormatOptions? options)
    {
        if (!TryGetFileSystem(name, out IVfsFileSystemType? fileSystemType))
        {
            return false;
        }
        if (IsSourceMounted(name, source))
        {
            return false;
        }
        return fileSystemType.TryFormat(source, options);
    }

    /// <summary>
    /// Format <paramref name="partition"/> with a registered driver. Refused
    /// while the partition is mounted.
    /// </summary>
    /// <param name="name">Registered filesystem name.</param>
    /// <param name="partition">The partition to format, from <see cref="StorageManager.Partitions"/>.</param>
    /// <param name="options">Driver-specific format options, or null for its defaults.</param>
    /// <returns><c>true</c> on success, <c>false</c> if the driver is missing, the partition is not registered or mounted, or the format fails.</returns>
    public static bool TryFormat(string name, Partition partition, IVfsFormatOptions? options)
    {
        // By the partition itself too: a disk unplugged or rescanned since
        // the mount renumbers the partitions, so the index the mount recorded
        // may no longer be this one's.
        if (IsPartitionMounted(partition))
        {
            return false;
        }

        int index = IndexOfPartition(partition);
        return index >= 0 && TryFormat(name, index.ToString(), options);
    }

    /// <summary>
    /// Wipe the filesystem signature on the backing store for a registered
    /// driver so it no longer mounts.
    /// </summary>
    /// <returns><see langword="false"/> when no driver is registered under
    /// <paramref name="name"/>, when that driver already has
    /// <paramref name="source"/> mounted, or when the driver itself refuses
    /// to wipe the signature.</returns>
    public static bool TryDestroy(string name, ReadOnlySpan<char> source)
    {
        if (!TryGetFileSystem(name, out IVfsFileSystemType? fileSystemType))
        {
            return false;
        }
        if (IsSourceMounted(name, source))
        {
            return false;
        }
        return fileSystemType.TryDestroy(source);
    }

    /// <summary>
    /// Unmount the filesystem at <paramref name="mountPoint"/>: removes the
    /// mount from the table, then drops the superblock (which flushes per
    /// the driver's Drop semantics).
    /// </summary>
    /// <returns><see langword="false"/> when no mount sits at
    /// <paramref name="mountPoint"/> once it is normalized. A driver whose
    /// Drop fails does not report it here, and an exception its flush
    /// throws reaches the caller with the mount already removed.</returns>
    public static bool TryUnmount(string mountPoint)
    {
        string normalizedMountPoint = NormalizeMountPoint(mountPoint);
        VfsMount? removed = null;
        s_mountLock.Acquire();
        try
        {
            List<VfsMount> kept = new(s_mounts.Length);
            foreach (VfsMount current in s_mounts)
            {
                if (removed is null && string.Equals(current.MountPoint, normalizedMountPoint, PathComparison))
                {
                    removed = current;
                }
                else
                {
                    kept.Add(current);
                }
            }

            if (removed is not null)
            {
                s_mounts = [.. kept];
            }
        }
        finally
        {
            s_mountLock.Release();
        }

        // Outside the lock: the flush writes to the disk.
        removed?.Superblock.SuperOperations.Drop(removed.Superblock);
        return removed is not null;
    }

    /// <summary>
    /// Detaches every mount whose partition lives on <paramref name="host"/>,
    /// a disk that is gone. The mounts leave the table without their driver
    /// being asked to flush, since the disk takes no more writes; files still
    /// open on them fail their next I/O. The storage manager calls it while
    /// the disk is still in its lists and already marked as leaving, so a
    /// mount on that disk is refused from here on.
    /// </summary>
    /// <param name="host">The disk that is gone.</param>
    internal static void DetachMounts(IBlockDevice host)
    {
        List<VfsMount> detached = [];
        s_mountLock.Acquire();
        try
        {
            List<VfsMount> kept = new(s_mounts.Length);
            foreach (VfsMount current in s_mounts)
            {
                if (current.Partition is not null && ReferenceEquals(current.Partition.Host, host))
                {
                    detached.Add(current);
                }
                else
                {
                    kept.Add(current);
                }
            }

            s_mounts = [.. kept];
        }
        finally
        {
            s_mountLock.Release();
        }

        foreach (VfsMount mount in detached)
        {
            Serial.WriteString("[VFS] ");
            Serial.WriteString(mount.MountPoint);
            Serial.WriteString(" detached: its disk is gone\n");
        }
    }

    /// <summary>True when a live mount was made on <paramref name="partition"/> itself.</summary>
    private static bool IsPartitionMounted(Partition partition)
    {
        foreach (VfsMount current in s_mounts)
        {
            if (ReferenceEquals(current.Partition, partition))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when a live mount matches the driver name and source:
    /// formatting or destroying it would rewrite the volume underneath a
    /// superblock that still holds the old geometry and caches.
    /// </summary>
    private static bool IsSourceMounted(string name, ReadOnlySpan<char> source)
    {
        VfsMount[] mounts = s_mounts;
        for (int i = 0; i < mounts.Length; i++)
        {
            VfsMount current = mounts[i];
            if (string.Equals(current.Name, name, PathComparison)
                && source.SequenceEqual(current.Source))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Retrieve a mount by its mount point.
    /// </summary>
    /// <returns><see langword="false"/> when no mount sits at
    /// <paramref name="mountPoint"/> once it is normalized.</returns>
    public static bool TryGetMount(string mountPoint, [NotNullWhen(true)] out VfsMount? mount)
    {
        string normalizedMountPoint = NormalizeMountPoint(mountPoint);
        mount = FindExactMount(s_mounts, normalizedMountPoint);
        return mount is not null;
    }

    // One identity comparison for lookup, publication and mount-point guards.
    // Accept a captured table; callers that mutate it hold s_mountLock.
    internal static VfsMount? FindExactMount(IReadOnlyList<VfsMount> mounts, string normalizedMountPoint)
    {
        for (int i = 0; i < mounts.Count; i++)
        {
            VfsMount current = mounts[i];
            if (string.Equals(current.MountPoint, normalizedMountPoint, PathComparison))
            {
                return current;
            }
        }

        return null;
    }

    /// <summary>
    /// Read the filesystem-level statistics of the mount at
    /// <paramref name="mountPoint"/>: total, free and available blocks, the
    /// block size they are counted in, and the inode counts when the driver
    /// tracks them. Multiply <see cref="VfsStatFs.AvailableBlocks"/> by
    /// <see cref="VfsStatFs.BlockSize"/> for the free space a kernel can use.
    /// </summary>
    /// <param name="mountPoint">The mount point to query.</param>
    /// <param name="stats">The statistics when the call succeeds.</param>
    /// <returns><see langword="true"/> when the mount exists and its driver produced the statistics.</returns>
    public static bool TryStatFs(string mountPoint, out VfsStatFs stats)
    {
        if (!TryGetMount(mountPoint, out VfsMount? mount))
        {
            stats = default;
            return false;
        }

        return mount.Superblock.SuperOperations.StatFs(mount.Superblock, out stats);
    }

    /// <summary>
    /// Open a file at the given path and return a managed handle wrapper.
    /// </summary>
    /// <returns><see langword="false"/> when <paramref name="path"/> does not
    /// resolve, or resolves to an inode whose driver offers no file
    /// operations, which is what a directory looks like from here.</returns>
    public static bool TryOpenFile(string path, [NotNullWhen(true)] out IVfsFileHandle? file)
    {
        file = null;

        if (!TryResolve(path, out IVfsInode? inode, out string? leafName))
        {
            return false;
        }

        IFileOperations? fileOperations = inode.FileOperations;
        if (fileOperations is null)
        {
            return false;
        }

        IVfsOpenFile openFile = new VfsOpenFile(leafName, inode, fileOperations);
        VfsFileHandle handle = new(leafName, inode, openFile)
        {
            OpenedPath = path,
            Tracked = true,
        };
        RegisterOpenFile(handle);
        file = handle;
        return true;
    }

    /// <summary>
    /// Open a directory at the given path and return a managed handle wrapper.
    /// Fails when the path names something other than a directory.
    /// </summary>
    /// <returns><see langword="false"/> when <paramref name="path"/> does not
    /// resolve, when its attributes cannot be read, or when it names something
    /// other than a directory.</returns>
    public static bool TryOpenDirectory(string path, [NotNullWhen(true)] out IVfsDirectoryHandle? directory)
    {
        directory = null;

        if (!TryResolve(path, out IVfsInode? inode, out string? leafName))
        {
            return false;
        }

        // A regular file resolves just as well as a directory. Without the type
        // check the caller gets a directory handle whose every operation then
        // fails inside the driver with a misleading error.
        if (!inode.InodeOperations.GetAttr(inode, out VfsStat stat) || !stat.IsDirectory)
        {
            return false;
        }

        directory = new VfsDirectoryHandle(leafName, inode);
        return true;
    }

    /// <summary>
    /// Wrap an inode into a file or directory handle based on metadata and available operations.
    /// </summary>
    internal static IVfsNodeHandle? WrapNode(string name, IVfsInode inode)
    {
        if (inode.InodeOperations.GetAttr(inode, out VfsStat stat) && stat.IsDirectory)
        {
            return new VfsDirectoryHandle(name, inode);
        }

        IFileOperations? fileOperations = inode.FileOperations;
        if (fileOperations is not null)
        {
            IVfsOpenFile openFile = new VfsOpenFile(name, inode, fileOperations);
            return new VfsFileHandle(name, inode, openFile);
        }

        return null;
    }

    /// <summary>
    /// Opens any node, file or directory, as a handle. For callers that need
    /// the inode and must not care about its type.
    /// </summary>
    internal static bool TryOpenNode(string path, [NotNullWhen(true)] out IVfsNodeHandle? node)
    {
        node = null;

        if (!TryResolve(path, out IVfsInode? inode, out string? leafName))
        {
            return false;
        }

        node = WrapNode(leafName, inode);
        return node is not null;
    }

    private static bool TryResolve(string path, [NotNullWhen(true)] out IVfsInode? inode, [NotNullWhen(true)] out string? leafName)
    {
        inode = null;
        leafName = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        const int MaxSymlinkDepth = 8;
        string currentPath = path;
        int symlinkDepth = 0;

        while (true)
        {
            VfsMount? mount = FindMount(currentPath);
            if (mount is null)
            {
                return false;
            }

            string relativePath = TrimMountPrefix(mount.MountPoint, currentPath);
            IVfsInode current = mount.Superblock.Root;

            leafName = mount.MountPoint;
            if (relativePath.Length == 0)
            {
                inode = current;
                return true;
            }

            string[] parts = relativePath.Split(DirectorySeparator, StringSplitOptions.RemoveEmptyEntries);
            bool restarted = false;

            for (int i = 0; i < parts.Length; i++)
            {
                string segment = parts[i];
                if (segment.Length == 0 || segment == ".")
                {
                    continue;
                }

                if (segment == "..")
                {
                    return false;
                }

                IInodeOperations operations = current.InodeOperations;
                if (!operations.Lookup(current, segment, out IVfsInode? child))
                {
                    return false;
                }

                if (IsSymbolicLink(child))
                {
                    if (!child.InodeOperations.TryReadLink(child, out string? target) || target is null)
                    {
                        return false;
                    }

                    if (symlinkDepth >= MaxSymlinkDepth)
                    {
                        return false;
                    }

                    symlinkDepth++;

                    string remaining = i + 1 < parts.Length
                        ? string.Join(s_directorySeparatorString, parts, i + 1, parts.Length - (i + 1))
                        : string.Empty;

                    string parentPath = BuildParentPath(mount.MountPoint, parts, i);
                    string newTarget = target.Length > 0 && target[0] == DirectorySeparator
                        ? target
                        : parentPath.Length == 1
                            ? $"{s_directorySeparatorString}{target}"
                            : $"{parentPath}{s_directorySeparatorString}{target}";

                    if (!string.IsNullOrEmpty(remaining))
                    {
                        newTarget = $"{newTarget.TrimEnd(DirectorySeparator)}{s_directorySeparatorString}{remaining}";
                    }

                    currentPath = newTarget;
                    restarted = true;
                    break;
                }

                current = child;
                leafName = segment;
            }

            if (restarted)
            {
                continue;
            }

            inode = current;
            return true;
        }
    }

    private static string BuildParentPath(string mountPoint, string[] parts, int index)
    {
        if (index == 0)
        {
            return mountPoint;
        }

        string parent = mountPoint;
        for (int i = 0; i < index; i++)
        {
            string segment = parts[i];
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            parent = parent == s_directorySeparatorString
                ? $"{s_directorySeparatorString}{segment}"
                : $"{parent}{s_directorySeparatorString}{segment}";
        }

        return parent;
    }

    private static bool IsSymbolicLink(IVfsInode inode)
    {
        return inode.InodeOperations.GetAttr(inode, out VfsStat stat) && stat.IsSymbolicLink;
    }

    /// <summary>
    /// True when <paramref name="mountPoint"/> (normalized: leading /, no
    /// trailing /) covers <paramref name="path"/> on a path-segment boundary:
    /// "/mnt" covers "/mnt" and "/mnt/x" but not "/mntx".
    /// </summary>
    internal static bool MountCovers(string mountPoint, string path)
    {
        if (mountPoint == s_directorySeparatorString)
        {
            return true;
        }

        if (!path.StartsWith(mountPoint, PathComparison))
        {
            return false;
        }

        return path.Length == mountPoint.Length || path[mountPoint.Length] == DirectorySeparator;
    }

    /// <summary>
    /// True when the mount covering <paramref name="fullPath"/> is read-only
    /// (<see cref="VfsMount.IsReadOnly"/>). A path no mount covers is not:
    /// the virtual root has its own refusal.
    /// </summary>
    /// <param name="fullPath">The absolute path to check.</param>
    internal static bool IsReadOnlyPath(string fullPath)
    {
        return FindMount(fullPath) is { IsReadOnly: true };
    }

    /// <summary>
    /// The mount a path falls under: the longest one that covers it, or the
    /// RAM filesystem of <see cref="TemporaryDirectory"/> when none does and
    /// the path is in there.
    /// </summary>
    /// <param name="path">The absolute path to look up.</param>
    /// <returns>The mount, or null for a path nothing covers.</returns>
    internal static VfsMount? FindMount(string path) => FindMount(s_mounts, path);

    // Longest-prefix selection against a mount-table snapshot, also exercised by host tests.
    internal static VfsMount? FindMount(IReadOnlyList<VfsMount> mounts, string path)
    {
        VfsMount? bestMatch = null;
        for (int i = 0; i < mounts.Count; i++)
        {
            VfsMount candidate = mounts[i];
            if (!MountCovers(candidate.MountPoint, path))
            {
                continue;
            }

            if (bestMatch is null || candidate.MountPoint.Length > bestMatch.MountPoint.Length)
            {
                bestMatch = candidate;
            }
        }

        return bestMatch ?? (MountCovers(TemporaryDirectory, path) ? TemporaryStorage.s_mount : null);
    }

    internal static string NormalizeMountPoint(string mountPoint)
    {
        if (string.IsNullOrWhiteSpace(mountPoint))
        {
            return s_directorySeparatorString;
        }

        string normalized = mountPoint;
        if (!normalized.StartsWith(s_directorySeparatorString, StringComparison.Ordinal))
        {
            normalized = s_directorySeparatorString + normalized;
        }

        if (normalized.Length > 1 && normalized.EndsWith(s_directorySeparatorString, StringComparison.Ordinal))
        {
            normalized = normalized.TrimEnd(DirectorySeparator);
        }

        return normalized.Length == 0 ? s_directorySeparatorString : normalized;
    }

    internal static string TrimMountPrefix(string mountPoint, string path)
    {
        if (mountPoint == s_directorySeparatorString)
        {
            return path.TrimStart(DirectorySeparator);
        }

        string trimmed = MountCovers(mountPoint, path)
            ? path.Substring(mountPoint.Length)
            : path;

        return trimmed.TrimStart(DirectorySeparator);
    }
}
