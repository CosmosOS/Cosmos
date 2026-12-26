// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.IO;
using Cosmos.Kernel.System.FileSystem;

namespace Cosmos.Kernel.System.Processes.Elf;

// Reads an executable through VFS without exposing an open descriptor or user pointer.
// The size is bounded independently of its eventual mapped image size.
internal static class ElfExecutableFile
{
    internal const int MaximumFileBytes = 64 * 1024 * 1024;
    private const int ReadChunkBytes = 64 * 1024;

    internal static ElfLoadStatus Read(string path, int maximumFileBytes, out byte[]? image) =>
        Read(path, maximumFileBytes, OpenVfsFile, out image);

    // This seam lets host tests exercise the same read and disposal logic
    // without requiring a booted block device.
    internal static ElfLoadStatus Read(string path, int maximumFileBytes,
        Func<string, IVfsFileHandle?> open, out byte[]? image)
    {
        image = null;
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0 ||
            maximumFileBytes < Elf64Parser.HeaderSize || maximumFileBytes > MaximumFileBytes)
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        try
        {
            byte[]? snapshot;
            ElfLoadStatus status;
            IVfsFileHandle? file = open(path);
            if (file is null)
            {
                return ElfLoadStatus.FileOpenFailed;
            }

            // The descriptor is closed before any mapping or process creation.
            using (file)
            {
                status = ReadHandle(file, maximumFileBytes, out snapshot);
            }
            if (status == ElfLoadStatus.Success)
            {
                image = snapshot;
            }
            return status;
        }
        catch (IOException)
        {
            return ElfLoadStatus.FileReadFailed;
        }
        catch (UnauthorizedAccessException)
        {
            return ElfLoadStatus.FileOpenFailed;
        }
        catch (ObjectDisposedException)
        {
            return ElfLoadStatus.FileReadFailed;
        }
    }

    private static IVfsFileHandle? OpenVfsFile(string path) =>
        VfsManager.TryOpenFile(path, out IVfsFileHandle? file) ? file : null;

    private static ElfLoadStatus ReadHandle(IVfsFileHandle file, int maximumFileBytes, out byte[]? image)
    {
        image = null;
        if (!file.TryStat(out VfsStat before))
        {
            return ElfLoadStatus.FileReadFailed;
        }
        if (!before.IsRegularFile)
        {
            return ElfLoadStatus.NotRegularFile;
        }
        if (before.Size < Elf64Parser.HeaderSize)
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        if (before.Size > (ulong)maximumFileBytes)
        {
            return ElfLoadStatus.ResourceLimit;
        }
        if (!file.TrySeek(0, SeekWhence.Set) || file.Position != 0)
        {
            return ElfLoadStatus.FileReadFailed;
        }

        var buffer = new byte[(int)before.Size];
        int offset = 0;
        while (offset < buffer.Length)
        {
            int request = Math.Min(ReadChunkBytes, buffer.Length - offset);
            long read = file.Read(buffer.AsSpan(offset, request));
            if (read <= 0 || read > request)
            {
                return ElfLoadStatus.FileReadFailed;
            }
            offset += (int)read;
            if (file.Position != offset)
            {
                return ElfLoadStatus.FileReadFailed;
            }
        }

        // Detect growth, truncation, and metadata changes during acquisition.
        // This is not a filesystem write lock or an atomic snapshot guarantee.
        Span<byte> probe = stackalloc byte[1];
        long extra = file.Read(probe);
        if (extra != 0)
        {
            return extra > 0 ? ElfLoadStatus.FileChanged : ElfLoadStatus.FileReadFailed;
        }
        if (!file.TryStat(out VfsStat after) || file.Position != buffer.Length)
        {
            return ElfLoadStatus.FileReadFailed;
        }
        if (before.InodeNumber != after.InodeNumber || before.Size != after.Size ||
            before.Mode != after.Mode || before.Uid != after.Uid || before.Gid != after.Gid ||
            !SameTime(before.ModificationTime, after.ModificationTime) ||
            !SameTime(before.ChangeTime, after.ChangeTime))
        {
            return ElfLoadStatus.FileChanged;
        }

        // Dispatch by magic, not by filename suffix. Only ELF is supported today.
        if (buffer[0] != 0x7f || buffer[1] != (byte)'E' ||
            buffer[2] != (byte)'L' || buffer[3] != (byte)'F')
        {
            return ElfLoadStatus.UnsupportedExecutable;
        }

        image = buffer;
        return ElfLoadStatus.Success;
    }

    private static bool SameTime(VfsTimespec a, VfsTimespec b) =>
        a.Seconds == b.Seconds && a.Nanoseconds == b.Nanoseconds;
}
