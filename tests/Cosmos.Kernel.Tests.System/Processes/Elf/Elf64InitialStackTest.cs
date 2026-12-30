// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using System.Text;
using Cosmos.Kernel.System.Processes.Elf;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class Elf64InitialStackTest
{
    private const ulong ImageStart = 0x400000;
    private const ulong StackTop = 0x70000000;
    private const int StackBytes = 8192;
    private const int PageBytes = 4096;
    private readonly byte[] _random = [0x11, 0, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77,
        0x88, 0x99, 0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff];

    private static ElfLoadPolicy Policy(ElfMachine machine = ElfMachine.X64) =>
        new(machine, PageBytes, 0x80000000, PageBytes, 0x100000);

    private static void U16(byte[] image, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(offset, 2), value);
    private static void U32(byte[] image, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(offset, 4), value);
    private static void U64(byte[] image, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(offset, 8), value);

    private static byte[] Executable(ElfMachine machine, bool mapHeaders = true)
    {
        byte[] image = new byte[0x1040];
        image[0] = 0x7f; image[1] = (byte)'E'; image[2] = (byte)'L'; image[3] = (byte)'F';
        image[4] = 2; image[5] = 1; image[6] = 1;
        U16(image, 16, 2);
        U16(image, 18, (ushort)machine);
        U32(image, 20, 1);
        U64(image, 24, ImageStart + 0x20);
        U64(image, 32, 64);
        U16(image, 52, 64);
        U16(image, 54, 56);
        U16(image, 56, 1);
        U32(image, 64, 1);
        U32(image, 68, 5);
        U64(image, 72, mapHeaders ? 0UL : 0x1000UL);
        U64(image, 80, ImageStart);
        U64(image, 96, mapHeaders ? 0x200UL : 0x40UL);
        U64(image, 104, mapHeaders ? 0x200UL : 0x40UL);
        U64(image, 112, PageBytes);
        // The mapped-headers fixture's entry must be after the program headers.
        if (mapHeaders)
        {
            U64(image, 24, ImageStart + 0x100);
        }
        return image;
    }

    private static ulong ReadWord(Elf64InitialStack stack, ref int index)
    {
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(stack.Bytes.Slice(index, 8));
        index += 8;
        return value;
    }

    private static int Offset(Elf64InitialStack stack, ulong address)
    {
        Assert.That(address, Is.GreaterThanOrEqualTo(stack.StackStart).And.LessThan(stack.StackTop));
        return checked((int)(address - stack.StackStart));
    }

    private static string ReadString(Elf64InitialStack stack, ulong address)
    {
        ReadOnlySpan<byte> data = stack.Bytes[Offset(stack, address)..];
        int end = data.IndexOf((byte)0);
        Assert.That(end, Is.GreaterThanOrEqualTo(0));
        return Encoding.UTF8.GetString(data[..end]);
    }

    private static Dictionary<ulong, ulong> ReadAuxiliary(Elf64InitialStack stack, ref int position)
    {
        var auxiliary = new Dictionary<ulong, ulong>();
        // Bound this decoder independently of implementation constants.
        for (int i = 0; i < 32; i++)
        {
            ulong key = ReadWord(stack, ref position);
            ulong value = ReadWord(stack, ref position);
            if (key == 0)
            {
                Assert.That(value, Is.Zero);
                return auxiliary;
            }
            auxiliary.Add(key, value);
        }
        throw new InvalidOperationException("Missing AT_NULL terminator.");
    }

    [TestCase((ushort)62)]
    [TestCase((ushort)183)]
    public void InitialStackMatchesBothElf64EntryAbis(ushort machine)
    {
        var architecture = (ElfMachine)machine;
        string[] args = ["hello.elf", "two words", "Grüße", ""];
        string[] env = ["PATH=/bin", "LANG=en_GB.UTF-8"];
        Assert.That(Elf64InitialStackBuilder.Build(Executable(architecture), Policy(architecture),
            StackTop, StackBytes, args, env, _random, out var result), Is.EqualTo(ElfLoadStatus.Success));
        Elf64InitialStack stack = result!;
        Assert.That(stack.StackPointer % 16, Is.Zero);
        Assert.That(stack.StackTop, Is.EqualTo(StackTop));
        Assert.That(stack.StackStart, Is.EqualTo(StackTop - StackBytes));
        Assert.That(stack.GuardStart, Is.EqualTo(StackTop - StackBytes - PageBytes));
        Assert.That(stack.Permissions, Is.EqualTo(ElfSegmentFlags.Read | ElfSegmentFlags.Write));
        Assert.That(stack.Bytes.Length, Is.EqualTo(StackBytes));
        int position = Offset(stack, stack.StackPointer);
        Assert.That(ReadWord(stack, ref position), Is.EqualTo((ulong)args.Length));
        foreach (string argument in args)
        {
            Assert.That(ReadString(stack, ReadWord(stack, ref position)), Is.EqualTo(argument));
        }
        Assert.That(ReadWord(stack, ref position), Is.Zero);
        foreach (string variable in env)
        {
            Assert.That(ReadString(stack, ReadWord(stack, ref position)), Is.EqualTo(variable));
        }
        Assert.That(ReadWord(stack, ref position), Is.Zero);
        Dictionary<ulong, ulong> auxiliary = ReadAuxiliary(stack, ref position);
        Assert.That(auxiliary.Count, Is.EqualTo(8));
        Assert.That(auxiliary[3], Is.EqualTo(ImageStart + 64));
        Assert.That(auxiliary[4], Is.EqualTo(56UL));
        Assert.That(auxiliary[5], Is.EqualTo(1UL));
        Assert.That(auxiliary[6], Is.EqualTo((ulong)PageBytes));
        Assert.That(auxiliary[7], Is.Zero);
        Assert.That(auxiliary[8], Is.Zero);
        Assert.That(auxiliary[9], Is.EqualTo(ImageStart + 0x100));
        Assert.That(stack.Bytes.Slice(Offset(stack, auxiliary[25]), 16).ToArray(), Is.EqualTo(_random));
        Assert.That(stack.Bytes[..Offset(stack, stack.StackPointer)].ToArray(), Is.All.EqualTo((byte)0));
    }

    [TestCase((ushort)62)]
    [TestCase((ushort)183)]
    public void UnmappedProgramHeadersAreCopiedIntoStack(ushort machine)
    {
        var architecture = (ElfMachine)machine;
        byte[] image = Executable(architecture, false);
        Assert.That(Elf64InitialStackBuilder.Build(image, Policy(architecture), StackTop, StackBytes,
            [], [], _random, out var result), Is.EqualTo(ElfLoadStatus.Success));
        Elf64InitialStack stack = result!;
        int position = Offset(stack, stack.StackPointer);
        Assert.That(ReadWord(stack, ref position), Is.Zero); // argc
        Assert.That(ReadWord(stack, ref position), Is.Zero); // argv terminator
        Assert.That(ReadWord(stack, ref position), Is.Zero); // envp terminator
        Dictionary<ulong, ulong> auxiliary = ReadAuxiliary(stack, ref position);
        Assert.That(auxiliary[3] % 8, Is.Zero);
        Assert.That(stack.Bytes.Slice(Offset(stack, auxiliary[3]), 56).ToArray(),
            Is.EqualTo(image[64..120]));
        Assert.That(auxiliary[9], Is.EqualTo(ImageStart + 0x20));
    }

    private void Reject(ElfLoadStatus expected, ulong top = StackTop, int size = StackBytes,
        string[]? arguments = null, string[]? environment = null, byte[]? random = null,
        byte[]? image = null, ElfLoadPolicy? policy = null)
    {
        Assert.That(Elf64InitialStackBuilder.Build(image ?? Executable(ElfMachine.X64),
            policy ?? Policy(), top, size, arguments ?? [], environment ?? [], random ?? _random,
            out var stack), Is.EqualTo(expected));
        Assert.That(stack, Is.Null);
    }

    [TestCase(0)]
    [TestCase(-4096)]
    [TestCase(4097)]
    public void InvalidStackSizeIsRejected(int size) => Reject(ElfLoadStatus.InvalidPolicy, size: size);

    [TestCase(0UL)]
    [TestCase(0x70000001UL)]
    [TestCase(0x80001000UL)]
    [TestCase(0x2000UL)]
    public void InvalidStackTopIsRejected(ulong top) => Reject(ElfLoadStatus.InvalidPolicy, top: top);

    [TestCase(0x400000UL + PageBytes)] // ELF overlaps stack pages.
    [TestCase(0x400000UL + 3 * PageBytes)] // ELF overlaps guard page only.
    public void StackOrGuardCannotOverlapImage(ulong top) => Reject(ElfLoadStatus.InvalidPolicy, top: top);

    [TestCase(0)]
    [TestCase(15)]
    [TestCase(17)]
    public void EntropyMustContainExactlySixteenBytes(int size) =>
        Reject(ElfLoadStatus.InvalidPolicy, random: new byte[size]);

    [Test]
    public void EmbeddedNulInArgumentIsRejected() =>
        Reject(ElfLoadStatus.InvalidPolicy, arguments: ["bad\0argument"]);

    [Test]
    public void EmbeddedNulInEnvironmentIsRejected() =>
        Reject(ElfLoadStatus.InvalidPolicy, environment: ["BAD=\0hidden"]);

    [Test]
    public void NullArgumentIsRejected() =>
        Reject(ElfLoadStatus.InvalidPolicy, arguments: [null!]);

    [Test]
    public void UnpairedSurrogateIsRejected() =>
        Reject(ElfLoadStatus.InvalidPolicy, arguments: [new string((char)0xd800, 1)]);

    [Test]
    public void ArgumentLargerThanStackIsRejected() =>
        Reject(ElfLoadStatus.ResourceLimit, arguments: [new string('x', StackBytes)]);

    [Test]
    public void AggregateArgumentsLargerThanStackAreRejected() =>
        Reject(ElfLoadStatus.ResourceLimit, arguments: [new string('x', 5000), new string('y', 5000)]);

    [Test]
    public void PointerTableLargerThanStackIsRejected() =>
        Reject(ElfLoadStatus.ResourceLimit, size: PageBytes, arguments: new string[1000]);

    [Test]
    public void VectorCountIsBounded() =>
        Reject(ElfLoadStatus.ResourceLimit, environment: new string[Elf64InitialStackBuilder.MaxVectorEntries + 1]);

    [Test]
    public void StackAllocationIsBounded() =>
        Reject(ElfLoadStatus.ResourceLimit, size: Elf64InitialStackBuilder.MaxStackBytes + PageBytes);

    [Test]
    public void InvalidExecutableCannotCreateStack() =>
        Reject(ElfLoadStatus.InvalidExecutable, image: new byte[10]);

    [Test]
    public void WrongMachineCannotCreateStack() =>
        Reject(ElfLoadStatus.WrongMachine, image: Executable(ElfMachine.Arm64));

    [Test]
    public void NoArgumentsOrEnvironmentIsSupported()
    {
        Assert.That(Elf64InitialStackBuilder.Build(Executable(ElfMachine.X64), Policy(), StackTop,
            StackBytes, [], [], _random, out var result), Is.EqualTo(ElfLoadStatus.Success));
        Elf64InitialStack stack = result!;
        int position = Offset(stack, stack.StackPointer);
        Assert.That(ReadWord(stack, ref position), Is.Zero);
        Assert.That(ReadWord(stack, ref position), Is.Zero);
        Assert.That(ReadWord(stack, ref position), Is.Zero);
        Assert.That(ReadAuxiliary(stack, ref position).ContainsKey(25), Is.True);
    }
}
