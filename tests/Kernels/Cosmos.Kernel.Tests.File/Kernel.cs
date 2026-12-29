namespace Cosmos.Kernel.Tests.File;

// Using directives sit after the namespace declaration on purpose: the
// namespace's own last segment is "File", which would otherwise shadow
// System.IO.File for every simple-name lookup in this file. The global::
// qualifier is required too — from inside this namespace a plain "System"
// binds to Cosmos.Kernel.System.
using global::System;
using global::System.IO;
using global::System.IO.Compression;
using global::System.IO.MemoryMappedFiles;
using global::System.Text;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.TestRunner.Framework;
using Sys = Cosmos.Kernel.System;
using TR = Cosmos.TestRunner.Framework.TestRunner;

/// <summary>
/// Exercises .NET's own System.IO surface (File, Directory, FileStream,
/// StreamReader/Writer, FileInfo/DirectoryInfo, Path, current directory) on
/// top of the VFS: the BCL code runs unmodified and reaches the FAT driver
/// through the Interop.Sys plugs in Cosmos.Kernel.Plugs. The compressed
/// streams and the ZipArchive of System.IO.Compression run the same way,
/// over the Interop.ZLib and Interop.Brotli plugs, and the views of a
/// MemoryMappedFile over the mapping members of Interop.Sys.
/// </summary>
public class Kernel : Sys.Kernel
{
    /// <summary>Exact TR.Run cell count — the harness synthesizes failures
    /// for missing tests, so a mid-suite hang can't report ALL TESTS PASSED.</summary>
    private const ushort ExpectedTestCount = 65;

    private const string DriverName = "fat-file-test";
    private const string MountPoint = "/mnt";

    /// <summary>Where the same volume is mounted again with <see cref="MountFlags.ReadOnly"/>.</summary>
    private const string ReadOnlyMountPoint = "/ro";

    /// <summary>Where .NET puts its temporary files: in RAM, unless a mount covers it.</summary>
    private const string TemporaryDirectory = "/tmp";

    /// <summary>Payload sizes: small buffers stay inside one 4 KiB cluster,
    /// the large one spans 24 clusters to exercise chain walking.</summary>
    private const int SmallBinaryBytes = 8 * 1024;
    private const int MultiClusterBytes = 96 * 1024;
    private const int StreamPayloadBytes = 256;

    /// <summary>Offsets for the sparse-write cells: the far write position and
    /// a probe inside the zero-filled gap it must leave behind.</summary>
    private const int HoleWriteOffset = 9000;
    private const int HoleProbeOffset = 5000;
    private const int GrownLength = 5000;
    private const int GrowProbeOffset = 4000;
    private const int ShrunkLength = 100;

    /// <summary>The mapped-file cells: a file of four pages, and the offset of
    /// the byte they write through a view and read back through the descriptor.</summary>
    private const int MappedPageBytes = 4096;
    private const int MappedFileBytes = 4 * MappedPageBytes;
    private const int MappedByteOffset = 7;

