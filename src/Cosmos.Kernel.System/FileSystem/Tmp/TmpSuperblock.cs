// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.FileSystem.Tmp;

/// <summary>
/// A filesystem kept in managed memory: its directory tree and the count of the
/// chunks its files hold, which it bounds. An allocation the collector cannot
/// serve stops the kernel, so a full filesystem has to refuse the write first.
/// </summary>
internal sealed class TmpSuperblock : IVfsSuperblock
{
    /// <summary>
    /// Bytes of a chunk, the unit files grow by. An array of 8 KiB is just over an
    /// allocation buffer of the collector, so each is carved on its own and a heap
    /// segment of 64 KiB holds seven; one of 4 KiB would leave half of every
    /// buffer to objects smaller than itself.
    /// </summary>
    internal const int ChunkBytes = 8 * 1024;

    /// <summary>Longest entry name, in characters: the longest System.IO can list.</summary>
    internal const int MaxNameChars = 255;

    private ulong _lastInodeNumber;

    /// <summary>The root directory.</summary>
    public IVfsInode Root { get; }

    /// <inheritdoc />
    public ISuperblockOperations SuperOperations { get; } = new TmpSuperblockOperations();

    /// <inheritdoc />
    public long BlockSize => ChunkBytes;

    /// <inheritdoc />
    public ulong MaxNameLength => MaxNameChars;

    /// <summary>Directory and metadata operations every inode shares.</summary>
    internal TmpInodeOperations InodeOperations { get; } = new();

    /// <summary>Byte I/O every file shares.</summary>
    internal TmpFileOperations FileOperations { get; } = new();

    /// <summary>Chunks the files hold now.</summary>
    internal long ChunkCount { get; private set; }

    /// <summary>Chunks the files can hold together.</summary>
    internal long MaxChunkCount { get; }

    /// <summary>
    /// Creates an empty filesystem.
    /// </summary>
    /// <param name="maxChunkCount">Chunks its files can hold together.</param>
    public TmpSuperblock(long maxChunkCount)
    {
        MaxChunkCount = maxChunkCount;
        Root = CreateInode(string.Empty, VfsMode.Directory | VfsMode.Sticky | VfsMode.PermissionMask);
    }

    /// <summary>
    /// Creates an inode with a number of its own. The caller links it into a directory.
    /// </summary>
    /// <param name="name">Leaf name within the parent directory.</param>
    /// <param name="mode">File type and permission bits.</param>
    internal TmpInode CreateInode(string name, VfsMode mode) => new(this, ++_lastInodeNumber, name, mode);

    /// <summary>
    /// Gives the chunk of a file at an index, adding it when the file has none there.
    /// </summary>
    /// <param name="chunks">The file's chunks.</param>
    /// <param name="index">Index of the chunk in the file.</param>
    /// <returns>The chunk, or null when the filesystem is full.</returns>
    internal byte[]? GetOrAddChunk(Dictionary<long, byte[]> chunks, long index)
    {
        if (chunks.TryGetValue(index, out byte[]? chunk))
        {
            return chunk;
        }

        if (ChunkCount >= MaxChunkCount)
        {
            return null;
        }

        chunk = new byte[ChunkBytes];
        chunks.Add(index, chunk);
        ChunkCount++;
        return chunk;
    }

    /// <summary>
    /// Sets the size of a file. Shrinking gives back the chunks past the end;
    /// growing leaves a hole.
    /// </summary>
    /// <param name="file">The file to resize.</param>
    /// <param name="chunks">Its chunks.</param>
    /// <param name="size">The new size in bytes.</param>
    internal void Resize(TmpInode file, Dictionary<long, byte[]> chunks, long size)
    {
        if (size < file.Size)
        {
            long lastIndex = size / ChunkBytes;
            int lastBytes = (int)(size % ChunkBytes);
            foreach (long index in chunks.Keys)
            {
                if (index > lastIndex || (index == lastIndex && lastBytes == 0))
                {
                    chunks.Remove(index);
                    ChunkCount--;
                }
            }

            // The file may grow over these bytes again, and has to read zeros there.
            if (chunks.TryGetValue(lastIndex, out byte[]? last))
            {
                last.AsSpan(lastBytes).Clear();
            }
        }

        file.Size = size;
        file.ModificationTime = Now();
        file.ChangeTime = file.ModificationTime;
    }

    /// <summary>The current time as an inode timestamp.</summary>
    internal static VfsTimespec Now()
    {
        long ticks = DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks;
        return new VfsTimespec(ticks / TimeSpan.TicksPerSecond, ticks % TimeSpan.TicksPerSecond * TimeSpan.NanosecondsPerTick);
    }
}
