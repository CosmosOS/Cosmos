// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using PalError = global::Interop.Error;
using PalSys = global::Interop.Sys;

namespace Cosmos.Kernel.Plugs.System.IO;

/// <summary>
/// Backing tables for the <c>Interop.Sys</c> file-I/O plugs: adapts the BCL's
/// PAL contract (integer descriptors, <c>DirectoryEntry</c> streams, PAL error
/// codes) onto <see cref="VfsManager"/>. Only PAL-shaped adaptation lives
/// here — filesystem semantics (delete-pending unlink, replacing rename, the
/// current directory, the virtual root) are <see cref="VfsManager"/>'s.
/// </summary>
/// <remarks>
/// Descriptors are small non-negative integers because
/// <c>SafeFileHandle.IsInvalid</c> rejects anything outside [0, int.MaxValue].
/// Descriptors 0-2 are reserved for the stdio convention (the console is
/// plugged at the ConsolePal level and never allocates them). Like
/// <see cref="VfsManager"/> itself, this layer assumes single-threaded use and
/// takes no locks. Paths are the VFS's own unix-style absolute paths; the BCL
/// pre-collapses <c>.</c>/<c>..</c> segments before calling down.
/// </remarks>
internal static unsafe class FileDescriptorTable
{
    private const int MaxOpenFiles = 64;
    private const int FirstFileDescriptor = 3;
    private const int MaxDirectoryStreams = 32;

    /// <summary>Longest VFS name (255 UTF-16 chars) at worst 3 UTF-8 bytes each, plus the NUL.</summary>
    private const int DirectoryNameBufferBytes = (3 * 255) + 1;

    private const int CopyChunkBytes = 32 * 1024;

    /// <summary>Names tried for a temporary file before giving up with EEXIST.</summary>
    private const int MaxTemporaryNameAttempts = 100;

    /// <summary>S_IRUSR | S_IWUSR, the mode mkstemps creates its file with.</summary>
    private const int TemporaryFileMode = 0x180;

    /// <summary>Access-mode bits inside <see cref="PalSys.OpenFlags"/> (O_RDONLY/O_WRONLY/O_RDWR).</summary>
    private const PalSys.OpenFlags AccessModeMask = (PalSys.OpenFlags)0xF;

    internal sealed class OpenFileState
    {
        public OpenFileState(IVfsFileHandle handle, string path, bool readable, bool writable)
        {
            Handle = handle;
            Path = path;
            Readable = readable;
            Writable = writable;
            _referenceCount = 1; // Start with a reference count of 1 for the initial open.
        }

        public IVfsFileHandle Handle { get; }
        public string Path { get; }
        public bool Readable { get; }
        public bool Writable { get; }
        private int _referenceCount;


        /// <summary>
        /// Tries to increment the reference count of this open file.
        /// </summary>
        /// <remarks>This method is used to ensure that the file is not closed while it is still being used by other parts of the system.</remarks>
        /// <returns>True if the reference count was incremented, false if the reference count is already zero.</returns>
        internal bool TryAddRef()
        {
            int current = Volatile.Read(ref _referenceCount);

            // If current is zero, it means the file is already closed and we cannot add a reference.
            while (current > 0 && current < int.MaxValue)
            {
                int previous = Interlocked.CompareExchange(ref _referenceCount, current + 1, current);
                if (previous == current)
                {
                    return true;
                }
                current = previous;
            }
            return false;
        }

        /// <summary>
        /// Decrements the reference count of this open file and disposes the handle if the count reaches zero.
        /// </summary>
        internal void Release()
        {
            int remaining = Interlocked.Decrement(ref _referenceCount);

            if (remaining == 0)
            {
                Handle.Dispose();
            }
        }
    }

    private sealed class DirectoryStreamState
    {
        public DirectoryStreamState(string[] names, PalSys.NodeType[] types, byte* nameBuffer)
        {
            Names = names;
            Types = types;
            NameBuffer = nameBuffer;
            Index = 0;
        }

        public string[] Names { get; }

        /// <summary>The d_type of each entry: a symbolic link is reported as one, so
        /// the BCL stats its target to learn whether it lists as a directory.</summary>
        public PalSys.NodeType[] Types { get; }
        public byte* NameBuffer { get; }
        public int Index { get; set; }
    }

    private static readonly OpenFileState?[] s_openFiles = new OpenFileState?[MaxOpenFiles];
    private static readonly DirectoryStreamState?[] s_directoryStreams = new DirectoryStreamState?[MaxDirectoryStreams];

    internal static string CurrentDirectory => VfsManager.CurrentDirectory;

