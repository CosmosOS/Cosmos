// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Tmp;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.FileSystem.Tmp;

[TestFixture]
public class TmpFileSystemTest
{
    private const int ChunkBytes = TmpSuperblock.ChunkBytes;
    private const VfsMode FileMode = VfsMode.OwnerRead | VfsMode.OwnerWrite;

    [Test]
    public void Write_AcrossChunks_ReadsBack()
    {
        TmpSuperblock superblock = new(maxChunkCount: 8);
        using IVfsFileHandle file = CreateFile(superblock, "data.bin");
        byte[] payload = Pattern((2 * ChunkBytes) + 100);

        Assert.That(file.TrySeek(ChunkBytes - 50, SeekWhence.Set), Is.True);
        Assert.That(file.Write(payload), Is.EqualTo(payload.Length));

        Assert.That(ReadAll(file), Is.EqualTo(new byte[ChunkBytes - 50].Concat(payload)));
        Assert.That(superblock.ChunkCount, Is.EqualTo(4));
    }

    [Test]
    public void Write_FullFilesystem_StopsShortThenGivesRoomBack()
    {
        TmpSuperblock superblock = new(maxChunkCount: 2);
        using IVfsFileHandle first = CreateFile(superblock, "first");
        using IVfsFileHandle second = CreateFile(superblock, "second");

        Assert.That(first.Write(Pattern((2 * ChunkBytes) + 1)), Is.EqualTo(2 * ChunkBytes));
        Assert.That(first.Write([1]), Is.Zero);
        Assert.That(second.Write([1]), Is.Zero);
        Assert.That(superblock.SuperOperations.StatFs(superblock, out VfsStatFs full), Is.True);
        Assert.That(full.FreeBlocks, Is.Zero);

        Assert.That(superblock.InodeOperations.Unlink(superblock.Root, "first"), Is.True);
        Assert.That(superblock.ChunkCount, Is.Zero);
        Assert.That(first.TrySeek(0, SeekWhence.Set), Is.True);
        Assert.That(first.Write([1]), Is.Zero, "a removed file takes no more chunks");
        Assert.That(second.Write(Pattern(2 * ChunkBytes)), Is.EqualTo(2 * ChunkBytes));
    }

    [Test]
    public void SetSize_FarPastTheEnd_TakesNoRoom()
    {
        TmpSuperblock superblock = new(maxChunkCount: 1);
        using IVfsFileHandle file = CreateFile(superblock, "sparse");

        SetSize(file, long.MaxValue);
        Assert.That(file.TrySeek(1L << 40, SeekWhence.Set), Is.True);
        Assert.That(file.Read(new byte[10]), Is.EqualTo(10));
        Assert.That(file.TrySeek(0, SeekWhence.End), Is.True);
        Assert.That(file.Write([1]), Is.Zero, "the position cannot pass long.MaxValue");
        Assert.That(file.TrySeek(1, SeekWhence.End), Is.False);
        Assert.That(superblock.ChunkCount, Is.Zero);
    }

    /// <summary>Random writes, reads and size changes against an array that takes the same ones.</summary>
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void RandomOperations_MatchAnArray(int seed)
    {
        const int MaxBytes = 5 * ChunkBytes;
        Random random = new(seed);
        TmpSuperblock superblock = new(maxChunkCount: 6);
        using IVfsFileHandle file = CreateFile(superblock, "random");
        byte[] model = [];

        for (int step = 0; step < 3000; step++)
        {
            // Half of the offsets sit on a chunk boundary, where the arithmetic can slip.
            int offset = random.Next(2) == 0 ? random.Next(MaxBytes) : random.Next(5) * ChunkBytes;
            switch (random.Next(3))
            {
                case 0:
                    byte[] data = new byte[random.Next(1, MaxBytes - offset + 1)];
                    random.NextBytes(data);
                    Assert.That(file.TrySeek(offset, SeekWhence.Set), Is.True);
                    Assert.That(file.Write(data), Is.EqualTo(data.Length));
                    Array.Resize(ref model, Math.Max(model.Length, offset + data.Length));
                    data.CopyTo(model, offset);
                    break;
                case 1:
                    SetSize(file, offset);
                    Array.Resize(ref model, offset);
                    break;
                default:
                    byte[] read = new byte[random.Next(1, MaxBytes)];
                    Assert.That(file.TrySeek(offset, SeekWhence.Set), Is.True);
                    int count = (int)file.Read(read);
                    Assert.That(count, Is.EqualTo(Math.Clamp(model.Length - offset, 0, read.Length)));
                    Assert.That(read.AsSpan(0, count).SequenceEqual(model.AsSpan(Math.Min(offset, model.Length), count)), Is.True, $"step {step}");
                    break;
            }

            Assert.That(ReadAll(file).AsSpan().SequenceEqual(model), Is.True, $"content after step {step}");
            Assert.That(superblock.ChunkCount, Is.LessThanOrEqualTo((model.Length + ChunkBytes - 1) / ChunkBytes));
        }
    }