    protected override void BeforeRun()
    {
        Log.WriteString("[FileTests] BeforeRun() reached!\n");

        TR.Start("System.IO File Tests", expectedTests: ExpectedTestCount);

        MemoryBlockDevice disk = FileTestVolume.Create("MEMFILE16");
        FatFileSystemType driver = new(disk);

        // ---------- before any mount ----------

        TR.Run("Test_NoMount_Graceful", () =>
        {
            // With nothing mounted, System.IO must degrade cleanly: the
            // virtual root exists and lists the /tmp it keeps in RAM,
            // everything else is reported missing, and writes fail with an
            // exception instead of faulting the kernel.
            Assert.True(Directory.Exists("/"), "virtual root should exist with no mounts");
            Assert.Equal(TemporaryDirectory, string.Join(',', Directory.GetDirectories("/")));
            Assert.False(File.Exists("/nofs/file.txt"));
            Assert.False(Directory.Exists("/nofs"));
            Assert.True(ReadMissingThrowsFileNotFound("/missing.txt"),
                "read of a missing file in the virtual root should raise FileNotFoundException");
            Assert.True(ReadInMissingDirectoryThrows("/nofs/file.txt"),
                "read under a missing directory should raise DirectoryNotFoundException");
            Assert.True(WriteInMissingDirectoryThrows("/nofs/file.txt"),
                "write with no mount should raise DirectoryNotFoundException");
            Assert.True(WriteThrowsIOException("/direct.txt"),
                "write into the virtual root should raise IOException");
        });

        TR.Run("Test_NoMount_TemporaryDirectory", () =>
        {
            // /tmp takes files with nothing mounted, and is not a mount of
            // the kernel's: the table stays empty.
            byte[] payload = MakePattern(MultiClusterBytes, 3);
            Directory.CreateDirectory("/tmp/work/deep");
            File.WriteAllBytes("/tmp/work/deep/data.bin", payload);
            File.Move("/tmp/work/deep/data.bin", "/tmp/data.bin");
            Assert.Equal(payload, File.ReadAllBytes("/tmp/data.bin"));
            Assert.True(File.GetLastWriteTimeUtc("/tmp/data.bin").Year >= 2026, "a file in /tmp has the time it was written");
            Assert.Equal(0, VfsManager.Mounts.Count);
            Assert.False(VfsManager.TryUnmount(TemporaryDirectory), "/tmp should not unmount");
            Assert.True(DeleteTemporaryDirectoryThrows(), "deleting /tmp itself should raise IOException");
            Assert.True(File.Exists("/tmp/data.bin"), "the refused delete should leave the files");
            File.Delete("/tmp/data.bin");
            Directory.Delete("/tmp/work", true);
            Assert.Equal(0, Directory.GetFileSystemEntries(TemporaryDirectory).Length);
        });

        // ---------- mount ----------

        TR.Run("Test_Mount_Volume", () =>
        {
            Assert.True(VfsManager.RegisterFileSystem(DriverName, driver));
            Assert.True(VfsManager.TryMount(DriverName, "", MountFlags.None, MountPoint, out VfsMount? mount));
            Assert.NotNull(mount);
        });

        TR.Run("Test_Directory_Exists_Roots", () =>
        {
            Assert.True(Directory.Exists("/"), "virtual root should exist");
            Assert.True(Directory.Exists(MountPoint), "mount point should exist");
            Assert.False(Directory.Exists(MountPoint + "/absent"), "missing directory reported as existing");
        });

        TR.Run("Test_Mount_Boundary", () =>
        {
            // "/mntx" must not resolve inside the "/mnt" mount even when
            // "/mnt/x" exists (VfsManager.MountCovers segment-boundary check).
            Directory.CreateDirectory("/mnt/x");
            Assert.False(Directory.Exists("/mntx"), "path outside the mount resolved into it");
            Assert.False(File.Exists("/mntx"));
        });

        // ---------- File basics ----------

        TR.Run("Test_File_WriteAllText_ReadAllText", () =>
        {
            File.WriteAllText("/mnt/hello.txt", "Hello from System.IO\nsecond line");
            Assert.Equal("Hello from System.IO\nsecond line", File.ReadAllText("/mnt/hello.txt"));
        });

        TR.Run("Test_File_Exists", () =>
        {
            Assert.True(File.Exists("/mnt/hello.txt"));
            Assert.False(File.Exists("/mnt/nothing-here.txt"));
            Assert.False(File.Exists(MountPoint), "a directory must not count as a file");
        });

        TR.Run("Test_File_WriteAllBytes_ReadAllBytes", () =>
        {
            byte[] payload = MakePattern(SmallBinaryBytes, 7);
            File.WriteAllBytes("/mnt/data.bin", payload);
            Assert.Equal(payload, File.ReadAllBytes("/mnt/data.bin"));
        });

        TR.Run("Test_File_AppendAllText", () =>
        {
            File.WriteAllText("/mnt/append.txt", "abc");
            File.AppendAllText("/mnt/append.txt", "def");
            Assert.Equal("abcdef", File.ReadAllText("/mnt/append.txt"));
        });

        TR.Run("Test_File_WriteAllLines_ReadAllLines", () =>
        {
            string[] lines = ["alpha", "beta", "gamma"];
            File.WriteAllLines("/mnt/lines.txt", lines);
            string[] readBack = File.ReadAllLines("/mnt/lines.txt");
            Assert.Equal(3, readBack.Length);
            Assert.Equal("alpha", readBack[0]);
            Assert.Equal("beta", readBack[1]);
            Assert.Equal("gamma", readBack[2]);
        });

        // ---------- File copy/move/delete ----------

        TR.Run("Test_File_Copy", () =>
        {
            Directory.CreateDirectory("/mnt/copy");
            File.WriteAllText("/mnt/copy/src.txt", "copy me");
            File.Copy("/mnt/copy/src.txt", "/mnt/copy/dst.txt");
            Assert.True(File.Exists("/mnt/copy/src.txt"), "source must survive a copy");
            Assert.Equal("copy me", File.ReadAllText("/mnt/copy/dst.txt"));
        });

        TR.Run("Test_File_Copy_Overwrite", () =>
        {
            File.WriteAllText("/mnt/copy/replaced.txt", "old content that is longer");
            File.Copy("/mnt/copy/src.txt", "/mnt/copy/replaced.txt", overwrite: true);
            Assert.Equal("copy me", File.ReadAllText("/mnt/copy/replaced.txt"));
        });

        TR.Run("Test_File_Copy_OntoExisting_Throws", () =>
        {
            Assert.True(
                CopyOntoExistingThrows("/mnt/copy/src.txt", "/mnt/copy/dst.txt"),
                "File.Copy without overwrite must throw IOException on an existing destination");
        });

        TR.Run("Test_File_Move", () =>
        {
            Directory.CreateDirectory("/mnt/move");
            File.WriteAllText("/mnt/move/src.txt", "move me");
            File.Move("/mnt/move/src.txt", "/mnt/move/moved.txt");
            Assert.False(File.Exists("/mnt/move/src.txt"));
            Assert.Equal("move me", File.ReadAllText("/mnt/move/moved.txt"));
        });

        TR.Run("Test_File_Move_OntoExisting_Throws", () =>
        {
            File.WriteAllText("/mnt/move/a.txt", "content a");
            File.WriteAllText("/mnt/move/b.txt", "content b");
            Assert.True(
                MoveOntoExistingThrows("/mnt/move/a.txt", "/mnt/move/b.txt"),
                "File.Move must throw IOException when the destination exists");
            Assert.Equal("content b", File.ReadAllText("/mnt/move/b.txt"));
        });

        TR.Run("Test_File_Delete", () =>
        {
            File.WriteAllText("/mnt/delete-me.txt", "x");
            File.Delete("/mnt/delete-me.txt");
            Assert.False(File.Exists("/mnt/delete-me.txt"));
            Assert.True(
                DeleteMissingFileDoesNotThrow("/mnt/delete-me.txt"),
                "File.Delete on a missing file must be a silent no-op");
        });

        TR.Run("Test_File_Open_Missing_Throws", () =>
        {
            Assert.True(
                OpenMissingThrowsFileNotFound("/mnt/no-such-file.txt"),
                "File.Open(FileMode.Open) on a missing file must throw FileNotFoundException");
        });

        TR.Run("Test_File_Write_MissingDirectory_Throws", () =>
        {
            Assert.True(
                WriteInMissingDirectoryThrows("/mnt/absentdir/file.txt"),
                "writing under a missing directory must throw DirectoryNotFoundException");
        });

        // ---------- FileStream ----------

        TR.Run("Test_FileStream_Write_Read_Seek", () =>
        {
            Directory.CreateDirectory("/mnt/fs");
            byte[] payload = MakePattern(StreamPayloadBytes, 3);
            using (FileStream stream = new("/mnt/fs/stream.bin", FileMode.Create, FileAccess.ReadWrite))
            {
                stream.Write(payload, 0, payload.Length);
                Assert.Equal((long)StreamPayloadBytes, stream.Length);
                Assert.Equal((long)StreamPayloadBytes, stream.Position);

                stream.Seek(0, SeekOrigin.Begin);
                Assert.Equal(payload[0], (byte)stream.ReadByte());

                stream.Seek(99, SeekOrigin.Begin);
                Assert.Equal(payload[99], (byte)stream.ReadByte());

                stream.Seek(-1, SeekOrigin.End);
                Assert.Equal(payload[StreamPayloadBytes - 1], (byte)stream.ReadByte());
            }
        });

        TR.Run("Test_FileStream_CreateNew_Existing_Throws", () =>
        {
            Assert.True(
                CreateNewOnExistingThrows("/mnt/fs/stream.bin"),
                "FileMode.CreateNew on an existing file must throw IOException");
        });

        TR.Run("Test_FileStream_Truncate", () =>
        {
            File.WriteAllBytes("/mnt/fs/trunc.bin", MakePattern(100, 5));
            using (FileStream stream = new("/mnt/fs/trunc.bin", FileMode.Truncate, FileAccess.Write))
            {
                Assert.Equal(0L, stream.Length);
                stream.Write([1, 2, 3], 0, 3);
            }

            byte[] after = File.ReadAllBytes("/mnt/fs/trunc.bin");
            Assert.Equal(3, after.Length);
            Assert.Equal((byte)1, after[0]);
            Assert.Equal((byte)3, after[2]);
        });

        TR.Run("Test_FileStream_Append", () =>
        {
            File.WriteAllBytes("/mnt/fs/append.bin", [0x41, 0x42]);
            using (FileStream stream = new("/mnt/fs/append.bin", FileMode.Append, FileAccess.Write))
            {
                stream.Write([0x43, 0x44], 0, 2);
            }

            byte[] combined = File.ReadAllBytes("/mnt/fs/append.bin");
            Assert.Equal(new byte[] { 0x41, 0x42, 0x43, 0x44 }, combined);
        });

        TR.Run("Test_FileStream_SetLength", () =>
        {
            using (FileStream stream = new("/mnt/fs/setlen.bin", FileMode.Create, FileAccess.ReadWrite))
            {
                stream.Write(MakePattern(16, 0xAA), 0, 16);

                stream.SetLength(GrownLength);
                Assert.Equal((long)GrownLength, stream.Length);
                stream.Seek(GrowProbeOffset, SeekOrigin.Begin);
                Assert.Equal(0, stream.ReadByte());

                stream.SetLength(ShrunkLength);
                Assert.Equal((long)ShrunkLength, stream.Length);
            }

            Assert.Equal(ShrunkLength, File.ReadAllBytes("/mnt/fs/setlen.bin").Length);
        });

        TR.Run("Test_FileStream_Seek_Past_End_Zero_Gap", () =>
        {
            using (FileStream stream = new("/mnt/fs/hole.bin", FileMode.Create, FileAccess.ReadWrite))
            {
                stream.Write([9, 9, 9, 9], 0, 4);
                stream.Seek(HoleWriteOffset, SeekOrigin.Begin);
                stream.Write([1, 2, 3, 4], 0, 4);
                Assert.Equal((long)(HoleWriteOffset + 4), stream.Length);

                stream.Seek(HoleProbeOffset, SeekOrigin.Begin);
                Assert.Equal(0, stream.ReadByte());
            }
        });

        TR.Run("Test_FileStream_MultiCluster_File", () =>
        {
            byte[] payload = MakePattern(MultiClusterBytes, 11);
            File.WriteAllBytes("/mnt/fs/big.bin", payload);
            Assert.Equal(payload, File.ReadAllBytes("/mnt/fs/big.bin"));
        });

        // ---------- StreamWriter / StreamReader ----------

        TR.Run("Test_StreamWriter_StreamReader", () =>
        {
            Directory.CreateDirectory("/mnt/stream");
            using (StreamWriter writer = new("/mnt/stream/log.txt"))
            {
                writer.WriteLine("first");
                writer.WriteLine("second");
                writer.Write("third");
            }

            using (StreamReader reader = new("/mnt/stream/log.txt"))
            {
                Assert.True(string.Equals("first", reader.ReadLine(), StringComparison.Ordinal));
                Assert.True(string.Equals("second", reader.ReadLine(), StringComparison.Ordinal));
                Assert.True(string.Equals("third", reader.ReadLine(), StringComparison.Ordinal));
                Assert.Null(reader.ReadLine());
            }
        });

        // ---------- Directory ----------

        TR.Run("Test_Directory_Create_Nested", () =>
        {
            DirectoryInfo created = Directory.CreateDirectory("/mnt/tree/a/b/c");
            Assert.True(created.Exists);
            Assert.True(Directory.Exists("/mnt/tree/a"));
            Assert.True(Directory.Exists("/mnt/tree/a/b"));
            Assert.True(Directory.Exists("/mnt/tree/a/b/c"));
        });

        TR.Run("Test_Directory_GetFiles", () =>
        {
            Directory.CreateDirectory("/mnt/list/sub");
            File.WriteAllText("/mnt/list/a.txt", "a");
            File.WriteAllText("/mnt/list/b.txt", "b");
            File.WriteAllText("/mnt/list/c.txt", "c");

            string[] files = Directory.GetFiles("/mnt/list");
            Assert.Equal(3, files.Length);
            Assert.True(ContainsString(files, "/mnt/list/a.txt"), "GetFiles must return full paths");
            Assert.True(ContainsString(files, "/mnt/list/b.txt"));
            Assert.True(ContainsString(files, "/mnt/list/c.txt"));
        });

        TR.Run("Test_Directory_GetDirectories", () =>
        {
            string[] directories = Directory.GetDirectories("/mnt/list");
            Assert.Equal(1, directories.Length);
            Assert.True(ContainsString(directories, "/mnt/list/sub"));
        });

        TR.Run("Test_Directory_Enumerate_Pattern", () =>
        {
            Directory.CreateDirectory("/mnt/pat");
            File.WriteAllText("/mnt/pat/x.txt", "x");
            File.WriteAllText("/mnt/pat/y.txt", "y");
            File.WriteAllText("/mnt/pat/z.bin", "z");

            string[] matches = Directory.GetFiles("/mnt/pat", "*.txt");
            Assert.Equal(2, matches.Length);
            Assert.True(ContainsString(matches, "/mnt/pat/x.txt"));
            Assert.True(ContainsString(matches, "/mnt/pat/y.txt"));
        });

        TR.Run("Test_Directory_Delete_NonEmpty_Throws", () =>
        {
            Assert.True(
                DeleteNonEmptyDirectoryThrows("/mnt/list"),
                "non-recursive Directory.Delete on a non-empty directory must throw IOException");
            Assert.True(Directory.Exists("/mnt/list"));
        });

        TR.Run("Test_Directory_Delete_Recursive", () =>
        {
            Directory.Delete("/mnt/tree", recursive: true);
            Assert.False(Directory.Exists("/mnt/tree"));
        });

        TR.Run("Test_Directory_Move", () =>
        {
            Directory.CreateDirectory("/mnt/mv/src");
            File.WriteAllText("/mnt/mv/src/inner.txt", "inside");
            Directory.Move("/mnt/mv/src", "/mnt/mv/dst");
            Assert.False(Directory.Exists("/mnt/mv/src"));
            Assert.True(Directory.Exists("/mnt/mv/dst"));
            Assert.Equal("inside", File.ReadAllText("/mnt/mv/dst/inner.txt"));
        });

        TR.Run("Test_Directory_Root_Listing", () =>
        {
            string[] roots = Directory.GetDirectories("/");
            Assert.True(roots.Length >= 1, "root listing should surface the mount points");
            Assert.True(ContainsString(roots, MountPoint));
        });

        // ---------- FileInfo / DirectoryInfo ----------

        TR.Run("Test_FileInfo_Properties", () =>
        {
            Directory.CreateDirectory("/mnt/info");
            File.WriteAllBytes("/mnt/info/data.bin", MakePattern(1234, 9));

            FileInfo info = new("/mnt/info/data.bin");
            Assert.True(info.Exists);
            Assert.Equal(1234L, info.Length);
            Assert.True(string.Equals("data.bin", info.Name, StringComparison.Ordinal));
            Assert.True(string.Equals(".bin", info.Extension, StringComparison.Ordinal));

            info.Delete();
            Assert.False(File.Exists("/mnt/info/data.bin"));
        });

        TR.Run("Test_DirectoryInfo_Enumerate", () =>
        {
            DirectoryInfo info = Directory.CreateDirectory("/mnt/info2");
            File.WriteAllText("/mnt/info2/f1.txt", "1");
            File.WriteAllText("/mnt/info2/f2.txt", "2");
            Directory.CreateDirectory("/mnt/info2/nested");

            FileInfo[] files = info.GetFiles();
            DirectoryInfo[] directories = info.GetDirectories();
            Assert.Equal(2, files.Length);
            Assert.Equal(1, directories.Length);
            Assert.True(string.Equals("nested", directories[0].Name, StringComparison.Ordinal));
        });

        // ---------- attributes ----------

        TR.Run("Test_File_Attributes", () =>
        {
            Directory.CreateDirectory("/mnt/attr");
            File.WriteAllText("/mnt/attr/ro.txt", "x");

            Assert.True((File.GetAttributes(MountPoint) & FileAttributes.Directory) != 0);
            Assert.True((File.GetAttributes("/mnt/attr/ro.txt") & FileAttributes.Directory) == 0);

            File.SetAttributes("/mnt/attr/ro.txt", FileAttributes.ReadOnly);
            Assert.True((File.GetAttributes("/mnt/attr/ro.txt") & FileAttributes.ReadOnly) != 0,
                "ReadOnly must map onto the FAT read-only attribute");

            File.SetAttributes("/mnt/attr/ro.txt", FileAttributes.Normal);
            Assert.True((File.GetAttributes("/mnt/attr/ro.txt") & FileAttributes.ReadOnly) == 0);
        });

        // ---------- current directory / relative paths ----------

        TR.Run("Test_CurrentDirectory_Relative_Paths", () =>
        {
            Assert.True(string.Equals("/", Directory.GetCurrentDirectory(), StringComparison.Ordinal));

            Directory.CreateDirectory("/mnt/cwd");
            Directory.SetCurrentDirectory("/mnt/cwd");
            File.WriteAllText("rel.txt", "relative");
            Assert.True(File.Exists("/mnt/cwd/rel.txt"), "relative paths must resolve against the current directory");
            Assert.True(string.Equals("/mnt/cwd/x.txt", Path.GetFullPath("x.txt"), StringComparison.Ordinal));
            Assert.True(string.Equals("/mnt/cwd/y.txt", Path.GetFullPath("sub/../y.txt"), StringComparison.Ordinal));

            Directory.SetCurrentDirectory("/");
        });

        // ---------- read-only mount ----------

        TR.Run("Test_ReadOnlyMount_RefusesMutations", () =>
        {
            // The flag the mount was made with is enforced by the VFS and the
            // plug, whatever the driver can do: a FAT volume mounted
            // read-only answers EROFS, which the BCL reports as a plain
            // IOException ("Read-only file system").
            Directory.CreateDirectory("/mnt/ro");
            File.WriteAllText("/mnt/ro/keep.txt", "keep");
            Assert.True(VfsManager.TryMount(DriverName, "", MountFlags.ReadOnly, ReadOnlyMountPoint, out VfsMount? mount));
            Assert.True(mount is not null && mount.IsReadOnly, "the mount must report read-only");
            Assert.Equal("keep", File.ReadAllText("/ro/ro/keep.txt"));
            Assert.True(WriteThrowsIOException("/ro/ro/new.txt"), "File.WriteAllText on a read-only mount must throw IOException");
            Assert.True(DeleteThrowsIOException("/ro/ro/keep.txt"), "File.Delete on a read-only mount must throw IOException");
            Assert.True(CreateDirectoryThrowsIOException("/ro/ro/sub"), "Directory.CreateDirectory on a read-only mount must throw IOException");
            Assert.True(File.Exists("/ro/ro/keep.txt"), "the file must survive the refused delete");
            Assert.False(VfsManager.TryCreateFile("/ro/ro/direct.txt", VfsMode.OwnerRead), "VfsManager.TryCreateFile must refuse a read-only mount");
        });

        TR.Run("Test_ReadOnlyMount_OtherMountStillWrites", () =>
        {
            // The flag is per mount: the same volume through its read-write
            // mount point still takes writes, and the read-only one sees them.
            File.WriteAllText("/mnt/ro/written.txt", "through rw");
            Assert.Equal("through rw", File.ReadAllText("/ro/ro/written.txt"));
            File.Delete("/mnt/ro/written.txt");
            Assert.False(File.Exists("/ro/ro/written.txt"));
            Assert.True(VfsManager.TryUnmount(ReadOnlyMountPoint));
        });

        // ---------- compressed streams ----------
        // The BCL's DeflateStream, ZLibStream and GZipStream, unmodified, over
        // the Interop.ZLib plug in Cosmos.Kernel.Plugs; the data comes from
        // the host's zlib (CompressionFixtures).

        byte[] firstPayload = CompressionFixtures.Payload(CompressionFixtures.FirstLines, 0);
        byte[] secondPayload = CompressionFixtures.Payload(CompressionFixtures.SecondLines, CompressionFixtures.SecondSalt);

        TR.Run("Test_DeflateStream_Decompress", () =>
        {
            using DeflateStream stream = new(new MemoryStream(Convert.FromBase64String(CompressionFixtures.RawBase64)),
                CompressionMode.Decompress);
            Assert.Equal(firstPayload, ReadAll(stream, 4096));
        });

        TR.Run("Test_ZLibStream_Decompress_SmallPieces", () =>
        {
            // The 676 bytes of zlib data arrive 7 at a time and the output is
            // read 100 bytes at a time, so the inflater runs out of input 97
            // times and fills the caller's buffer 368 times, with bytes held
            // across the stops.
            byte[] data = Convert.FromBase64String(CompressionFixtures.ZLibBase64);
            using ZLibStream stream = new(new TrickleStream(data, 7), CompressionMode.Decompress);
            Assert.Equal(firstPayload, ReadAll(stream, 100));
        });

        TR.Run("Test_GZipStream_File_TwoMembers", () =>
        {
            // A .gz file of two members, as `cat a.gz b.gz` makes, read back
            // from the FAT volume: GZipStream starts the second member from
            // the bytes the inflater leaves after the first one's trailer.
            // The reading code is the gzip listing in filesystem.md's
            // Compressed files section, word for word, after its using
            // directive.
            File.WriteAllBytes("/mnt/members.gz", Convert.FromBase64String(CompressionFixtures.GZipTwoMembersBase64));
            using FileStream file = File.OpenRead("/mnt/members.gz");
            using GZipStream gzip = new(file, CompressionMode.Decompress);
            using StreamReader reader = new(gzip);
            string text = reader.ReadToEnd();
            Assert.Equal(Encoding.ASCII.GetString(firstPayload) + Encoding.ASCII.GetString(secondPayload), text);
        });

        TR.Run("Test_GZipStream_BadCrc_Throws", () =>
        {
            // One bit of the second member's CRC-32 flipped: the trailer
            // check fails and the BCL reports InvalidDataException.
            byte[] data = Convert.FromBase64String(CompressionFixtures.GZipTwoMembersBase64);
            data[data.Length - 8] ^= 0x01;
            GZipStream stream = new(new MemoryStream(data), CompressionMode.Decompress);
            Assert.True(ReadThrowsInvalidData(stream), "a wrong CRC-32 must raise InvalidDataException");
        });

        TR.Run("Test_DeflateStream_InvalidData_Throws", () =>
        {
            // A first block of the reserved type 3: SharpZipLib throws, the
            // inflater turns that into zlib's data error, and the BCL reports
            // InvalidDataException.
            DeflateStream stream = new(new MemoryStream([0x07]), CompressionMode.Decompress);
            Assert.True(ReadThrowsInvalidData(stream), "invalid DEFLATE data must raise InvalidDataException");
        });

        TR.Run("Test_GZipStream_Truncated_ReadsShort", () =>
        {
            // A .gz cut after 300 of its bytes, as an interrupted download
            // leaves it: the read ends where the data ends, with no exception
            // and no checksum checked.
            byte[] data = Convert.FromBase64String(CompressionFixtures.GZipTwoMembersBase64).AsSpan(0, 300).ToArray();
            byte[]? output = ReadGZipOrNull(data);
            Assert.True(output is not null, "a truncated .gz must read without an exception");
            Assert.True(output!.Length > 0 && output.Length < firstPayload.Length, "the read must stop inside the first member");
            Assert.True(firstPayload.AsSpan().StartsWith(output), "what was read must be the start of the payload");
        });

        TR.Run("Test_DeflateStream_Compress_NotSupported", () =>
        {
            // Compression is not provided: the stream's constructor fails with
            // the BCL's IOException around the plug's PlatformNotSupportedException.
            Assert.True(CompressThrowsNotSupported(), "compressing must raise IOException wrapping PlatformNotSupportedException");
        });

        byte[] storedEntry = CompressionFixtures.Payload(CompressionFixtures.ZipStoredLines, 0);

        TR.Run("Test_ZipArchive_Read_StoredAndDeflated", () =>
        {
            // The BCL's ZipArchive over a stream, on an archive of Python's
            // zipfile: one entry stored, one deflated, each read 100 bytes
            // at a time. .NET 11 checks the CRC-32 of every entry it reads,
            // through the plug's crc32, and reports a wrong one as
            // InvalidDataException; .NET 10 checks none.
            using ZipArchive archive = OpenZip();
            Assert.Equal(storedEntry, ReadZipEntry(archive, "stored.txt"));
            Assert.Equal(firstPayload, ReadZipEntry(archive, "deflated.txt"));
        });

        TR.Run("Test_ZipArchive_ExtractToDirectory", () =>
        {
            // Nothing to overwrite, so no temporary file is made; the kernel
            // still links the code that makes one.
            using ZipArchive archive = OpenZip();
            archive.ExtractToDirectory("/mnt/unzipped");
            Assert.Equal(storedEntry, File.ReadAllBytes("/mnt/unzipped/stored.txt"));
            Assert.Equal(firstPayload, File.ReadAllBytes("/mnt/unzipped/deflated.txt"));
        });

        TR.Run("Test_GetTempFileName", () =>
        {
            string first = Path.GetTempFileName();
            string second = Path.GetTempFileName();
            Assert.True(first.StartsWith("/tmp/tmp", StringComparison.Ordinal) && first.EndsWith(".tmp", StringComparison.Ordinal), first);
            Assert.False(first.Contains("XXXXXX", StringComparison.Ordinal), "the template's six X should be replaced");
            Assert.False(string.Equals(first, second, StringComparison.OrdinalIgnoreCase), "two temporary files should have two names");
            Assert.Equal(0L, new FileInfo(first).Length);
            Assert.Equal(2, Directory.GetFiles(TemporaryDirectory).Length);
            File.Delete(first);
            File.Delete(second);
        });

        TR.Run("Test_TemporaryDirectory_MoveAcrossMounts", () =>
        {
            // rename(2) refuses to cross mounts, and File.Move then copies.
            byte[] payload = MakePattern(SmallBinaryBytes, 11);
            File.WriteAllBytes("/mnt/crossing.bin", payload);
            File.Move("/mnt/crossing.bin", "/tmp/crossing.bin");
            Assert.False(File.Exists("/mnt/crossing.bin"));
            File.Move("/tmp/crossing.bin", "/mnt/crossed.bin");
            Assert.False(File.Exists("/tmp/crossing.bin"));
            Assert.Equal(payload, File.ReadAllBytes("/mnt/crossed.bin"));
        });

        TR.Run("Test_TemporaryDirectory_MountCoversIt", () =>
        {
            // A volume mounted on /tmp takes its place until it is
            // unmounted, and one mounted on / brings its own /tmp or none.
            File.WriteAllText("/tmp/ram.txt", "in RAM");
            Assert.True(VfsManager.TryMount(DriverName, "", MountFlags.None, TemporaryDirectory, out VfsMount? _));
            Assert.False(File.Exists("/tmp/ram.txt"), "the volume hides the files in RAM");
            File.WriteAllText("/tmp/volume.txt", "on the volume");
            Assert.True(VfsManager.TryUnmount(TemporaryDirectory));
            Assert.Equal("on the volume", File.ReadAllText("/mnt/volume.txt"));
            Assert.Equal("in RAM", File.ReadAllText("/tmp/ram.txt"));

            Assert.True(VfsManager.TryMount(DriverName, "", MountFlags.None, "/", out VfsMount? _));
            Assert.True(TempFileThrowsDirectoryNotFound(), "with no /tmp on the root volume, GetTempFileName should raise DirectoryNotFoundException");
            Directory.CreateDirectory(TemporaryDirectory);
            File.Delete(Path.GetTempFileName());
            Directory.Delete(TemporaryDirectory);
            Assert.True(VfsManager.TryUnmount("/"));
            File.Delete("/tmp/ram.txt");
        });

        TR.Run("Test_ZipArchive_ExtractToDirectory_Overwrite", () =>
        {
            // .NET 11 extracts over a file that exists through a temporary one
            // in /tmp that it moves there at the end; .NET 10 writes into the
            // file. The old content is the longer one.
            File.WriteAllBytes("/mnt/unzipped/stored.txt", MakePattern(SmallBinaryBytes, 9));
            using ZipArchive archive = OpenZip();
            archive.ExtractToDirectory("/mnt/unzipped", overwriteFiles: true);
            Assert.Equal(storedEntry, File.ReadAllBytes("/mnt/unzipped/stored.txt"));
            Assert.Equal(firstPayload, File.ReadAllBytes("/mnt/unzipped/deflated.txt"));
            Assert.Equal(0, Directory.GetFiles(TemporaryDirectory).Length);
        });

        // The BCL's BrotliStream and BrotliDecoder, unmodified, over the
        // Interop.Brotli plug; the data comes from the host's Brotli encoder.

        byte[] prose = CompressionFixtures.Prose(CompressionFixtures.ProseWords);

        TR.Run("Test_BrotliStream_File", () =>
        {
            // A .br file in font mode at quality 11, as in a WOFF2 font, read
            // back from the FAT volume. The reading code is the Brotli listing in
            // filesystem.md's Compressed files section, word for word, after
            // its using directive.
            File.WriteAllBytes("/mnt/prose.br", Convert.FromBase64String(CompressionFixtures.BrotliProseBase64));
            using FileStream file = File.OpenRead("/mnt/prose.br");
            using BrotliStream brotli = new(file, CompressionMode.Decompress);
            using StreamReader reader = new(brotli);
            string text = reader.ReadToEnd();
            Assert.Equal(Encoding.ASCII.GetString(prose), text);
        });

        TR.Run("Test_BrotliStream_Decompress_SmallPieces", () =>
        {
            // The 568 bytes arrive 7 at a time and the output is read 100
            // bytes at a time, across a flush, a metadata block and a 4 KiB
            // window that wraps eleven times.
            byte[] data = Convert.FromBase64String(CompressionFixtures.BrotliTwoPartsBase64);
            using BrotliStream stream = new(new TrickleStream(data, 7), CompressionMode.Decompress);
            byte[] expected = new byte[firstPayload.Length + secondPayload.Length];
            firstPayload.CopyTo(expected, 0);
            secondPayload.CopyTo(expected, firstPayload.Length);
            Assert.Equal(expected, ReadAll(stream, 100));
        });

        TR.Run("Test_BrotliDecoder_TryDecompress", () =>
        {
            // The one-shot path: the whole stream into a buffer of the exact
            // size, then into one a byte short, which must fail.
            byte[] data = Convert.FromBase64String(CompressionFixtures.BrotliProseBase64);
            byte[] output = new byte[prose.Length];
            Assert.True(BrotliDecoder.TryDecompress(data, output, out int written), "decoding into an exact buffer");
            Assert.Equal(prose.Length, written);
            Assert.Equal(prose, output);
            Assert.False(BrotliDecoder.TryDecompress(data, output.AsSpan(0, prose.Length - 1), out _),
                "decoding into a buffer a byte short must fail");
        });

        TR.Run("Test_BrotliStream_InvalidData_Throws", () =>
        {
            // One bit flipped halfway through the stream, which the host's
            // decoder rejects too: BrotliStream reports InvalidOperationException.
            byte[] data = Convert.FromBase64String(CompressionFixtures.BrotliProseBase64);
            data[CompressionFixtures.BrotliInvalidByte] ^= CompressionFixtures.BrotliInvalidMask;
            BrotliStream stream = new(new MemoryStream(data), CompressionMode.Decompress);
            Assert.True(ReadThrowsInvalidOperation(stream), "invalid Brotli data must raise InvalidOperationException");
        });

        TR.Run("Test_BrotliStream_Compress_NotSupported", () =>
        {
            // Compression is not provided: every way of creating an encoder
            // raises the plug's PlatformNotSupportedException, a stream as
            // soon as it is created. The size bound needs no encoder and
            // still answers as on the host.
            Assert.True(ThrowsNotSupported(() => new BrotliStream(new MemoryStream(), CompressionMode.Compress).Dispose()),
                "a BrotliStream opened with CompressionMode.Compress must raise PlatformNotSupportedException");
            Assert.True(ThrowsNotSupported(() => new BrotliStream(new MemoryStream(), CompressionLevel.Fastest).Dispose()),
                "a BrotliStream opened with a CompressionLevel must raise PlatformNotSupportedException");
            Assert.True(ThrowsNotSupported(() => new BrotliStream(new MemoryStream(), new BrotliCompressionOptions()).Dispose()),
                "a BrotliStream opened with BrotliCompressionOptions must raise PlatformNotSupportedException");
            Assert.True(ThrowsNotSupported(() => new BrotliEncoder(5, 22).Dispose()),
                "new BrotliEncoder(quality, window) must raise PlatformNotSupportedException");
            Assert.True(ThrowsNotSupported(() => BrotliEncoder.TryCompress(prose, new byte[prose.Length], out _)),
                "BrotliEncoder.TryCompress must raise PlatformNotSupportedException");
            Assert.Equal(1006, BrotliEncoder.GetMaxCompressedLength(1000));
        });

        // ---------- Environment.GetFolderPath ----------
        // It checks a folder with access(2), which the Interop.Sys plug answers
        // from the VFS: a folder that exists is given back, a missing one is an
        // empty string unless it is asked for without the check, or created.
        // Its fixed folders are under /usr/share: the test volume is mounted
        // on /usr for the cell.

        TR.Run("Test_GetFolderPath_ChecksAccess", () =>
        {
            const string Usr = "/usr";
            Assert.Equal(string.Empty, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            Assert.Equal("/usr/share", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.DoNotVerify));
            Assert.True(VfsManager.TryMount(DriverName, "", MountFlags.None, Usr, out VfsMount? _));
            Directory.CreateDirectory("/usr/share");
            Assert.Equal("/usr/share", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            Assert.Equal(string.Empty, Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates));
            Assert.Equal("/usr/share/templates", Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates, Environment.SpecialFolderOption.Create));
            Assert.True(Directory.Exists("/mnt/share/templates"), "the folder asked for is created on the volume");
            Directory.Delete("/usr/share", true);
            Assert.True(VfsManager.TryUnmount(Usr));
        });

