// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using Cosmos.Kernel.System.Processes.Elf;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class Elf64LoaderTest
{
    private const ulong BaseAddress = 0x400000;
    private const int Header = 64;
    private const int Phdr = 56;
    private const int Second = Header + Phdr;
    private static readonly ElfLoadPolicy s_policy = new(ElfMachine.X64, 0x1000, 0x80000000, 4096, 0x100000);

    private static void Put16(byte[] data, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset, 2), value);
    private static void Put32(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);
    private static void Put64(byte[] data, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset, 8), value);

    private static byte[] Executable(ElfMachine machine = ElfMachine.X64)
    {
        var data = new byte[0x1004];
        data[0] = 0x7f; data[1] = (byte)'E'; data[2] = (byte)'L'; data[3] = (byte)'F';
        data[4] = 2; data[5] = 1; data[6] = 1;
        Put16(data, 16, 2);
        Put16(data, 18, (ushort)machine);
        Put32(data, 20, 1);
        Put64(data, 24, BaseAddress + 0x200);
        Put64(data, 32, Header);
        Put16(data, 52, Header);
        Put16(data, 54, Phdr);
        Put16(data, 56, 2);
        Segment(data, Header, 5, 0, BaseAddress, 0x400, 0x400);
        Segment(data, Second, 6, 0x1000, BaseAddress + 0x2000, 4, 0x1100);
        data[0x200] = 0x90;
        data[0x1000] = 0x12;
        data[0x1001] = 0x34;
        data[0x1002] = 0x56;
        data[0x1003] = 0x78;
        return data;
    }

    private static void Segment(byte[] data, int index, uint flags, ulong offset, ulong address,
        ulong filesz, ulong memsz)
    {
        Put32(data, index, 1);
        Put32(data, index + 4, flags);
        Put64(data, index + 8, offset);
        Put64(data, index + 16, address);
        Put64(data, index + 32, filesz);
        Put64(data, index + 40, memsz);
        Put64(data, index + 48, 4096);
    }

    private static void Reject(byte[] data, ElfLoadStatus expected = ElfLoadStatus.InvalidExecutable,
        ElfLoadPolicy? policy = null)
    {
        var target = new TestTarget();
        Assert.That(Elf64ImageLoader.Load(data, policy ?? s_policy, target, out var plan), Is.EqualTo(expected));
        Assert.That(plan, Is.Null);
        Assert.That(target.Calls, Is.Zero, "Invalid image must not touch its address space.");
        Assert.That(target.Rollbacks, Is.Zero);
    }

    [TestCase((ushort)62)]
    [TestCase((ushort)183)]
    public void StaticImageProducesAPlan(ushort machine)
    {
        var architecture = (ElfMachine)machine;
        var data = Executable(architecture);
        Assert.That(Elf64Parser.Parse(data, s_policy with { Machine = architecture }, out var plan),
            Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(plan, Is.Not.Null);
        Elf64LoadPlan result = plan!;
        Assert.That(result.EntryPoint, Is.EqualTo(BaseAddress + 0x200));
        Assert.That(result.ProgramHeaderAddress, Is.EqualTo(BaseAddress + Header));
        Assert.That(result.ProgramHeaderCount, Is.EqualTo(2));
        Assert.That(result.MappedBytes, Is.EqualTo(0x3000UL));
        Assert.That(result.Segments.Length, Is.EqualTo(2));
        Assert.That(result.Segments[0].Flags, Is.EqualTo(ElfSegmentFlags.Read | ElfSegmentFlags.Execute));
        Assert.That(result.Segments[1].Flags, Is.EqualTo(ElfSegmentFlags.Read | ElfSegmentFlags.Write));
        Assert.That(result.Segments[1].PageBytes, Is.EqualTo(0x2000UL));
    }

    [TestCase(0)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(175)]
    [TestCase(4099)]
    public void TruncatedImageIsRejected(int length) => Reject(Executable()[..length]);

    [TestCase(0, 0)]
    [TestCase(4, 1)]
    [TestCase(5, 2)]
    [TestCase(6, 0)]
    [TestCase(8, 1)]
    public void InvalidIdentificationIsRejected(int offset, int value)
    {
        var data = Executable();
        data[offset] = (byte)value;
        Reject(data);
    }

    [Test]
    public void WrongMachineIsRejected() => Reject(Executable(ElfMachine.Arm64), ElfLoadStatus.WrongMachine);

    [TestCase((ushort)1)]
    [TestCase((ushort)3)]
    public void NonStaticExecutableTypeIsRejected(ushort type)
    {
        var data = Executable();
        Put16(data, 16, type);
        Reject(data, ElfLoadStatus.UnsupportedExecutable);
    }

    [TestCase(2u)]
    [TestCase(3u)]
    [TestCase(7u)]
    [TestCase(0x6474e552u)]
    public void UnsupportedProgramHeadersAreRejected(uint type)
    {
        var data = Executable();
        Put32(data, Second, type);
        Reject(data, ElfLoadStatus.UnsupportedExecutable);
    }

    [TestCase(7u)]
    [TestCase(0x85u)]
    [TestCase(2u)]
    public void BadSegmentPermissionsAreRejected(uint flags)
    {
        var data = Executable();
        Put32(data, Second + 4, flags);
        Reject(data);
    }

    [Test]
    public void OverlappingPageRangesAreRejected()
    {
        var data = Executable();
        Put64(data, Second + 16, BaseAddress);
        Reject(data);
    }

    [Test]
    public void UnalignedOffsetIsRejected()
    {
        var data = Executable();
        Put64(data, Second + 8, 0x1001);
        Put64(data, Second + 32, 3);
        Reject(data);
    }

    [Test]
    public void NonPowerOfTwoAlignmentIsRejected()
    {
        var data = Executable();
        Put64(data, Second + 48, 3);
        Reject(data);
    }

    [Test]
    public void OversizedFileRangeIsRejected()
    {
        var data = Executable();
        Put64(data, Second + 8, ulong.MaxValue);
        Reject(data);
    }

    [Test]
    public void FileSizeCannotExceedMemorySize()
    {
        var data = Executable();
        Put64(data, Second + 40, 3);
        Reject(data);
    }

    [Test]
    public void UserAddressOverflowIsRejected()
    {
        var data = Executable();
        Put64(data, Second + 40, ulong.MaxValue);
        Reject(data);
    }

    [Test]
    public void OutOfUserWindowIsRejected()
    {
        var data = Executable();
        Put64(data, Second + 16, s_policy.UserEnd);
        Reject(data);
    }

    [Test]
    public void MappedBytesAreBounded()
    {
        Reject(Executable(), ElfLoadStatus.ResourceLimit, s_policy with { MaximumMappedBytes = 0x2000 });
    }

    [Test]
    public void ZeroLengthUserWindowIsRejected()
    {
        Reject(Executable(), ElfLoadStatus.InvalidPolicy, s_policy with { UserEnd = s_policy.UserStart });
    }

    [TestCase(0x100UL)]
    [TestCase(0x400UL)]
    [TestCase(0x2000UL)]
    public void EntryMustBeInExecutableFileBytes(ulong delta)
    {
        var data = Executable();
        // 0x100 is file-backed executable, so make it an entry into page padding
        // explicitly by excluding the header segment via a different case below.
        if (delta == 0x100)
        {
            Put64(data, Header + 32, 0x80);
        }
        Put64(data, 24, BaseAddress + delta);
        Reject(data);
    }

    [Test]
    public void Arm64EntryMustBeInstructionAligned()
    {
        var data = Executable(ElfMachine.Arm64);
        Put64(data, 24, BaseAddress + 0x201);
        Reject(data, policy: s_policy with { Machine = ElfMachine.Arm64 });
    }

    [Test]
    public void ProgramHeaderTableOverflowIsRejected()
    {
        var data = Executable();
        Put64(data, 32, ulong.MaxValue - 10);
        Reject(data);
    }

    [Test]
    public void ProgramHeaderDeclarationMustMatchTheMappedTable()
    {
        var data = Executable();
        int phdr = Second + Phdr;
        Put16(data, 56, 3);
        Put32(data, phdr, 6);
        Put32(data, phdr + 4, 4);
        Put64(data, phdr + 8, Header);
        Put64(data, phdr + 16, BaseAddress + Header);
        Put64(data, phdr + 32, 3 * Phdr);
        Put64(data, phdr + 40, 3 * Phdr);
        Assert.That(Elf64Parser.Parse(data, s_policy, out var plan), Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(plan!.ProgramHeaderAddress, Is.EqualTo(BaseAddress + Header));
        Put64(data, phdr + 16, BaseAddress + Header + 8);
        Reject(data);
    }

    [Test]
    public void SubpageSegmentClearsPrefixAndSuffix()
    {
        var data = Executable();
        Array.Resize(ref data, 0x1104);
        Segment(data, Second, 6, 0x1100, BaseAddress + 0x2100, 4, 0x200);
        data[0x1100] = 0xAB;
        var target = new TestTarget();
        Assert.That(Elf64ImageLoader.Load(data, s_policy, target, out _), Is.EqualTo(ElfLoadStatus.Success));
        byte[] page = target.Pages[BaseAddress + 0x2000];
        Assert.That(page[..0x100], Is.All.EqualTo((byte)0));
        Assert.That(page[0x100], Is.EqualTo((byte)0xAB));
        Assert.That(page[0x104..], Is.All.EqualTo((byte)0));
    }

    [Test]
    public void ExecutableStackIsRejected()
    {
        var data = Executable();
        int stack = Second + Phdr;
        Put16(data, 56, 3);
        Put32(data, stack, 0x6474e551);
        Put32(data, stack + 4, 7);
        Reject(data);
    }

    [Test]
    public void NonExecutableStackIsAccepted()
    {
        var data = Executable();
        int stack = Second + Phdr;
        Put16(data, 56, 3);
        Put32(data, stack, 0x6474e551);
        Put32(data, stack + 4, 6);
        Assert.That(Elf64Parser.Parse(data, s_policy, out _), Is.EqualTo(ElfLoadStatus.Success));
    }

    [Test]
    public void LoadCopiesDataClearsBssAndAppliesFinalPermissions()
    {
        var target = new TestTarget();
        byte[] image = Executable();
        Assert.That(Elf64ImageLoader.Load(image, s_policy, target, out var plan), Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(plan, Is.Not.Null);
        Assert.That(target.Rollbacks, Is.Zero);
        Assert.That(target.Committed, Is.True);
        Assert.That(target.Pages[BaseAddress][..0x400], Is.EqualTo(image[..0x400]));
        Assert.That(target.Pages[BaseAddress][0x400..], Is.All.EqualTo((byte)0));
        Assert.That(target.Pages[BaseAddress + 0x2000][..4], Is.EqualTo(new byte[] { 0x12, 0x34, 0x56, 0x78 }));
        Assert.That(target.Pages[BaseAddress + 0x2000][4..], Is.All.EqualTo((byte)0));
        Assert.That(target.Permissions[BaseAddress], Is.EqualTo(ElfSegmentFlags.Read | ElfSegmentFlags.Execute));
        Assert.That(target.Permissions[BaseAddress + 0x2000], Is.EqualTo(ElfSegmentFlags.Read | ElfSegmentFlags.Write));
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
    public void FailedOperationRollsBackEveryMapping(int failAt)
    {
        var target = new TestTarget { FailAt = failAt };
        Assert.That(Elf64ImageLoader.Load(Executable(), s_policy, target, out var plan),
            Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(plan, Is.Null);
        Assert.That(target.Rollbacks, Is.EqualTo(1));
        Assert.That(target.Pages, Is.Empty);
        Assert.That(target.Permissions, Is.Empty);
        Assert.That(target.Committed, Is.False);
    }

    private sealed class TestTarget : IElfImageTarget
    {
        internal int Calls { get; private set; }
        internal int Rollbacks { get; private set; }
        internal int FailAt { get; init; }
        internal bool Committed { get; private set; }
        internal Dictionary<ulong, byte[]> Pages { get; } = new();
        internal Dictionary<ulong, ElfSegmentFlags> Permissions { get; } = new();

        private bool Next() => ++Calls != FailAt;
        public bool Begin() => Next();

        public bool Map(ulong address, ulong bytes)
        {
            var page = new byte[(int)bytes];
            Array.Fill(page, (byte)0xCC); // Deliberately dirty backing memory.
            Pages.Add(address, page);
            return Next();
        }

        public bool Zero(ulong address, ulong bytes)
        {
            Pages[address].AsSpan(0, (int)bytes).Clear();
            return Next();
        }

        public bool Write(ulong address, ReadOnlySpan<byte> bytes)
        {
            foreach (var pair in Pages)
            {
                if (address >= pair.Key && address - pair.Key <= (ulong)pair.Value.Length &&
                    (ulong)bytes.Length <= (ulong)pair.Value.Length - (address - pair.Key))
                {
                    bytes.CopyTo(pair.Value.AsSpan((int)(address - pair.Key)));
                    return Next();
                }
            }
            throw new InvalidOperationException("Attempted write outside mapped memory.");
        }

        public bool Protect(ulong address, ulong bytes, ElfSegmentFlags permissions)
        {
            Assert.That(bytes, Is.EqualTo((ulong)Pages[address].Length));
            Permissions.Add(address, permissions);
            return Next();
        }

        public bool Commit(Elf64LoadPlan plan)
        {
            Assert.That(plan.Segments.Length, Is.EqualTo(Pages.Count));
            Committed = Next();
            return Committed;
        }

        public void Rollback()
        {
            Pages.Clear();
            Permissions.Clear();
            Committed = false;
            Rollbacks++;
        }
    }
}