    [Test]
    public void Directories_CreateRenameRemove()
    {
        TmpSuperblock superblock = new(maxChunkCount: 8);
        TmpInodeOperations operations = superblock.InodeOperations;
        IVfsInode root = superblock.Root;

        Assert.That(operations.Mkdir(root, "dir", FileMode, out IVfsInode? directory), Is.True);
        Assert.That(operations.Create(directory!, "file", FileMode, out IVfsInode? file), Is.True);
        Assert.That(operations.Create(root, "other", FileMode, out _), Is.True);

        Assert.That(operations.Create(root, "dir", FileMode, out _), Is.False, "the name is taken");
        Assert.That(operations.Create(root, "DIR", FileMode, out _), Is.True, "names are case-sensitive");
        Assert.That(operations.Create(file!, "x", FileMode, out _), Is.False, "a file has no entries");
        Assert.That(operations.Create(root, new string('n', TmpSuperblock.MaxNameChars + 1), FileMode, out _), Is.False);
        Assert.That(operations.Rmdir(root, "dir"), Is.False, "the directory is not empty");
        Assert.That(operations.Unlink(root, "dir"), Is.False, "a directory is not unlinked");
        Assert.That(operations.Rename(directory!, "file", root, "other"), Is.False, "the destination exists");

        Assert.That(operations.Rename(directory!, "file", root, "moved"), Is.True);
        Assert.That(file!.Name, Is.EqualTo("moved"));
        Assert.That(operations.Lookup(directory!, "file", out _), Is.False);
        Assert.That(operations.Lookup(root, "moved", out IVfsInode? found), Is.True);
        Assert.That(found, Is.SameAs(file));

        Assert.That(operations.Rmdir(root, "dir"), Is.True);
        Assert.That(operations.Create(directory!, "late", FileMode, out _), Is.False, "the directory was removed");
        Assert.That(operations.ReadDir(root, out IReadOnlyList<IVfsInode> entries), Is.True);
        Assert.That(entries.Select(entry => entry.Name), Is.EquivalentTo(new[] { "other", "DIR", "moved" }));
    }

    private static IVfsFileHandle CreateFile(TmpSuperblock superblock, string name)
    {
        Assert.That(superblock.InodeOperations.Create(superblock.Root, name, FileMode, out IVfsInode? inode), Is.True);
        return (IVfsFileHandle)VfsManager.WrapNode(name, inode!)!;
    }

    private static void SetSize(IVfsFileHandle file, long size)
    {
        Assert.That(file.TrySetAttr(SetAttrFlags.Size, new VfsStat { Size = (ulong)size }), Is.True);
    }

    private static byte[] ReadAll(IVfsFileHandle file)
    {
        Assert.That(file.TryStat(out VfsStat stat), Is.True);
        byte[] content = new byte[stat.Size];
        Assert.That(file.TrySeek(0, SeekWhence.Set), Is.True);
        Assert.That(file.Read(content), Is.EqualTo(content.Length));
        return content;
    }

    private static byte[] Pattern(int length)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 31) + (i >> 8) + 1);
        }

        return data;
    }
}