        // ---------- memory-mapped files ----------
        // The BCL's MemoryMappedFile over the mapping members of the
        // Interop.Sys plug. The shared views of a file look into one block of
        // memory there, so views at one offset have the same address, and
        // munmap and msync are given that address with a length.

        TR.Run("Test_MemoryMappedFile_ReadOnlyTwinDisposedFirst", () =>
        {
            // A read-write view, then a read-only view of the same range,
            // which goes first: what the first one writes afterwards still
            // has to reach the file.
            const byte Written = 0x6B;
            Directory.CreateDirectory("/mnt/mmf");
            File.WriteAllBytes("/mnt/mmf/twin.bin", new byte[MappedFileBytes]);
            using FileStream stream = new("/mnt/mmf/twin.bin", FileMode.Open, FileAccess.ReadWrite);
            using MemoryMappedFile map = MapFile(stream);
            using (MemoryMappedViewAccessor writer = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite))
            {
                map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read).Dispose();
                writer.Write(MappedByteOffset, Written);
                writer.Flush();
                Assert.Equal(Written, FileByteAt(stream, MappedByteOffset), "Flush writes the view to the file after its read-only twin went");
            }

            Assert.Equal(Written, FileByteAt(stream, MappedByteOffset), "the view's byte is on the file once the view is disposed");
        });

        TR.Run("Test_MemoryMappedFile_PageViewBesideWholeFileReader", () =>
        {
            // A page file: a read-only view of the whole file, open for as
            // long as the map, and a page written through a view of its own,
            // flushed and disposed. Page 0 starts where the reader does.
            File.WriteAllBytes("/mnt/mmf/pages.bin", new byte[MappedFileBytes]);
            using FileStream stream = new("/mnt/mmf/pages.bin", FileMode.Open, FileAccess.ReadWrite);
            using MemoryMappedFile map = MapFile(stream);
            using MemoryMappedViewAccessor reader = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte[] page = MakePattern(MappedPageBytes, 33);
            using (MemoryMappedViewAccessor writer = map.CreateViewAccessor(0, MappedPageBytes, MemoryMappedFileAccess.Write))
            {
                writer.WriteArray(0, page, 0, page.Length);
                writer.Flush();
                Assert.Equal(page[MappedByteOffset], FileByteAt(stream, MappedByteOffset), "the page reaches the file at Flush");
            }

            Assert.Equal(page[MappedByteOffset], FileByteAt(stream, MappedByteOffset), "the page is on the file once its view is disposed");
            Assert.Equal(page[MappedByteOffset], reader.ReadByte(MappedByteOffset), "the reader shows the page");
        });

        TR.Run("Test_MemoryMappedFile_LargerViewAfterSmaller", () =>
        {
            // The BCL keeps the address mmap gave a view, so the block
            // behind a file's views cannot move when a later view reaches
            // further than the first one did.
            const byte Written = 0xA5;
            File.WriteAllBytes("/mnt/mmf/larger.bin", new byte[MappedFileBytes]);
            using FileStream stream = new("/mnt/mmf/larger.bin", FileMode.Open, FileAccess.ReadWrite);
            using MemoryMappedFile map = MapFile(stream);
            MemoryMappedViewAccessor small = map.CreateViewAccessor(0, MappedPageBytes);
            MemoryMappedViewAccessor large = map.CreateViewAccessor(0, MappedFileBytes);
            large.Write(MappedByteOffset, Written);
            Assert.Equal(Written, small.ReadByte(MappedByteOffset), "the first view sees a write made through the larger one");
            Assert.True(DoesNotThrow(large.Dispose), "the larger view is flushed and unmapped");
            Assert.True(DoesNotThrow(small.Dispose), "the first view is flushed and unmapped");
            Assert.Equal(Written, FileByteAt(stream, MappedByteOffset), "the byte is on the file");
        });

        TR.Run("Test_MemoryMappedFile_GrownFile_ViewRefused", () =>
        {
            // Without virtual memory the block cannot grow under an open
            // view. A view past it, of a file that grew meanwhile, is
            // refused where .NET on Linux maps it, and the open view stays
            // valid.
            const byte Written = 0x2E;
            File.WriteAllBytes("/mnt/mmf/grown.bin", new byte[MappedPageBytes]);
            using FileStream stream = new("/mnt/mmf/grown.bin", FileMode.Open, FileAccess.ReadWrite);
            using MemoryMappedFile map = MapFile(stream);
            MemoryMappedViewAccessor view = map.CreateViewAccessor();
            view.Write(MappedByteOffset, Written);
            stream.SetLength(MappedFileBytes);
            using MemoryMappedFile grown = MapFile(stream);
            Assert.True(ViewRefusal(grown) is IOException, "a view past the block is refused with IOException");
            Assert.Equal(Written, view.ReadByte(MappedByteOffset), "the open view still holds its byte");
            Assert.True(DoesNotThrow(view.Dispose), "the open view is flushed and unmapped");
            Assert.Equal(Written, FileByteAt(stream, MappedByteOffset), "its byte is on the file");
        });

        TR.Run("Test_MemoryMappedFile_WriterAfterReadOnlyOpen", () =>
        {
            // Two opens of one file share its mapped bytes, and each view
            // writes back through the open it was mapped from: here the
            // file is mapped through a read-only open before the writer's.
            const byte Written = 0x4D;
            File.WriteAllBytes("/mnt/mmf/opens.bin", new byte[MappedFileBytes]);
            using FileStream readOnly = new("/mnt/mmf/opens.bin", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using FileStream readWrite = new("/mnt/mmf/opens.bin", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            using MemoryMappedFile readerMap = MapFile(readOnly, MemoryMappedFileAccess.Read);
            using MemoryMappedViewAccessor reader = readerMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            using MemoryMappedFile writerMap = MapFile(readWrite);
            MemoryMappedViewAccessor writer = writerMap.CreateViewAccessor();
            writer.Write(MappedByteOffset, Written);
            Assert.True(DoesNotThrow(writer.Flush), "the writer's Flush goes through its own open");
            Assert.Equal(Written, FileByteAt(readWrite, MappedByteOffset), "the writer's byte reaches the file");
            Assert.Equal(Written, reader.ReadByte(MappedByteOffset), "the reader's view shows it");
            Assert.True(DoesNotThrow(writer.Dispose), "the writer's view is flushed and unmapped");
        });

        TR.Run("Test_MemoryMappedFile_WritableViewOfReadOnlyOpen_Refused", () =>
        {
            // mmap refuses a writable shared view of a descriptor that is
            // not open for writing, and the BCL reports it when the view is
            // made, not at its first Flush.
            File.WriteAllBytes("/mnt/mmf/readonly.bin", new byte[MappedFileBytes]);
            using FileStream readOnly = new("/mnt/mmf/readonly.bin", FileMode.Open, FileAccess.Read);
            using MemoryMappedFile map = MapFile(readOnly);
            Assert.True(ViewRefusal(map) is UnauthorizedAccessException, "a writable view of a read-only open is refused with UnauthorizedAccessException");
        });

        TR.Finish();

        Log.WriteString("\n[Tests Complete - System Halting]\n");
    }

    protected override void Run()
    {
        // All tests ran in BeforeRun; stop the main loop after one iteration.
        Stop();
    }

    protected override void AfterRun()
    {
        // Flush coverage data and signal QEMU to terminate.
        TR.Complete();
        Sys.Power.Halt();
    }

    // ---------- helpers ----------

    private static byte[] MakePattern(int length, byte salt)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 31 + salt) & 0xFF);
        }

        return data;
    }

    private static bool ContainsString(string[] values, string expected)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (string.Equals(values[i], expected, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] ReadAll(Stream stream, int chunk)
    {
        MemoryStream output = new();
        byte[] buffer = new byte[chunk];
        for (int read = stream.Read(buffer, 0, chunk); read > 0; read = stream.Read(buffer, 0, chunk))
        {
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    /// <summary>A map over the whole of an open file, which stays open.</summary>
    private static MemoryMappedFile MapFile(FileStream stream, MemoryMappedFileAccess access = MemoryMappedFileAccess.ReadWrite)
    {
        return MemoryMappedFile.CreateFromFile(stream, null, 0, access, HandleInheritability.None, leaveOpen: true);
    }

    /// <summary>The byte a file holds at an offset, read through its descriptor
    /// so that no view and no stream buffer stands in between; -1 past the end.</summary>
    private static int FileByteAt(FileStream stream, long offset)
    {
        byte[] one = new byte[1];
        return RandomAccess.Read(stream.SafeFileHandle, one, offset) == 1 ? one[0] : -1;
    }

    // Expected-exception probes live in their own methods with a single
    // try/catch each (multiple EH regions per method have misbehaved on
    // arm64; see the Storage suite).

    private static bool ReadThrowsInvalidData(Stream stream)
    {
        try
        {
            using (stream)
            {
                stream.CopyTo(Stream.Null);
            }

            return false;
        }
        catch (Exception e)
        {
            return e is InvalidDataException;
        }
    }

    private static bool ReadThrowsInvalidOperation(Stream stream)
    {
        try
        {
            using (stream)
            {
                stream.CopyTo(Stream.Null);
            }

            return false;
        }
        catch (Exception e)
        {
            return e is InvalidOperationException;
        }
    }

    private static bool ThrowsNotSupported(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception e)
        {
            return e is PlatformNotSupportedException;
        }
    }

    private static byte[]? ReadGZipOrNull(byte[] data)
    {
        try
        {
            using GZipStream stream = new(new MemoryStream(data), CompressionMode.Decompress);
            return ReadAll(stream, 1000);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The bytes of one entry of a zip archive, or none when the
    /// archive has no entry of that name.</summary>
    private static byte[] ReadZipEntry(ZipArchive archive, string name)
    {
        ZipArchiveEntry? entry = archive.GetEntry(name);
        if (entry is null)
        {
            return [];
        }

        using Stream content = entry.Open();
        return ReadAll(content, 100);
    }

    private static ZipArchive OpenZip()
        => new(new MemoryStream(Convert.FromBase64String(CompressionFixtures.ZipBase64)), ZipArchiveMode.Read);

    /// <summary>Deletes /tmp with what it holds, which is refused as it is for a mount
    /// point, before anything in it goes.</summary>
    private static bool DeleteTemporaryDirectoryThrows()
    {
        try
        {
            Directory.Delete(TemporaryDirectory, true);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException;
        }
    }

    private static bool TempFileThrowsDirectoryNotFound()
    {
        try
        {
            Path.GetTempFileName();
            return false;
        }
        catch (Exception e)
        {
            return e is DirectoryNotFoundException;
        }
    }

    private static bool CompressThrowsNotSupported()
    {
        try
        {
            using DeflateStream stream = new(new MemoryStream(), CompressionLevel.Fastest);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e.InnerException is PlatformNotSupportedException;
        }
    }

    private static bool ReadMissingThrowsFileNotFound(string path)
    {
        try
        {
            File.ReadAllText(path);
            return false;
        }
        catch (Exception e)
        {
            return e is FileNotFoundException;
        }
    }

    /// <summary>Creating a file in the virtual root: the parent "directory" exists but
    /// nothing is mounted there, so the plug reports EROFS and the BCL turns
    /// it into a plain IOException ("read-only file system").</summary>
    private static bool WriteThrowsIOException(string path)
    {
        try
        {
            File.WriteAllText(path, "x");
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException;
        }
    }

    private static bool OpenMissingThrowsFileNotFound(string path)
    {
        try
        {
            using FileStream stream = File.Open(path, FileMode.Open);
            return false;
        }
        catch (Exception e)
        {
            return e is FileNotFoundException;
        }
    }

    private static bool ReadInMissingDirectoryThrows(string path)
    {
        try
        {
            File.ReadAllText(path);
            return false;
        }
        catch (Exception e)
        {
            return e is DirectoryNotFoundException;
        }
    }

    private static bool WriteInMissingDirectoryThrows(string path)
    {
        try
        {
            File.WriteAllText(path, "x");
            return false;
        }
        catch (Exception e)
        {
            return e is DirectoryNotFoundException;
        }
    }

    private static bool CopyOntoExistingThrows(string source, string destination)
    {
        try
        {
            File.Copy(source, destination, overwrite: false);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException;
        }
    }

    private static bool MoveOntoExistingThrows(string source, string destination)
    {
        try
        {
            File.Move(source, destination);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException;
        }
    }

    private static bool CreateNewOnExistingThrows(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException;
        }
    }

    private static bool DeleteNonEmptyDirectoryThrows(string path)
    {
        try
        {
            Directory.Delete(path, recursive: false);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e is not DirectoryNotFoundException;
        }
    }

    private static bool DeleteMissingFileDoesNotThrow(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool DeleteThrowsIOException(string path)
    {
        try
        {
            File.Delete(path);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException;
        }
    }

    private static bool CreateDirectoryThrowsIOException(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return false;
        }
        catch (Exception e)
        {
            return e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException;
        }
    }

    private static bool DoesNotThrow(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The exception a view of the whole map is refused with, or
    /// <see langword="null"/> when the view is made. Making the view is all
    /// that is tried here: disposing one that should not exist can throw the
    /// very exception the refusal would.</summary>
    private static Exception? ViewRefusal(MemoryMappedFile map)
    {
        MemoryMappedViewAccessor view;
        try
        {
            view = map.CreateViewAccessor();
        }
        catch (Exception e)
        {
            return e;
        }

        _ = DoesNotThrow(view.Dispose);
        return null;
    }
}
