// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using System.IO;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Processes.Elf;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class Elf64ProcessLoaderTest
{
    private const ulong ImageBase = 0x400000;
    private const ulong StackTop = 0x70000000;
    private const int StackBytes = 8192;
    private const int FileLimit = 65536;
    private static readonly byte[] s_randomBytes = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    private static ElfLoadPolicy Policy(ElfMachine machine = ElfMachine.X64) =>
        new(machine, 0x1000, 0x80000000, 4096, 0x100000);

    private static byte[] Executable(ElfMachine machine = ElfMachine.X64)
    {
        byte[] image = new byte[0x200];
        image[0] = 0x7f; image[1] = (byte)'E'; image[2] = (byte)'L'; image[3] = (byte)'F';
        image[4] = 2; image[5] = 1; image[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(18), (ushort)machine);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(24), ImageBase + 0x100);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(52), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(54), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(64), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(68), 5);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(80), ImageBase);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(96), (ulong)image.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(104), 0x800);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(112), 4096);
        image[0x100] = 0x90;
        return image;
    }

    [Test]
    public void ApprovedDiskImageIsClosedAndIndependentOfBackingBytesBeforePreparation()
    {
        Assert.That(Elf64DiagnosticImage.TryCreate(ImageBase, out byte[] bytes, out _, out _,
            execute: true, syscall: true), Is.True);
        var handle = new TestFile(bytes) { MaxChunk = 23 };
        Assert.That(ElfExecutableFile.Read("/hello.elf", 4096, _ => handle, out byte[]? snapshot),
            Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(handle.DisposeCount, Is.EqualTo(1));
        Assert.That(snapshot, Is.Not.Null);
        bytes[0x100] ^= 1;
        int calls = 0;
        Assert.That(Elf64DiagnosticImage.PrepareApprovedSyscallSnapshot(ImageBase, snapshot!, _ =>
        {
            Assert.That(handle.DisposeCount, Is.EqualTo(1));
            calls++;
            return null; // Deliberately refuse allocation after successful admission.
        }, out var process, out var metadata), Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(process, Is.Null);
        Assert.That(metadata, Is.Null);
        Assert.That(snapshot![0x100], Is.Not.EqualTo(bytes[0x100]));
    }

    [TestCase((ushort)62)]
    [TestCase((ushort)183)]
    public void PathToPreparedProcessUsesOneTransaction(ushort machine)
    {
        var architecture = (ElfMachine)machine;
        byte[] image = Executable(architecture);
        var handle = new TestFile(image) { MaxChunk = 37 };
        var target = new TestTarget { BeforeBegin = () => Assert.That(handle.DisposeCount, Is.EqualTo(1)) };
        int opens = 0;
        ElfLoadStatus status = Elf64ProcessLoader.LoadFromPath("/program.bin", FileLimit, Policy(architecture),
            StackTop, StackBytes, ["program", "argument"], ["LANG=C"], s_randomBytes, target,
            path => { opens++; Assert.That(path, Is.EqualTo("/program.bin")); return handle; }, out var result);

        Assert.That(status, Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(opens, Is.EqualTo(1));
        Assert.That(result.HasValue, Is.True);
        Elf64PreparedProcess process = result!.Value;
        Assert.That(process.Machine, Is.EqualTo(architecture));
        Assert.That(process.EntryPoint, Is.EqualTo(ImageBase + 0x100));
        Assert.That(process.StackPointer % 16, Is.Zero);
        Assert.That(process.MappedBytes, Is.EqualTo(0x3000UL));
        Assert.That(target.Calls, Is.EqualTo(12));
        Assert.That(target.Committed, Is.True);
        Assert.That(target.Rollbacks, Is.Zero);
        Assert.That(target.Guard, Is.EqualTo(process.GuardStart));
        Assert.That(target.GuardBytes, Is.EqualTo(4096UL));
        Assert.That(target.Pages.ContainsKey(process.GuardStart), Is.False);
        Assert.That(target.EntryPoint, Is.EqualTo(process.EntryPoint));
        Assert.That(target.StackPointer, Is.EqualTo(process.StackPointer));
        Assert.That(target.Machine, Is.EqualTo(architecture));
        Assert.That(target.Pages[ImageBase][..image.Length], Is.EqualTo(image));
        Assert.That(target.Pages[ImageBase][image.Length..], Is.All.EqualTo((byte)0));
        Assert.That(target.Permissions[ImageBase], Is.EqualTo(ElfSegmentFlags.Read | ElfSegmentFlags.Execute));
        Assert.That(target.Permissions[process.StackStart], Is.EqualTo(ElfSegmentFlags.Read | ElfSegmentFlags.Write));
        byte[] stack = target.Pages[process.StackStart];
        int offset = checked((int)(process.StackPointer - process.StackStart));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(stack.AsSpan(offset, 8)), Is.EqualTo(2UL));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(9)]
    [TestCase(10)]
    [TestCase(11)]
    [TestCase(12)]
    public void EveryFailedStepRollsBackImageStackGuardAndContext(int failAt)
    {
        var handle = new TestFile(Executable());
        var target = new TestTarget { FailAt = failAt };
        Assert.That(Elf64ProcessLoader.LoadFromPath("/hello.elf", FileLimit, Policy(), StackTop, StackBytes,
            [], [], s_randomBytes, target, _ => handle, out var process), Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(process, Is.Null);
        Assert.That(handle.DisposeCount, Is.EqualTo(1));
        Assert.That(target.Rollbacks, Is.EqualTo(1));
        Assert.That(target.Pages, Is.Empty);
        Assert.That(target.Permissions, Is.Empty);
        Assert.That(target.Guard, Is.Zero);
        Assert.That(target.GuardBytes, Is.Zero);
        Assert.That(target.EntryPoint, Is.Zero);
        Assert.That(target.StackPointer, Is.Zero);
        Assert.That(target.Committed, Is.False);
    }

    [Test]
    public void ExceptionDuringContextStagingRollsBack()
    {
        var target = new TestTarget { ThrowAt = 11 };
        Assert.Throws<InvalidOperationException>(() => Elf64ProcessLoader.LoadSnapshot(Executable(), Policy(),
            StackTop, StackBytes, [], [], s_randomBytes, target, out _));
        Assert.That(target.Rollbacks, Is.EqualTo(1));
        Assert.That(target.Pages, Is.Empty);
        Assert.That(target.EntryPoint, Is.Zero);
    }

    private static void RejectFile(TestFile file, ElfLoadStatus expected, int limit = FileLimit,
        ulong stackTop = StackTop)
    {
        var target = new TestTarget();
        Assert.That(Elf64ProcessLoader.LoadFromPath("/hello.elf", limit, Policy(), stackTop, StackBytes,
            [], [], s_randomBytes, target, _ => file, out var process), Is.EqualTo(expected));
        Assert.That(process, Is.Null);
        Assert.That(file.DisposeCount, Is.EqualTo(1));
        Assert.That(target.Calls, Is.Zero);
        Assert.That(target.Rollbacks, Is.Zero);
    }

    [Test]
    public void MissingFileDoesNotBeginTransaction()
    {
        var target = new TestTarget();
        Assert.That(Elf64ProcessLoader.LoadFromPath("/missing", FileLimit, Policy(), StackTop, StackBytes,
            [], [], s_randomBytes, target, _ => null, out var process), Is.EqualTo(ElfLoadStatus.FileOpenFailed));
        Assert.That(process, Is.Null);
        Assert.That(target.Calls, Is.Zero);
    }

    [TestCase("")]
    [TestCase(" ")]
    public void InvalidPathIsNotOpened(string path)
    {
        Assert.That(ElfExecutableFile.Read(path, FileLimit, _ => throw new InvalidOperationException("Unexpected open."),
            out var image), Is.EqualTo(ElfLoadStatus.InvalidPolicy));
        Assert.That(image, Is.Null);
    }

    [Test]
    public void EmbeddedNulPathIsNotOpened() => InvalidPathIsNotOpened("bad\0path");

    [Test]
    public void FileSnapshotIsIndependentOfOriginalBytes()
    {
        byte[] original = Executable();
        var file = new TestFile(original);
        Assert.That(ElfExecutableFile.Read("/hello.elf", FileLimit, _ => file, out var snapshot),
            Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(file.DisposeCount, Is.EqualTo(1));
        Assert.That(snapshot, Is.EqualTo(original));
        original[0] = 0;
        Assert.That(snapshot![0], Is.EqualTo((byte)0x7f));
    }

    [Test]
    public void FileShorterThanHeaderIsRejectedBeforeRead()
    {
        var file = new TestFile(new byte[63]);
        RejectFile(file, ElfLoadStatus.InvalidExecutable);
        Assert.That(file.ReadCalls, Is.Zero);
    }

    [TestCase(0)]
    [TestCase(63)]
    [TestCase(ElfExecutableFile.MaximumFileBytes + 1)]
    public void InvalidFileLimitIsNotOpened(int limit)
    {
        Assert.That(ElfExecutableFile.Read("/hello.elf", limit, _ => throw new InvalidOperationException("Unexpected open."),
            out var image), Is.EqualTo(ElfLoadStatus.InvalidPolicy));
        Assert.That(image, Is.Null);
    }

    [TestCase((uint)VfsMode.Directory)]
    [TestCase((uint)VfsMode.BlockDevice)]
    [TestCase((uint)VfsMode.NamedPipe)]
    public void OnlyRegularFilesAreAccepted(uint mode) =>
        RejectFile(new TestFile(Executable()) { Mode = (VfsMode)mode }, ElfLoadStatus.NotRegularFile);

    [Test]
    public void OversizedFileIsRejectedBeforeReading()
    {
        var file = new TestFile(Executable()) { DeclaredSize = ulong.MaxValue };
        RejectFile(file, ElfLoadStatus.ResourceLimit);
        Assert.That(file.ReadCalls, Is.Zero);
    }

    [Test]
    public void StatFailureIsRejected() =>
        RejectFile(new TestFile(Executable()) { FailStat = true }, ElfLoadStatus.FileReadFailed);

    [Test]
    public void SeekFailureIsRejected() =>
        RejectFile(new TestFile(Executable()) { FailSeek = true }, ElfLoadStatus.FileReadFailed);

    [Test]
    public void PrematureEndOfFileIsRejected() =>
        RejectFile(new TestFile(Executable()) { DeclaredSize = 1024 }, ElfLoadStatus.FileReadFailed);

    [Test]
    public void UnexpectedAdditionalFileBytesAreRejected() =>
        RejectFile(new TestFile(Executable()) { DeclaredSize = 256 }, ElfLoadStatus.FileChanged);

    [Test]
    public void ChangedMetadataIsRejected() =>
        RejectFile(new TestFile(Executable()) { ChangeMetadata = true }, ElfLoadStatus.FileChanged);

    [Test]
    public void DriverReturningOversizedReadIsRejected() =>
        RejectFile(new TestFile(Executable()) { OverRead = true }, ElfLoadStatus.FileReadFailed);

    [Test]
    public void DriverNotAdvancingPositionIsRejected() =>
        RejectFile(new TestFile(Executable()) { BadPosition = true }, ElfLoadStatus.FileReadFailed);

    [Test]
    public void IoExceptionStillClosesTheHandle() =>
        RejectFile(new TestFile(Executable()) { ThrowOnRead = true }, ElfLoadStatus.FileReadFailed);

    [Test]
    public void CloseFailureDoesNotPublishTheImage() =>
        RejectFile(new TestFile(Executable()) { ThrowOnDispose = true }, ElfLoadStatus.FileReadFailed);

    [Test]
    public void MagicNotFilenameDeterminesExecutableFormat() =>
        RejectFile(new TestFile(new byte[512]), ElfLoadStatus.UnsupportedExecutable);

    [Test]
    public void WrongMachineIsRejectedBeforeAnyMapping() =>
        RejectFile(new TestFile(Executable(ElfMachine.Arm64)), ElfLoadStatus.WrongMachine);

    [Test]
    public void StackCollisionIsRejectedBeforeAnyMapping() =>
        RejectFile(new TestFile(Executable()), ElfLoadStatus.InvalidPolicy, stackTop: ImageBase + 4096);

    private sealed class TestFile : IVfsFileHandle
    {
        private readonly byte[] _bytes;
        private int _stats;
        internal int MaxChunk { get; init; } = int.MaxValue;
        internal ulong? DeclaredSize { get; init; }
        internal VfsMode Mode { get; init; } = VfsMode.RegularFile;
        internal bool FailStat { get; init; }
        internal bool FailSeek { get; init; }
        internal bool ChangeMetadata { get; init; }
        internal bool OverRead { get; init; }
        internal bool BadPosition { get; init; }
        internal bool ThrowOnRead { get; init; }
        internal bool ThrowOnDispose { get; init; }
        internal int ReadCalls { get; private set; }
        internal int DisposeCount { get; private set; }

        internal TestFile(byte[] bytes) => _bytes = bytes;
        public string Name => "hello.elf";
        public IVfsInode Inode => throw new NotSupportedException();
        public long Position { get; private set; }

        public long Read(Span<byte> buffer)
        {
            ReadCalls++;
            if (ThrowOnRead)
            {
                throw new IOException("Injected read fault.");
            }
            if (OverRead)
            {
                return buffer.Length + 1L;
            }

            int count = Math.Min(MaxChunk, Math.Min(buffer.Length, _bytes.Length - (int)Position));
            if (count <= 0)
            {
                return 0;
            }
            _bytes.AsSpan((int)Position, count).CopyTo(buffer);
            if (!BadPosition)
            {
                Position += count;
            }
            return count;
        }

        public long Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();
        public bool TrySeek(long offset, SeekWhence whence)
        {
            if (FailSeek || offset != 0 || whence != SeekWhence.Set)
            {
                return false;
            }
            Position = 0;
            return true;
        }

        public bool TryStat(out VfsStat stat)
        {
            _stats++;
            stat = new VfsStat
            {
                InodeNumber = 1,
                Mode = Mode,
                Size = DeclaredSize ?? (ulong)_bytes.Length,
                ModificationTime = new VfsTimespec(ChangeMetadata && _stats > 1 ? 2 : 1, 0)
            };
            return !FailStat;
        }

        public bool TryFlush() => throw new NotSupportedException();
        public bool TrySetAttr(SetAttrFlags flags, in VfsStat attributes) => throw new NotSupportedException();
        public void Dispose()
        {
            DisposeCount++;
            if (ThrowOnDispose)
            {
                throw new IOException("Injected close fault.");
            }
        }
    }

    private sealed class TestTarget : IElfProcessImageTarget
    {
        internal Dictionary<ulong, byte[]> Pages { get; } = new();
        internal Dictionary<ulong, ElfSegmentFlags> Permissions { get; } = new();
        internal int FailAt { get; init; }
        internal int ThrowAt { get; init; }
        internal Action? BeforeBegin { get; init; }
        internal int Calls { get; private set; }
        internal int Rollbacks { get; private set; }
        internal ulong Guard { get; private set; }
        internal ulong GuardBytes { get; private set; }
        internal ulong EntryPoint { get; private set; }
        internal ulong StackPointer { get; private set; }
        internal ElfMachine Machine { get; private set; }
        internal bool Committed { get; private set; }

        private bool Next()
        {
            Calls++;
            if (Calls == ThrowAt)
            {
                throw new InvalidOperationException("Injected mapping failure.");
            }
            return Calls != FailAt;
        }

        public bool Begin()
        {
            BeforeBegin?.Invoke();
            return Next();
        }

        public bool Map(ulong address, ulong bytes)
        {
            var data = new byte[(int)bytes];
            Array.Fill(data, (byte)0xcc);
            Pages.Add(address, data);
            return Next();
        }

        public bool Zero(ulong address, ulong bytes)
        {
            Pages[address].AsSpan(0, (int)bytes).Clear();
            return Next();
        }

        public bool Write(ulong address, ReadOnlySpan<byte> bytes)
        {
            foreach (var page in Pages)
            {
                if (address >= page.Key && address - page.Key <= (ulong)page.Value.Length &&
                    (ulong)bytes.Length <= (ulong)page.Value.Length - (address - page.Key))
                {
                    bytes.CopyTo(page.Value.AsSpan((int)(address - page.Key)));
                    return Next();
                }
            }
            throw new InvalidOperationException("Write outside owned mappings.");
        }

        public bool Protect(ulong address, ulong bytes, ElfSegmentFlags permissions)
        {
            Assert.That(bytes, Is.EqualTo((ulong)Pages[address].Length));
            Permissions[address] = permissions;
            return Next();
        }

        public bool ReserveGuard(ulong address, ulong bytes)
        {
            Guard = address;
            GuardBytes = bytes;
            return Next();
        }

        public bool StageInitialThread(ElfMachine machine, ulong entryPoint, ulong stackPointer)
        {
            EntryPoint = entryPoint;
            StackPointer = stackPointer;
            Machine = machine;
            return Next();
        }

        public bool Commit(Elf64LoadPlan plan)
        {
            Assert.That(EntryPoint, Is.EqualTo(plan.EntryPoint));
            Assert.That(StackPointer, Is.Not.Zero);
            Committed = Next();
            return Committed;
        }

        public void Rollback()
        {
            Pages.Clear();
            Permissions.Clear();
            Guard = GuardBytes = EntryPoint = StackPointer = 0;
            Machine = default;
            Committed = false;
            Rollbacks++;
        }
    }
}
