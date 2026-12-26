// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using Cosmos.Kernel.System.Processes.Elf;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public sealed class Gen3StaticElfImageTest
{
    private static byte[] CreatePortableProfile(string profile, ulong address)
    {
        byte[] image = [];
        bool created = profile switch
        {
            "probe" => Gen3StaticElfImage.TryCreateDiagnostic(address, out image, execute: true, syscall: true),
            "print" => Gen3StaticElfImage.TryCreatePrint(address, "portable print\n"u8, out image),
            "args" => Gen3StaticElfImage.TryCreateArgs(address, out image),
            "exit" => Gen3StaticElfImage.TryCreateExit(address, out image),
            "fault" => Gen3StaticElfImage.TryCreateFault(address, out image),
            "script" => Gen3StaticElfImage.TryCreateScript(address, ["write one", "stderr two", "exit 7"], out image),
            "budget" => Gen3StaticElfImage.TryCreateBudget(address, out image),
            "loop" => Gen3StaticElfImage.TryCreateLoop(address, out image),
            _ => false
        };
        Assert.That(created, Is.True);
        return image;
    }

    [TestCase("probe")]
    [TestCase("print")]
    [TestCase("args")]
    [TestCase("exit")]
    [TestCase("fault")]
    [TestCase("script")]
    [TestCase("budget")]
    [TestCase("loop")]
    public void ApprovedCommandRebasesToLiveSlotAndRejectsTampering(string profile)
    {
        const ulong diskBase = 0x400000;
        const ulong liveBase = 0x10000400000;
        byte[] source = CreatePortableProfile(profile, diskBase);
        byte[] original = (byte[])source.Clone();
        byte[] expected = CreatePortableProfile(profile, liveBase);
        Assert.That(Gen3StaticElfImage.TryRebaseApprovedCommand(liveBase, source, out byte[] result), Is.True);
        Assert.That(result, Is.EqualTo(expected));
        Assert.That(source, Is.EqualTo(original));
        Assert.That(Gen3StaticElfImage.TryRebaseApprovedCommand(diskBase, result, out byte[] roundTrip), Is.True);
        Assert.That(roundTrip, Is.EqualTo(original));
        Assert.That(Gen3StaticElfImage.TryRebaseApprovedCommand(diskBase, source, out byte[] sameSlot), Is.True);
        Assert.That(sameSlot, Is.EqualTo(original));

        foreach (int offset in new[] { 0, 24, 68, 80, 0x100, 0x3ff })
        {
            byte[] changed = (byte[])original.Clone();
            changed[offset] ^= 0x80;
            Assert.That(Gen3StaticElfImage.TryRebaseApprovedCommand(liveBase, changed, out _), Is.False,
                "offset " + offset);
        }

        Assert.That(Gen3StaticElfImage.TryRebaseApprovedCommand(0, source, out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryRebaseApprovedCommand(liveBase, source.AsSpan(0, 512), out _), Is.False);
        if (profile == "loop")
        {
            source[136] ^= 0x80; // inconsistent TLS virtual address
            Assert.That(Gen3StaticElfImage.TryRebaseApprovedCommand(liveBase, source, out _), Is.False);
        }
    }

    [Test]
    public void HostProbeEncoderMatchesKernelApproval()
    {
        const ulong address = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreateDiagnostic(address, out byte[] host, execute: true, syscall: true), Is.True);
        Assert.That(Elf64DiagnosticImage.TryCreate(address, out byte[] guest, out _, out _, execute: true, syscall: true), Is.True);
        Assert.That(host, Is.EqualTo(guest));
        Assert.That(host.Length, Is.EqualTo(1024));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(host.AsSpan(24)), Is.EqualTo(address + 0x100));
        Assert.That(host.AsSpan(0x100, 528).ToArray(), Is.EqualTo(Elf64DiagnosticImage.SyscallProgram.ToArray()));
    }

    [Test]
    public void DistinctPrintImageIsNotAdmittedToLiveDiagnostic()
    {
        const ulong address = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreatePrint(address, "native print\n"u8, out byte[] image), Is.True);
        Assert.That(image.Length, Is.EqualTo(1024));
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(18)), Is.EqualTo(62));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(24)), Is.EqualTo(address + 0x100));
        Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(68)), Is.EqualTo(5));
        int disp = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x100 + 13, 4));
        int len = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x100 + 18, 4));
        Assert.That(image.AsSpan(0x100 + 17 + disp, len).ToArray(), Is.EqualTo("native print\n"u8.ToArray()));
        bool factoryCalled = false;
        ElfLoadStatus status = Elf64DiagnosticImage.PrepareApprovedSyscallSnapshot(address, image,
            _ => { factoryCalled = true; return null; }, out var process, out var metadata);
        Assert.That(status, Is.EqualTo(ElfLoadStatus.InvalidExecutable));
        Assert.That(factoryCalled, Is.False);
        Assert.That(process, Is.Null);
        Assert.That(metadata, Is.Null);
    }

    [Test]
    public void PrintProfileAcceptsVariableMessagesAndRejectsModifiedCode()
    {
        const ulong address = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreatePrint(address, "another command\n"u8, out byte[] image), Is.True);
        Assert.That(Gen3StaticElfImage.TryGetPrintMessage(address, image, out string message), Is.True);
        Assert.That(message, Is.EqualTo("another command\n"));
        foreach (int offset in new[] { 0, 68, 0x100, 0x100 + 13, 0x100 + 18, 0x100 + 22, 1023 })
        {
            byte[] modified = (byte[])image.Clone();
            modified[offset] ^= 0x80;
            Assert.That(Gen3StaticElfImage.TryGetPrintMessage(address, modified, out _), Is.False);
            bool called = false;
            Assert.That(Elf64DiagnosticImage.PreparePrintSnapshot(address, modified,
                _ => { called = true; return null; }, out _, out _, out _), Is.EqualTo(ElfLoadStatus.InvalidExecutable));
            Assert.That(called, Is.False);
        }
        Assert.That(Gen3StaticElfImage.TryCreatePrint(address, new byte[1], out byte[] invalid), Is.True);
        Assert.That(Gen3StaticElfImage.TryGetPrintMessage(address, invalid, out _), Is.False);
    }

    [Test]
    public void ScriptProfileAcceptsVariableProgramsAndRejectsChangedInstructions()
    {
        const ulong b = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreateScript(b, ["write first", "stderr second", "exit 7"], out byte[] image), Is.True);
        Assert.That(Gen3StaticElfImage.IsScriptImage(b, image), Is.True);
        Assert.That(Gen3StaticElfImage.TryCreateScript(b, ["exit 0"], out byte[] empty), Is.True);
        Assert.That(Gen3StaticElfImage.IsScriptImage(b, empty), Is.True);
        Assert.That(Gen3StaticElfImage.TryCreateScript(b, ["write " + new string('x', 511), "exit 255"], out byte[] full), Is.True);
        Assert.That(Gen3StaticElfImage.IsScriptImage(b, full), Is.True);
        Assert.That(Gen3StaticElfImage.TryCreateScript(b, ["write " + new string('x', 512), "exit 0"], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryCreateScript(b, ["exit 256"], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryCreateScript(b, ["jump somewhere", "exit 0"], out _), Is.False);
        foreach (int offset in new[] { 0, 0x100, 0x108, 0x108 + 13, 0x108 + 18, 0x108 + 22, 0x138 + 5, 0x1ff, 0x202, 0x3ff })
        {
            byte[] modified = (byte[])image.Clone();
            modified[offset] ^= 0x80;
            Assert.That(Gen3StaticElfImage.IsScriptImage(b, modified), Is.False, "offset " + offset);
        }
    }

    /// <summary>Loop admission is determined by the exact ELF snapshot, not the filename.</summary>
    [Test]
    public void LoopProfileIsDistinctAndRejectsTampering()
    {
        const ulong address = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreateLoop(address, out byte[] loop), Is.True);
        Assert.That(Gen3StaticElfImage.TryCreateBudget(address, out byte[] budget), Is.True);
        Assert.That(Gen3StaticElfImage.IsLoopImage(address, loop), Is.True);
        Assert.That(Gen3StaticElfImage.IsBudgetImage(address, loop), Is.False);
        Assert.That(Gen3StaticElfImage.IsLoopImage(address, budget), Is.False);
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(loop.AsSpan(0x100)), Is.EqualTo(Gen3StaticElfImage.LoopCodeWord));
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(loop.AsSpan(56)), Is.EqualTo(2));
        Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(loop.AsSpan(124)), Is.EqualTo(6));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(loop.AsSpan(136)), Is.EqualTo(address + 4096));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(loop.AsSpan(152)), Is.Zero);
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(loop.AsSpan(160)), Is.EqualTo(4096UL));
        bool validFactoryCalled = false;
        _ = Elf64DiagnosticImage.PrepareBudgetSnapshot(address, loop, "/System/Command/LOOP.ELF",
            ["255"], _ => { validFactoryCalled = true; return null; }, out _, out _);
        Assert.That(validFactoryCalled, Is.True, "The ELF loader must accept the RX and zero-filled RW segments.");
        byte[] changed = (byte[])loop.Clone();
        changed[124] |= 1; // executable TLS is not admissible
        Assert.That(Gen3StaticElfImage.IsLoopImage(address, changed), Is.False);
        loop[0x103] ^= 1;
        Assert.That(Gen3StaticElfImage.IsLoopImage(address, loop), Is.False);
        bool called = false;
        Assert.That(Elf64DiagnosticImage.PrepareBudgetSnapshot(address, loop, "/System/Command/LOOP.ELF",
            ["255"], _ => { called = true; return null; }, out _, out _), Is.EqualTo(ElfLoadStatus.InvalidExecutable));
        Assert.That(called, Is.False);
    }

    [TestCase("1", 1)]
    [TestCase("16", 16)]
    [TestCase("255", 255)]
    public void BudgetProfileAcceptsPositiveBound(string argument, int expected)
    {
        const ulong b = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreateBudget(b, out byte[] image), Is.True);
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(0x100)), Is.EqualTo(Gen3StaticElfImage.BudgetCodeWord));
        Assert.That(Gen3StaticElfImage.IsBudgetImage(b, image), Is.True);
        Assert.That(Gen3StaticElfImage.TryGetInstructionBudget([argument], out int steps), Is.True);
        Assert.That(steps, Is.EqualTo(expected));
        image[0x103] ^= 1;
        Assert.That(Gen3StaticElfImage.IsBudgetImage(b, image), Is.False);
    }

    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("256")]
    [TestCase("abc")]
    public void BudgetProfileRejectsInvalidBound(string argument)
    {
        Assert.That(Gen3StaticElfImage.TryGetInstructionBudget([argument], out int steps), Is.False);
        Assert.That(steps, Is.EqualTo(-1));
    }

    [TestCase("ud", 6)]
    [TestCase("gp", 13)]
    [TestCase("pf", 14)]
    public void FaultProfileAcceptsKnownVector(string argument, int expected)
    {
        const ulong address = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreateFault(address, out byte[] image), Is.True);
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(0x100)), Is.EqualTo(Gen3StaticElfImage.FaultCodeWord));
        Assert.That(Gen3StaticElfImage.IsFaultImage(address, image), Is.True);
        Assert.That(Gen3StaticElfImage.TryGetExpectedFaultVector([argument], out int vector), Is.True);
        Assert.That(vector, Is.EqualTo(expected));
        image[0x100 + 8] ^= 1;
        Assert.That(Gen3StaticElfImage.IsFaultImage(address, image), Is.False);
        bool called = false;
        Assert.That(Elf64DiagnosticImage.PrepareFaultSnapshot(address, image, "/System/Command/FAULT.ELF",
            [argument], _ => { called = true; return null; }, out _, out _), Is.EqualTo(ElfLoadStatus.InvalidExecutable));
        Assert.That(called, Is.False);
    }

    [Test]
    public void FaultProfileRejectsInvalidArguments()
    {
        Assert.That(Gen3StaticElfImage.TryGetExpectedFaultVector([], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryGetExpectedFaultVector(["ud", "gp"], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryGetExpectedFaultVector(["other"], out int vector), Is.False);
        Assert.That(vector, Is.EqualTo(-1));
    }

    [TestCase("0", 0)]
    [TestCase("1", 1)]
    [TestCase("042", 42)]
    [TestCase("255", 255)]
    public void ExitProfileAcceptsBoundedStatus(string argument, int expected)
    {
        const ulong address = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreateExit(address, out byte[] image), Is.True);
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(0x100)), Is.EqualTo(Gen3StaticElfImage.ExitCodeWord));
        Assert.That(Gen3StaticElfImage.IsExitImage(address, image), Is.True);
        Assert.That(Gen3StaticElfImage.TryGetExpectedExitCode([argument], out int code), Is.True);
        Assert.That(code, Is.EqualTo(expected));
        image[0x100 + 8] ^= 1;
        Assert.That(Gen3StaticElfImage.IsExitImage(address, image), Is.False);
        bool called = false;
        Assert.That(Elf64DiagnosticImage.PrepareExitSnapshot(address, image, "/System/Command/RETCODE.ELF",
            [argument], _ => { called = true; return null; }, out _, out _), Is.EqualTo(ElfLoadStatus.InvalidExecutable));
        Assert.That(called, Is.False);
    }

    [TestCase("")]
    [TestCase("-1")]
    [TestCase("256")]
    [TestCase("0000")]
    [TestCase("x")]
    public void ExitProfileRejectsInvalidStatus(string argument)
    {
        Assert.That(Gen3StaticElfImage.TryGetExpectedExitCode([argument], out int code), Is.False);
        Assert.That(code, Is.EqualTo(-1));
        Assert.That(Gen3StaticElfImage.TryGetExpectedExitCode([], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryGetExpectedExitCode(["1", "2"], out _), Is.False);
    }

    [Test]
    public void ArgsProfileValidatesSnapshotAndArgumentBudget()
    {
        const ulong address = 0x400000;
        Assert.That(Gen3StaticElfImage.TryCreateArgs(address, out byte[] image), Is.True);
        Assert.That(image.Length, Is.EqualTo(1024));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(0x100)), Is.EqualTo(Gen3StaticElfImage.ArgsCodeWord));
        Assert.That(Gen3StaticElfImage.IsArgsImage(address, image), Is.True);
        Assert.That(Gen3StaticElfImage.TryGetExpectedArguments(["one", "two"], out string message), Is.True);
        Assert.That(message, Is.EqualTo("one\ntwo\n"));
        Assert.That(Gen3StaticElfImage.TryGetExpectedArguments([new string('x', 511)], out _), Is.True);
        Assert.That(Gen3StaticElfImage.TryGetExpectedArguments([new string('x', 512)], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryGetExpectedArguments([], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryGetExpectedArguments([""], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryGetExpectedArguments(["bad\0"], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryGetExpectedArguments(["1", "2", "3", "4", "5", "6", "7", "8", "9"], out _), Is.False);
        image[0x100 + 8] ^= 1;
        Assert.That(Gen3StaticElfImage.IsArgsImage(address, image), Is.False);
        bool called = false;
        Assert.That(Elf64DiagnosticImage.PrepareArgsSnapshot(address, image, "/System/Command/ARGS.ELF",
            ["one"], _ => { called = true; return null; }, out _, out _, out _), Is.EqualTo(ElfLoadStatus.InvalidExecutable));
        Assert.That(called, Is.False);
    }

    [Test]
    public void ArgsProfileUsesRealSystemVInitialStack()
    {
        const ulong address = 0x400000;
        ulong stackTop = address + Gen3StaticElfImage.StackOffset;
        Assert.That(Gen3StaticElfImage.TryCreateArgs(address, out byte[] image), Is.True);
        var policy = new ElfLoadPolicy(ElfMachine.X64, address, stackTop + 4096, 4096, 3 * 4096);
        string[] argv = ["/System/Command/ARGS.ELF", "Cosmos", "Gen3", new string('x', 499)];
        Assert.That(Elf64InitialStackBuilder.Build(image, policy, stackTop, 8192, argv,
            ["LANG=C"], new byte[16], out var stack), Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(stack, Is.Not.Null);
        var prepared = stack!;
        Assert.That(prepared.StackPointer, Is.GreaterThanOrEqualTo(stackTop - 4096));
        int offset = (int)(prepared.StackPointer - prepared.StackStart);
        ReadOnlySpan<byte> bytes = prepared.Bytes;
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset, 8)), Is.EqualTo((ulong)argv.Length));
        for (int i = 0; i < argv.Length; i++)
        {
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset + 8 * (i + 1), 8));
            Assert.That(pointer, Is.GreaterThanOrEqualTo(prepared.StackPointer + (ulong)(8 * (argv.Length + 2))));
            Assert.That(pointer + (ulong)argv[i].Length, Is.LessThan(stackTop));
            int start = (int)(pointer - prepared.StackStart);
            for (int j = 0; j < argv[i].Length; j++)
            {
                Assert.That(bytes[start + j], Is.EqualTo((byte)argv[i][j]));
            }
            Assert.That(bytes[start + argv[i].Length], Is.Zero);
        }
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset + 8 * (argv.Length + 1), 8)), Is.Zero);
    }

    [Test]
    public void BoundsRejectInvalidAddressesAndMessageSizes()
    {
        Assert.That(Gen3StaticElfImage.TryCreatePrint(0x400001, "x"u8, out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryCreatePrint(0x400000, [], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryCreatePrint(0x400000, new byte[513], out _), Is.False);
        Assert.That(Gen3StaticElfImage.TryCreatePrint(0x400000, new byte[512], out _), Is.True);
    }
}