    // ---------------- descriptor operations ----------------

    internal static PalError Open(string path, PalSys.OpenFlags flags, int mode, out int fd)
    {
        fd = -1;

        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.ENOENT;
        }

        PalSys.OpenFlags access = flags & AccessModeMask;
        bool writable = access == PalSys.OpenFlags.O_WRONLY || access == PalSys.OpenFlags.O_RDWR;
        bool readable = access == PalSys.OpenFlags.O_RDONLY || access == PalSys.OpenFlags.O_RDWR;
        bool readOnlyMount = VfsManager.IsReadOnlyPath(fullPath);

        IVfsFileHandle? handle;
        if (VfsManager.TryStat(fullPath, out VfsStat stat))
        {
            // POSIX order: O_CREAT|O_EXCL reports EEXIST for ANY existing
            // name, directories included — File.Copy relies on EEXIST (not
            // EISDIR→EACCES) to produce its "is a directory" IOException.
            if ((flags & PalSys.OpenFlags.O_CREAT) != 0 && (flags & PalSys.OpenFlags.O_EXCL) != 0)
            {
                return PalError.EEXIST;
            }

            if (stat.IsDirectory)
            {
                // SafeFileHandle.Open remaps EISDIR to EACCES, which is the
                // BCL's documented behavior for opening a directory path.
                return PalError.EISDIR;
            }

            // open(2) order: a write-mode open on a read-only mount is EROFS
            // before the file is touched, so FileMode.Open with FileAccess.Write
            // and FileMode.Truncate fail the way they do on a mounted CD.
            if (readOnlyMount && (writable || (flags & PalSys.OpenFlags.O_TRUNC) != 0))
            {
                return PalError.EROFS;
            }

            if (!VfsManager.TryOpenFile(fullPath, out handle))
            {
                return PalError.EIO;
            }

            if ((flags & PalSys.OpenFlags.O_TRUNC) != 0 && writable && stat.Size > 0
                && !SetSize(handle.Inode, 0))
            {
                handle.Dispose();
                return PalError.EIO;
            }
        }
        else
        {
            if ((flags & PalSys.OpenFlags.O_CREAT) == 0)
            {
                return PalError.ENOENT;
            }

            if (readOnlyMount)
            {
                return PalError.EROFS;
            }

            PalError createError = CreateRegularFile(fullPath, mode);
            if (createError != PalError.SUCCESS)
            {
                return createError;
            }

            if (!VfsManager.TryOpenFile(fullPath, out handle))
            {
                return PalError.EIO;
            }
        }

        int slot = FindFreeSlot(s_openFiles);
        if (slot < 0)
        {
            handle.Dispose();
            return PalError.EMFILE;
        }

