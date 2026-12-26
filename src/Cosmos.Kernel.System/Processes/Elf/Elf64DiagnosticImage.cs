// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Processes;

namespace Cosmos.Kernel.System.Processes.Elf;

// A minimal static ELF64 executable used solely to verify that the actual
// ELF loader populated the executable and initial-stack translations.
// The separate opt-in execution variant has a fixed, bounded user program.
internal static class Elf64DiagnosticImage
{
    internal const ulong CodeWord = Gen3StaticElfImage.CodeWord;
    internal const ulong UserCodeWord = Gen3StaticElfImage.UserCodeWord;
    internal const ulong SyscallCodeWord = Gen3StaticElfImage.SyscallCodeWord;
    internal static ReadOnlySpan<byte> SyscallProgram => Gen3StaticElfImage.SyscallProgram;
    internal const ulong ArgumentCount = 2;
    internal const int StackBytes = 8192;
    internal const ulong ResidentLimit = 3 * 4096;
    internal const ulong TableLimit = 8;

    internal static bool TryCreate(ulong imageBase, out byte[] image,
        out ElfLoadPolicy policy, out ulong stackTop, bool execute = false, bool syscall = false)
    {
        policy = default;
        stackTop = 0;
        if (!Gen3StaticElfImage.TryCreateDiagnostic(imageBase, out image, execute, syscall))
        {
            return false;
        }

        stackTop = imageBase + Gen3StaticElfImage.StackOffset;
        policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, ResidentLimit);
        return true;
    }

    // Disk admission follows Cosmospolitan's approved-image snapshot approach.
    // Compare the entire immutable file before allocating any process frames.
    // The same snapshot (not a regenerated or reopened image) is then mapped.
    internal static ElfLoadStatus PrepareApprovedSyscallSnapshot(ulong imageBase, ReadOnlySpan<byte> snapshot,
        Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata)
    {
        process = null;
        metadata = null;
        if (!TryCreate(imageBase, out byte[] approved, out ElfLoadPolicy policy, out ulong stackTop,
            execute: true, syscall: true))
        {
            return ElfLoadStatus.InvalidPolicy;
        }
        if (!snapshot.SequenceEqual(approved))
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        return Elf64ProcessLoader.PrepareSnapshot(snapshot, policy, ResidentLimit, stackTop, StackBytes,
            ["vmsyscall", "diagnostic"], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }

    internal static ElfLoadStatus PreparePrintSnapshot(ulong imageBase, ReadOnlySpan<byte> snapshot,
        Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata, out string message)
    {
        process = null;
        metadata = null;
        if (!Gen3StaticElfImage.TryGetPrintMessage(imageBase, snapshot, out message))
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        ulong stackTop = imageBase + Gen3StaticElfImage.StackOffset;
        var policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, ResidentLimit);
        return Elf64ProcessLoader.PrepareSnapshot(snapshot, policy, ResidentLimit, stackTop, StackBytes,
            ["print"], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }

    internal static ElfLoadStatus PrepareScriptSnapshot(ulong imageBase, ReadOnlySpan<byte> snapshot,
        string path, Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata)
    {
        process = null;
        metadata = null;
        if (!Gen3StaticElfImage.IsScriptImage(imageBase, snapshot))
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        if (path.Length > 256)
        {
            return ElfLoadStatus.InvalidPolicy;
        }
        ulong stackTop = imageBase + Gen3StaticElfImage.StackOffset;
        var policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, ResidentLimit);
        return Elf64ProcessLoader.PrepareSnapshot(snapshot, policy, ResidentLimit, stackTop, StackBytes,
            [path], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }

    internal static ElfLoadStatus PrepareFaultSnapshot(ulong imageBase, ReadOnlySpan<byte> snapshot,
        string path, ReadOnlySpan<string> arguments, Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata)
    {
        process = null;
        metadata = null;
        if (!Gen3StaticElfImage.IsFaultImage(imageBase, snapshot))
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        if (path.Length > 256 || !Gen3StaticElfImage.TryGetExpectedFaultVector(arguments, out _))
        {
            return ElfLoadStatus.InvalidPolicy;
        }
        ulong stackTop = imageBase + Gen3StaticElfImage.StackOffset;
        var policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, ResidentLimit);
        return Elf64ProcessLoader.PrepareSnapshot(snapshot, policy, ResidentLimit, stackTop, StackBytes,
            [path, arguments[0]], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }

    internal static ElfLoadStatus PrepareBudgetSnapshot(ulong imageBase, ReadOnlySpan<byte> snapshot,
        string path, ReadOnlySpan<string> arguments, Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata)
    {
        process = null;
        metadata = null;
        bool loop = Gen3StaticElfImage.IsLoopImage(imageBase, snapshot);
        if (!loop && !Gen3StaticElfImage.IsBudgetImage(imageBase, snapshot))
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        if (path.Length > 256 || !Gen3StaticElfImage.TryGetInstructionBudget(arguments, out _))
        {
            return ElfLoadStatus.InvalidPolicy;
        }
        ulong stackTop = imageBase + Gen3StaticElfImage.StackOffset;
        ulong residentLimit = ResidentLimit + (loop ? 4096UL : 0UL);
        var policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, residentLimit);
        return Elf64ProcessLoader.PrepareSnapshot(snapshot, policy, residentLimit, stackTop, StackBytes,
            [path, arguments[0]], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }

    internal static ElfLoadStatus PrepareExitSnapshot(ulong imageBase, ReadOnlySpan<byte> snapshot,
        string path, ReadOnlySpan<string> arguments, Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata)
    {
        process = null;
        metadata = null;
        if (!Gen3StaticElfImage.IsExitImage(imageBase, snapshot))
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        if (path.Length > 256 || !Gen3StaticElfImage.TryGetExpectedExitCode(arguments, out _))
        {
            return ElfLoadStatus.InvalidPolicy;
        }
        ulong stackTop = imageBase + Gen3StaticElfImage.StackOffset;
        var policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, ResidentLimit);
        return Elf64ProcessLoader.PrepareSnapshot(snapshot, policy, ResidentLimit, stackTop, StackBytes,
            [path, arguments[0]], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }

    internal static ElfLoadStatus PrepareArgsSnapshot(ulong imageBase, ReadOnlySpan<byte> snapshot,
        string path, ReadOnlySpan<string> arguments, Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata, out string message)
    {
        process = null;
        metadata = null;
        message = string.Empty;
        if (!Gen3StaticElfImage.IsArgsImage(imageBase, snapshot))
        {
            return ElfLoadStatus.InvalidExecutable;
        }
        if (path.Length > 256 || !Gen3StaticElfImage.TryGetExpectedArguments(arguments, out message))
        {
            return ElfLoadStatus.InvalidPolicy;
        }
        string[] argv = new string[arguments.Length + 1];
        argv[0] = path;
        arguments.CopyTo(argv.AsSpan(1));
        ulong stackTop = imageBase + Gen3StaticElfImage.StackOffset;
        var policy = new ElfLoadPolicy(ElfMachine.X64, imageBase, stackTop + 4096, 4096, ResidentLimit);
        return Elf64ProcessLoader.PrepareSnapshot(snapshot, policy, ResidentLimit, stackTop, StackBytes,
            argv, ["LANG=C"], new byte[16], factory, out process, out metadata);
    }

    // Use the production ELF preparation transaction. The caller owns the
    // sealed PreparedUserProcess and must retire it, including on failure.
    internal static ElfLoadStatus Prepare(ulong imageBase,
        Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata, bool execute = false, bool syscall = false)
    {
        process = null;
        metadata = null;
        if (!TryCreate(imageBase, out byte[] image, out ElfLoadPolicy policy, out ulong stackTop, execute, syscall))
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        // Deterministic auxiliary-vector bytes for a controlled diagnostic image,
        // not entropy for real user applications.
        return Elf64ProcessLoader.PrepareSnapshot(image, policy, ResidentLimit, stackTop, StackBytes,
            [syscall ? "vmsyscall" : execute ? "vmring3" : "vmelf", "diagnostic"], ["LANG=C"], new byte[16], factory, out process, out metadata);
    }
}
