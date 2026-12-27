// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.FileSystem.Tmp;

/// <summary>
/// Byte I/O on the files of the RAM filesystem.
/// </summary>
internal sealed class TmpFileOperations : IFileOperations
{
    /// <inheritdoc />
    public long Read(IVfsOpenFile openFile, Span<byte> buffer)
    {
        if (openFile.Inode is not TmpInode { Chunks: { } chunks } file || openFile.Position >= file.Size)
        {
            return 0;
        }

        int count = (int)Math.Min(buffer.Length, file.Size - openFile.Position);
        int copied = 0;
        while (copied < count)
        {
            (long index, long offset) = Math.DivRem(openFile.Position + copied, TmpSuperblock.ChunkBytes);
            int length = Math.Min(TmpSuperblock.ChunkBytes - (int)offset, count - copied);
            Span<byte> destination = buffer.Slice(copied, length);
            if (chunks.TryGetValue(index, out byte[]? chunk))
            {
                chunk.AsSpan((int)offset, length).CopyTo(destination);
            }
            else
            {
                destination.Clear();
            }

            copied += length;
        }

        return copied;
    }

    /// <summary>
    /// Writes at the open file's position, up to the first byte the filesystem
    /// has no room for.
    /// </summary>
    /// <param name="openFile">Open file to write to.</param>
    /// <param name="buffer">Bytes to write.</param>
    /// <returns>Bytes written; 0 when the filesystem is full.</returns>
    public long Write(IVfsOpenFile openFile, ReadOnlySpan<byte> buffer)
    {
        if (openFile.Inode is not TmpInode { Chunks: { } chunks, IsLinked: true } file
            || openFile.Position > long.MaxValue - buffer.Length)
        {
            return 0;
        }

        int written = 0;
        bool full = false;
        while (written < buffer.Length && !full)
        {
            (long index, long offset) = Math.DivRem(openFile.Position + written, TmpSuperblock.ChunkBytes);
            byte[]? chunk = file.Superblock.GetOrAddChunk(chunks, index);
            if (chunk is null)
            {
                full = true;
            }
            else
            {
                int length = Math.Min(TmpSuperblock.ChunkBytes - (int)offset, buffer.Length - written);
                buffer.Slice(written, length).CopyTo(chunk.AsSpan((int)offset));
                written += length;
            }
        }

        if (written > 0)
        {
            file.Size = Math.Max(file.Size, openFile.Position + written);
            file.ModificationTime = TmpSuperblock.Now();
            file.ChangeTime = file.ModificationTime;
        }

        return written;
    }

    /// <inheritdoc />
    public bool Seek(IVfsOpenFile openFile, long offset, SeekWhence whence, out long newPosition)
    {
        newPosition = 0;
        if (openFile.Inode is not TmpInode file)
        {
            return false;
        }

        long origin = whence switch
        {
            SeekWhence.Set => 0,
            SeekWhence.Cur => openFile.Position,
            SeekWhence.End => file.Size,
            _ => -1,
        };

        // A sum past long.MaxValue wraps to a negative position, refused with the others.
        long target = unchecked(origin + offset);
        if (origin < 0 || target < 0)
        {
            return false;
        }

        openFile.Position = target;
        newPosition = target;
        return true;
    }

    /// <inheritdoc />
    public bool Fsync(IVfsOpenFile openFile) => true;

    /// <inheritdoc />
    public void Release(IVfsOpenFile openFile)
    {
        // An open file holds nothing beside its inode.
    }
}