        s_openFiles[slot] = new OpenFileState(handle, fullPath, readable, writable);
        fd = slot + FirstFileDescriptor;
        return PalError.SUCCESS;
    }

    /// <summary>mkstemps: writes letters and digits over the <c>XXXXXX</c> that stands
    /// before the template's suffix until the path names nothing, then creates that
    /// file, open for reading and writing.</summary>
    internal static PalError CreateTemporaryFile(byte* template, int suffixLength, out int fd)
    {
        fd = -1;

        ReadOnlySpan<byte> placeholder = "XXXXXX"u8;
        ReadOnlySpan<byte> path = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(template);
        int start = path.Length - suffixLength - placeholder.Length;
        if (suffixLength < 0 || start < 0 || !path.Slice(start, placeholder.Length).SequenceEqual(placeholder))
        {
            return PalError.EINVAL;
        }

        Span<byte> unique = new(template + start, placeholder.Length);
        PalError error = PalError.EEXIST;
        for (int attempt = 0; attempt < MaxTemporaryNameAttempts && error == PalError.EEXIST; attempt++)
        {
            Random.Shared.GetItems("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789"u8, unique);
            error = Open(Encoding.UTF8.GetString(path), PalSys.OpenFlags.O_RDWR | PalSys.OpenFlags.O_CREAT | PalSys.OpenFlags.O_EXCL, TemporaryFileMode, out fd);
        }

        return error;
    }

    internal static PalError Close(int fd)
    {
        if (fd >= 0 && fd < FirstFileDescriptor)
        {
            // stdio descriptors are not table-backed; closing them is a no-op.
            return PalError.SUCCESS;
        }

        OpenFileState? file = GetOpenFile(fd);
        if (file is null)
        {
            return PalError.EBADF;
        }

        file.Release();
        s_openFiles[fd - FirstFileDescriptor] = null;
        return PalError.SUCCESS;
    }

    internal static PalError Read(int fd, byte* buffer, int count, out int bytesRead)
    {
        bytesRead = 0;

        OpenFileState? file = GetOpenFile(fd);
        if (file is null || !file.Readable)
        {
            return PalError.EBADF;
        }

        if (count < 0)
        {
            return PalError.EINVAL;
        }

        bytesRead = (int)file.Handle.Read(new Span<byte>(buffer, count));
        return PalError.SUCCESS;
    }

    internal static PalError Write(int fd, byte* buffer, int count, out int bytesWritten)
    {
        bytesWritten = 0;

        OpenFileState? file = GetOpenFile(fd);
        if (file is null || !file.Writable)
        {
            return PalError.EBADF;
        }

        if (count < 0)
        {
            return PalError.EINVAL;
        }

        ReadOnlySpan<byte> source = new(buffer, count);
        int total = 0;
        while (total < count)
        {
            long written = file.Handle.Write(source.Slice(total));
            if (written <= 0)
            {
                break;
            }

            total += (int)written;
        }

        bytesWritten = total;
        if (total == 0 && count > 0)
        {
            // The FAT driver reports failure as a zero-length write; the two
            // causes it cannot distinguish for us are the 4 GiB size cap and
            // cluster exhaustion.
            return file.Handle.Position + count > uint.MaxValue ? PalError.EFBIG : PalError.ENOSPC;
        }

        return PalError.SUCCESS;
    }

    internal static PalError PRead(int fd, byte* buffer, int count, long offset, out int bytesRead)
    {
        bytesRead = 0;

        OpenFileState? file = GetOpenFile(fd);
        if (file is null || !file.Readable)
        {
            return PalError.EBADF;
        }

        long saved = file.Handle.Position;
        if (!file.Handle.TrySeek(offset, SeekWhence.Set))
        {
            return PalError.EINVAL;
        }

        PalError error = Read(fd, buffer, count, out bytesRead);
        file.Handle.TrySeek(saved, SeekWhence.Set);
        return error;
    }

    internal static PalError PWrite(int fd, byte* buffer, int count, long offset, out int bytesWritten)
    {
        bytesWritten = 0;

        OpenFileState? file = GetOpenFile(fd);
        if (file is null || !file.Writable)
        {
            return PalError.EBADF;
        }

        long saved = file.Handle.Position;
        if (!file.Handle.TrySeek(offset, SeekWhence.Set))
        {
            return PalError.EINVAL;
        }

        PalError error = Write(fd, buffer, count, out bytesWritten);
        file.Handle.TrySeek(saved, SeekWhence.Set);
        return error;
    }

    /// <summary>preadv: <see cref="PRead"/> into each vector in turn, stopping at
    /// the first short read (end of file). An error after some bytes were read
    /// reports those bytes, as POSIX does.</summary>
    internal static PalError PReadV(int fd, PalSys.IOVector* vectors, int vectorCount, long offset, out long bytesRead)
    {
        bytesRead = 0;

        if (vectorCount < 0 || (vectorCount > 0 && vectors == null))
        {
            return PalError.EINVAL;
        }

        for (int i = 0; i < vectorCount; i++)
        {
            ulong length = (ulong)vectors[i].Count;
            if (length > int.MaxValue)
            {
                return bytesRead > 0 ? PalError.SUCCESS : PalError.EINVAL;
            }

            PalError error = PRead(fd, vectors[i].Base, (int)length, offset + bytesRead, out int read);
            if (error != PalError.SUCCESS)
            {
                return bytesRead > 0 ? PalError.SUCCESS : error;
            }

            bytesRead += read;
            if ((ulong)read < length)
            {
                break;
            }
        }

        return PalError.SUCCESS;
    }

    /// <summary>readv: <see cref="Read"/> into each vector in turn, stopping at
    /// the first short read (end of file). An error after some bytes were read
    /// reports those bytes, as POSIX does.</summary>
    internal static PalError ReadV(int fd, PalSys.IOVector* vectors, int vectorCount, out long bytesRead)
    {
        bytesRead = 0;

        if (vectorCount < 0 || (vectorCount > 0 && vectors == null))
        {
            return PalError.EINVAL;
        }

        for (int i = 0; i < vectorCount; i++)
        {
            ulong length = (ulong)vectors[i].Count;
            if (length > int.MaxValue)
            {
                return bytesRead > 0 ? PalError.SUCCESS : PalError.EINVAL;
            }

            PalError error = Read(fd, vectors[i].Base, (int)length, out int read);
            if (error != PalError.SUCCESS)
            {
                return bytesRead > 0 ? PalError.SUCCESS : error;
            }

            bytesRead += read;
            if ((ulong)read < length)
            {
                break;
            }
        }

        return PalError.SUCCESS;
    }

    /// <summary>pwritev: <see cref="PWrite"/> from each vector in turn, stopping at
    /// the first short write. An error after some bytes were written reports
    /// those bytes, as POSIX does.</summary>
    internal static PalError PWriteV(int fd, PalSys.IOVector* vectors, int vectorCount, long offset, out long bytesWritten)
    {
        bytesWritten = 0;

        if (vectorCount < 0 || (vectorCount > 0 && vectors == null))
        {
            return PalError.EINVAL;
        }

        for (int i = 0; i < vectorCount; i++)
        {
            ulong length = (ulong)vectors[i].Count;
            if (length > int.MaxValue)
            {
                return bytesWritten > 0 ? PalError.SUCCESS : PalError.EINVAL;
            }

            PalError error = PWrite(fd, vectors[i].Base, (int)length, offset + bytesWritten, out int written);
            if (error != PalError.SUCCESS)
            {
                return bytesWritten > 0 ? PalError.SUCCESS : error;
            }

            bytesWritten += written;
            if ((ulong)written < length)
            {
                break;
            }
        }

        return PalError.SUCCESS;
    }

    /// <summary>writev: <see cref="Write"/> from each vector in turn, stopping at
    /// the first short write. An error after some bytes were written reports
    /// those bytes, as POSIX does.</summary>
    internal static PalError WriteV(int fd, PalSys.IOVector* vectors, int vectorCount, out long bytesWritten)
    {
        bytesWritten = 0;

        if (vectorCount < 0 || (vectorCount > 0 && vectors == null))
        {
            return PalError.EINVAL;
        }

        for (int i = 0; i < vectorCount; i++)
        {
            ulong length = (ulong)vectors[i].Count;
            if (length > int.MaxValue)
            {
                return bytesWritten > 0 ? PalError.SUCCESS : PalError.EINVAL;
            }

            PalError error = Write(fd, vectors[i].Base, (int)length, out int written);
            if (error != PalError.SUCCESS)
            {
                return bytesWritten > 0 ? PalError.SUCCESS : error;
            }

            bytesWritten += written;
            if ((ulong)written < length)
            {
                break;
            }
        }

        return PalError.SUCCESS;
    }

    internal static PalError Seek(int fd, long offset, int whence, out long newPosition)
    {
        newPosition = -1;

        OpenFileState? file = GetOpenFile(fd);
        if (file is null)
        {
            return PalError.EBADF;
        }

        if (whence < (int)SeekWhence.Set || whence > (int)SeekWhence.End)
        {
            return PalError.EINVAL;
        }

        if (!file.Handle.TrySeek(offset, (SeekWhence)whence))
        {
            return PalError.EINVAL;
        }

        newPosition = file.Handle.Position;
        return PalError.SUCCESS;
    }

    internal static PalError StatDescriptor(int fd, out PalSys.FileStatus status)
    {
        status = default;

        OpenFileState? file = GetOpenFile(fd);
        if (file is null)
        {
            return PalError.EBADF;
        }

        if (!file.Handle.TryStat(out VfsStat stat))
        {
            return PalError.EIO;
        }

        FillStatus(file.Path, in stat, out status);
        return PalError.SUCCESS;
    }

    internal static PalError Fsync(int fd)
    {
        OpenFileState? file = GetOpenFile(fd);
        if (file is null)
        {
            return PalError.EBADF;
        }

        return file.Handle.TryFlush() ? PalError.SUCCESS : PalError.EIO;
    }

    internal static PalError Truncate(int fd, long length)
    {
        OpenFileState? file = GetOpenFile(fd);
        if (file is null)
        {
            return PalError.EBADF;
        }

        if (length < 0 || !file.Writable)
        {
            return PalError.EINVAL;
        }

        if (VfsManager.IsReadOnlyPath(file.Path))
        {
            return PalError.EROFS;
        }

        if (!SetSize(file.Handle.Inode, (ulong)length))
        {
            return length > uint.MaxValue ? PalError.EFBIG : PalError.EIO;
        }

        return PalError.SUCCESS;
    }

    internal static PalError SetDescriptorMode(int fd, int mode)
    {
        OpenFileState? file = GetOpenFile(fd);
        if (file is null)
        {
            return PalError.EBADF;
        }

        if (VfsManager.IsReadOnlyPath(file.Path))
        {
            return PalError.EROFS;
        }

        return ApplyMode(file.Handle.Inode, mode);
    }

    internal static PalError CopyDescriptor(int sourceFd, int destinationFd)
    {
        OpenFileState? source = GetOpenFile(sourceFd);
        OpenFileState? destination = GetOpenFile(destinationFd);
        if (source is null || destination is null || !source.Readable || !destination.Writable)
        {
            return PalError.EBADF;
        }

        byte[] chunk = new byte[CopyChunkBytes];
        while (true)
        {
            long read = source.Handle.Read(chunk);
            if (read <= 0)
            {
                return PalError.SUCCESS;
            }

            int total = 0;
            while (total < (int)read)
            {
                long written = destination.Handle.Write(chunk.AsSpan(total, (int)read - total));
                if (written <= 0)
                {
                    return PalError.ENOSPC;
                }

                total += (int)written;
            }
        }
    }

    /// <summary>Routes fd 1/2 writes (Debug/stderr output from the BCL) to the serial console.</summary>
    internal static void WriteConsole(byte* buffer, int count)
    {
        if (count <= 0)
        {
            return;
        }

        Span<char> chars = count <= 512 ? stackalloc char[count] : new char[count];
        for (int i = 0; i < count; i++)
        {
            chars[i] = (char)buffer[i];
        }

        Log.Write(new string(chars.Slice(0, count)));
    }

    // ---------------- path operations ----------------

    internal static PalError StatPath(string path, out PalSys.FileStatus status)
    {
        status = default;

        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.ENOENT;
        }

        if (!VfsManager.TryStat(fullPath, out VfsStat stat))
        {
            return PalError.ENOENT;
        }

        FillStatus(fullPath, in stat, out status);
        return PalError.SUCCESS;
    }

    internal static PalError UnlinkFile(string path)
    {
        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.ENOENT;
        }

        if (VfsManager.IsMountPoint(fullPath))
        {
            return PalError.EISDIR;
        }

        if (!VfsManager.TryStat(fullPath, out VfsStat stat))
        {
            return PalError.ENOENT;
        }

        if (stat.IsDirectory)
        {
            return PalError.EISDIR;
        }

        if (VfsManager.IsReadOnlyPath(fullPath))
        {
            return PalError.EROFS;
        }

        return VfsManager.TryUnlink(fullPath) ? PalError.SUCCESS : PalError.EIO;
    }

    internal static PalError CreateDirectory(string path, int mode)
    {
        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.EINVAL;
        }

        if (VfsManager.TryStat(fullPath, out _))
        {
            return PalError.EEXIST;
        }

        VfsManager.SplitParentLeaf(fullPath, out _, out string leaf);
        if (leaf.Length == 0)
        {
            return PalError.EINVAL;
        }

        PalError parentError = RequireMountedParent(fullPath);
        if (parentError != PalError.SUCCESS)
        {
            return parentError;
        }

        return VfsManager.TryCreateDirectory(fullPath, PermissionBits(mode))
            ? PalError.SUCCESS
            : PalError.EIO;
    }

    internal static PalError RemoveDirectory(string path)
    {
        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.ENOENT;
        }

        if (VfsManager.IsMountPoint(fullPath))
        {
            return PalError.EBUSY;
        }

        if (!VfsManager.TryStat(fullPath, out VfsStat stat))
        {
            return PalError.ENOENT;
        }

        if (!stat.IsDirectory)
        {
            return PalError.ENOTDIR;
        }

        if (VfsManager.IsReadOnlyPath(fullPath))
        {
            return PalError.EROFS;
        }

        if (VfsManager.TryOpenDirectory(fullPath, out IVfsDirectoryHandle? target)
            && target.TryReadDir(out IReadOnlyList<IVfsInode> entries) && entries.Count > 0)
        {
            return PalError.ENOTEMPTY;
        }

        return VfsManager.TryRemoveDirectory(fullPath) ? PalError.SUCCESS : PalError.EIO;
    }

    internal static PalError Rename(string oldPath, string newPath)
    {
        string? oldFull = VfsManager.MakeAbsolute(oldPath);
        string? newFull = VfsManager.MakeAbsolute(newPath);
        if (oldFull is null || newFull is null)
        {
            return PalError.ENOENT;
        }

        if (string.Equals(oldFull, newFull, StringComparison.Ordinal))
        {
            return PalError.SUCCESS;
        }

        if (VfsManager.IsMountPoint(oldFull) || VfsManager.IsMountPoint(newFull))
        {
            return PalError.EBUSY;
        }

        if (!VfsManager.TryStat(oldFull, out VfsStat oldStat))
        {
            return PalError.ENOENT;
        }

        bool oldIsDirectory = oldStat.IsDirectory;
        if (oldIsDirectory && newFull.StartsWith($"{oldFull}/", StringComparison.Ordinal))
        {
            return PalError.EINVAL;
        }

        VfsMount? oldMount = FindMount(oldFull, out _);
        VfsMount? newMount = FindMount(newFull, out _);
        if (newMount is null)
        {
            return PalError.ENOENT;
        }

        if (!ReferenceEquals(oldMount, newMount))
        {
            return PalError.EXDEV;
        }

        if (newMount.IsReadOnly)
        {
            return PalError.EROFS;
        }

        // Errno discrimination for an existing destination; VfsManager.TryRename
        // re-verifies the same conditions before mutating (and owns the
        // same-entry guard for FAT's case-insensitive lookups).
        if (VfsManager.TryStat(newFull, out VfsStat newStat))
        {
            bool sameEntry = (oldStat.InodeNumber != 0 && newStat.InodeNumber == oldStat.InodeNumber)
                || string.Equals(oldFull, newFull, StringComparison.OrdinalIgnoreCase);

            if (!sameEntry)
            {
                bool newIsDirectory = newStat.IsDirectory;
                if (oldIsDirectory && !newIsDirectory)
                {
                    return PalError.ENOTDIR;
                }

                if (!oldIsDirectory && newIsDirectory)
                {
                    return PalError.EISDIR;
                }

                if (newIsDirectory
                    && VfsManager.TryOpenDirectory(newFull, out IVfsDirectoryHandle? target)
                    && target.TryReadDir(out IReadOnlyList<IVfsInode> entries) && entries.Count > 0)
                {
                    return PalError.ENOTEMPTY;
                }
            }
        }

        return VfsManager.TryRename(oldFull, newFull) ? PalError.SUCCESS : PalError.EIO;
    }

    internal static PalError SetPathMode(string path, int mode)
    {
        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.ENOENT;
        }

        if (fullPath == "/")
        {
            return PalError.EPERM;
        }

        // Any node, not just a directory: chmod applies to files too.
        if (!VfsManager.TryOpenNode(fullPath, out IVfsNodeHandle? node))
        {
            return PalError.ENOENT;
        }

        using (node)
        {
            if (VfsManager.IsReadOnlyPath(fullPath))
            {
                return PalError.EROFS;
            }

            return ApplyMode(node.Inode, mode);
        }
    }

    internal static PalError SetCurrentDirectory(string path)
    {
        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.ENOENT;
        }

        if (!VfsManager.TryStat(fullPath, out VfsStat stat))
        {
            return PalError.ENOENT;
        }

        if (!stat.IsDirectory)
        {
            return PalError.ENOTDIR;
        }

        return VfsManager.TrySetCurrentDirectory(fullPath) ? PalError.SUCCESS : PalError.EIO;
    }

    // ---------------- directory streams ----------------

    internal static PalError OpenDirectoryStream(string path, out IntPtr handle)
    {
        handle = IntPtr.Zero;

        string? fullPath = VfsManager.MakeAbsolute(path);
        if (fullPath is null)
        {
            return PalError.ENOENT;
        }

        string[] names;
        PalSys.NodeType[] types;
        if (fullPath == "/" && !VfsManager.TryOpenDirectory("/", out _))
        {
            // Nothing is mounted at "/": list the virtual root (the first
            // segments of the mount points; empty with no mounts at all).
            names = VfsManager.GetVirtualRootEntries();
            types = new PalSys.NodeType[names.Length];
            for (int i = 0; i < types.Length; i++)
            {
                types[i] = PalSys.NodeType.DT_DIR;
            }
        }
        else
        {
            if (!VfsManager.TryStat(fullPath, out VfsStat stat))
            {
                return PalError.ENOENT;
            }

            if (!stat.IsDirectory)
            {
                return PalError.ENOTDIR;
            }

            if (!VfsManager.TryOpenDirectory(fullPath, out IVfsDirectoryHandle? directory)
                || !directory.TryReadDir(out IReadOnlyList<IVfsInode> entries))
            {
                return PalError.EIO;
            }

            names = new string[entries.Count];
            types = new PalSys.NodeType[entries.Count];
            for (int i = 0; i < entries.Count; i++)
            {
                IVfsInode entry = entries[i];
                names[i] = entry.Name;
                PalSys.NodeType type = entry.FileOperations is null ? PalSys.NodeType.DT_DIR : PalSys.NodeType.DT_REG;
                if (entry.InodeOperations is not null && entry.InodeOperations.GetAttr(entry, out VfsStat entryStat))
                {
                    type = entryStat.IsSymbolicLink ? PalSys.NodeType.DT_LNK
                        : entryStat.IsDirectory ? PalSys.NodeType.DT_DIR
                        : PalSys.NodeType.DT_REG;
                }

                types[i] = type;
            }
        }

        int slot = FindFreeSlot(s_directoryStreams);
        if (slot < 0)
        {
            return PalError.EMFILE;
        }

        byte* nameBuffer = (byte*)NativeMemory.Alloc(DirectoryNameBufferBytes);
        s_directoryStreams[slot] = new DirectoryStreamState(names, types, nameBuffer);
        handle = new IntPtr(slot + 1);
        return PalError.SUCCESS;
    }

    /// <summary>Implements the raw <c>SystemNative_ReadDir</c> protocol:
    /// 0 = entry produced, -1 = end of stream, positive = error code.</summary>
    internal static int ReadDirectoryStream(IntPtr handle, PalSys.DirectoryEntry* entry)
    {
        DirectoryStreamState? stream = GetDirectoryStream(handle);
        if (stream is null)
        {
            return (int)PalError.EBADF;
        }

        if (stream.Index >= stream.Names.Length)
        {
            *entry = default;
            return -1;
        }

        int index = stream.Index;
        stream.Index = index + 1;

        int length = EncodeUtf8(stream.Names[index], stream.NameBuffer, DirectoryNameBufferBytes - 1);
        stream.NameBuffer[length] = 0;

        entry->Name = stream.NameBuffer;
        entry->NameLength = length;
        entry->InodeType = stream.Types[index];
        return 0;
    }

    internal static PalError CloseDirectoryStream(IntPtr handle)
    {
        DirectoryStreamState? stream = GetDirectoryStream(handle);
        if (stream is null)
        {
            return PalError.EBADF;
        }

        NativeMemory.Free(stream.NameBuffer);
        s_directoryStreams[(int)handle - 1] = null;
        return PalError.SUCCESS;
    }

    // ---------------- internals ----------------

    internal static OpenFileState? GetOpenFile(int fd)
    {
        int slot = fd - FirstFileDescriptor;
        if (slot < 0 || slot >= MaxOpenFiles)
        {
            return null;
        }

        return s_openFiles[slot];
    }

    private static DirectoryStreamState? GetDirectoryStream(IntPtr handle)
    {
        int slot = (int)handle - 1;
        if (slot < 0 || slot >= MaxDirectoryStreams)
        {
            return null;
        }

        return s_directoryStreams[slot];
    }

    private static int FindFreeSlot<T>(T?[] table) where T : class
    {
        for (int i = 0; i < table.Length; i++)
        {
            if (table[i] is null)
            {
                return i;
            }
        }

        return -1;
    }

    private static PalError CreateRegularFile(string fullPath, int mode)
    {
        VfsManager.SplitParentLeaf(fullPath, out _, out string leaf);
        if (leaf.Length == 0)
        {
            return PalError.EINVAL;
        }

        PalError parentError = RequireMountedParent(fullPath);
        if (parentError != PalError.SUCCESS)
        {
            return parentError;
        }

        return VfsManager.TryCreateFile(fullPath, PermissionBits(mode))
            ? PalError.SUCCESS
            : PalError.EIO;
    }

    /// <summary>Errno discrimination for creating an entry at <paramref name="fullPath"/>:
    /// missing parent → ENOENT, parent is a file → ENOTDIR, parent stats as a
    /// directory but is not backed by a mount (the virtual root) or sits on a
    /// read-only mount → EROFS.</summary>
    private static PalError RequireMountedParent(string fullPath)
    {
        VfsManager.SplitParentLeaf(fullPath, out string parentPath, out _);

        if (!VfsManager.TryStat(parentPath, out VfsStat parentStat))
        {
            return PalError.ENOENT;
        }

        if (!parentStat.IsDirectory)
        {
            return PalError.ENOTDIR;
        }

        if (VfsManager.IsReadOnlyPath(parentPath) || !VfsManager.TryOpenDirectory(parentPath, out _))
        {
            return PalError.EROFS;
        }

        return PalError.SUCCESS;
    }

    private static bool SetSize(IVfsInode inode, ulong size)
    {
        VfsStat attributes = default;
        attributes.Size = size;
        return inode.InodeOperations is not null
            && inode.InodeOperations.SetAttr(inode, SetAttrFlags.Size, in attributes);
    }

    private static PalError ApplyMode(IVfsInode inode, int mode)
    {
        if (inode.InodeOperations is null || !inode.InodeOperations.GetAttr(inode, out VfsStat current))
        {
            return PalError.EIO;
        }

        VfsStat attributes = default;
        attributes.Mode = PermissionBits(mode) | (current.Mode & VfsMode.FileTypeMask);
        return inode.InodeOperations.SetAttr(inode, SetAttrFlags.Mode, in attributes)
            ? PalError.SUCCESS
            : PalError.EPERM;
    }

    private static VfsMode PermissionBits(int mode) => (VfsMode)mode & VfsMode.PermissionMask;

    private static void FillStatus(string fullPath, in VfsStat stat, out PalSys.FileStatus status)
    {
        status = default;
        status.Flags = PalSys.FileStatusFlags.None;
        status.Mode = (int)stat.Mode;
        status.Uid = stat.Uid;
        status.Gid = stat.Gid;
        status.Size = (long)stat.Size;
        status.ATime = stat.AccessTime.Seconds;
        status.ATimeNsec = stat.AccessTime.Nanoseconds;
        status.MTime = stat.ModificationTime.Seconds;
        status.MTimeNsec = stat.ModificationTime.Nanoseconds;
        status.CTime = stat.ChangeTime.Seconds;
        status.CTimeNsec = stat.ChangeTime.Nanoseconds;
        status.BirthTime = 0;
        status.BirthTimeNsec = 0;
        FindMount(fullPath, out int mountOrdinal);
        status.Dev = mountOrdinal;
        status.RDev = 0;
        // FAT reports InodeNumber 0 for empty files and the fixed FAT12/16 root; the
        // BCL compares Dev+Ino to detect "same file" (File.Move), so synthesize
        // distinct, stable inode numbers from the path for those.
        status.Ino = stat.InodeNumber != 0 ? (long)stat.InodeNumber : SyntheticInode(fullPath);
        status.UserFlags = 0;
    }

    private static long SyntheticInode(string fullPath)
    {
        // FNV-1a; bit 62 keeps synthetic numbers clear of real cluster numbers.
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < fullPath.Length; i++)
        {
            hash ^= fullPath[i];
            hash *= 1099511628211UL;
        }

        return (long)((hash & 0x3FFFFFFFFFFFFFFFUL) | 0x4000000000000000UL);
    }

    /// <summary>Longest-prefix mount lookup that also reports the mount's 1-based
    /// ordinal — the stable device number <c>FileStatus.Dev</c> carries.</summary>
    private static VfsMount? FindMount(string fullPath, out int ordinal)
    {
        VfsMount? best = null;
        ordinal = 0;

        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        for (int i = 0; i < mounts.Count; i++)
        {
            VfsMount candidate = mounts[i];
            if (VfsManager.MountCovers(candidate.MountPoint, fullPath)
                && (best is null || candidate.MountPoint.Length > best.MountPoint.Length))
            {
                best = candidate;
                ordinal = i + 1;
            }
        }

        return best;
    }

    private static int EncodeUtf8(string value, byte* destination, int capacity)
    {
        int offset = 0;
        for (int i = 0; i < value.Length; i++)
        {
            int codePoint = value[i];
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                codePoint = char.ConvertToUtf32(value[i], value[i + 1]);
                i++;
            }

            if (codePoint < 0x80)
            {
                if (offset + 1 > capacity)
                {
                    break;
                }

                destination[offset++] = (byte)codePoint;
            }
            else if (codePoint < 0x800)
            {
                if (offset + 2 > capacity)
                {
                    break;
                }

                destination[offset++] = (byte)(0xC0 | (codePoint >> 6));
                destination[offset++] = (byte)(0x80 | (codePoint & 0x3F));
            }
            else if (codePoint < 0x10000)
            {
                if (offset + 3 > capacity)
                {
                    break;
                }

                destination[offset++] = (byte)(0xE0 | (codePoint >> 12));
                destination[offset++] = (byte)(0x80 | ((codePoint >> 6) & 0x3F));
                destination[offset++] = (byte)(0x80 | (codePoint & 0x3F));
            }
            else
            {
                if (offset + 4 > capacity)
                {
                    break;
                }

                destination[offset++] = (byte)(0xF0 | (codePoint >> 18));
                destination[offset++] = (byte)(0x80 | ((codePoint >> 12) & 0x3F));
                destination[offset++] = (byte)(0x80 | ((codePoint >> 6) & 0x3F));
                destination[offset++] = (byte)(0x80 | (codePoint & 0x3F));
            }
        }

        return offset;
    }
}
