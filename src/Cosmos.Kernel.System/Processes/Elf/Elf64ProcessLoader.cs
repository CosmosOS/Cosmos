// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.HAL.Processes;

namespace Cosmos.Kernel.System.Processes.Elf;

// An extension of the image transaction, intended for the real isolated process
// backend. No scheduler-visible state may be published by any of these methods.
// ReserveGuard reserves the range without allocating a present user mapping.
// StageInitialThread records a non-runnable native context, not a managed Action.
// Commit transfers all ownership to the unpublished process; only a later
// process manager may publish/run it. Rollback also discards guard and context.
internal interface IElfProcessImageTarget : IElfImageTarget
{
    bool ReserveGuard(ulong address, ulong bytes);
    bool StageInitialThread(ElfMachine machine, ulong entryPoint, ulong stackPointer);
}

internal readonly record struct Elf64PreparedProcess(
    ElfMachine Machine, ulong EntryPoint, ulong StackPointer, ulong GuardStart,
    ulong StackStart, ulong StackTop, ulong MappedBytes);

// Complete System-ring orchestration. The HAL target owns the inactive
// process, and the real VFS provides the kernel-side executable snapshot.
internal static class Elf64ProcessLoader
{
    // Production preparation entry point: VFS -> ELF -> HAL -> physical
    // frames and private x64 page tables. Success transfers the sealed process
    // to the caller; it is still not a scheduler-visible or activatable process.
    internal static ElfLoadStatus PrepareX64FromPath(string path, int maximumFileBytes,
        ElfLoadPolicy policy, ulong maximumResidentBytes, ulong maximumTablePages,
        ulong stackTop, int stackBytes, ReadOnlySpan<string> arguments,
        ReadOnlySpan<string> environment, ReadOnlySpan<byte> random,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata)
    {
        process = null;
        metadata = null;
        if (policy.Machine != ElfMachine.X64 || maximumTablePages == 0 || maximumTablePages > int.MaxValue)
        {
            return ElfLoadStatus.InvalidPolicy;
        }
        using var target = new CoreElfProcessTarget(policy, maximumResidentBytes,
            preparation => PreparedUserProcess.CreateX64Inactive(preparation, maximumTablePages));
        ElfLoadStatus status = LoadFromPath(path, maximumFileBytes, policy, stackTop, stackBytes,
            arguments, environment, random, target, out metadata);
        return TakeProcess(status, target, ref metadata, out process);
    }

    // Snapshot equivalent for a caller which already owns immutable file bytes
    // and an inactive process factory. Also enables host-side backend tests.
    internal static ElfLoadStatus PrepareSnapshot(ReadOnlySpan<byte> image, ElfLoadPolicy policy,
        ulong maximumResidentBytes, ulong stackTop, int stackBytes, ReadOnlySpan<string> arguments,
        ReadOnlySpan<string> environment, ReadOnlySpan<byte> random,
        Func<ProcessPreparationPolicy, PreparedUserProcess?> factory,
        out PreparedUserProcess? process, out Elf64PreparedProcess? metadata)
    {
        using var target = new CoreElfProcessTarget(policy, maximumResidentBytes, factory);
        ElfLoadStatus status = LoadSnapshot(image, policy, stackTop, stackBytes,
            arguments, environment, random, target, out metadata);
        return TakeProcess(status, target, ref metadata, out process);
    }

    private static ElfLoadStatus TakeProcess(ElfLoadStatus status, CoreElfProcessTarget target,
        ref Elf64PreparedProcess? metadata, out PreparedUserProcess? process)
    {
        process = null;
        if (status != ElfLoadStatus.Success)
        {
            metadata = null;
            return status;
        }
        process = target.TakePreparedProcess();
        if (process is null || !metadata.HasValue)
        {
            process?.Dispose();
            process = null;
            metadata = null;
            return ElfLoadStatus.MappingFailed;
        }
        return ElfLoadStatus.Success;
    }

    internal static ElfLoadStatus LoadFromPath(string path, int maximumFileBytes,
        ElfLoadPolicy policy, ulong stackTop, int stackBytes, ReadOnlySpan<string> arguments,
        ReadOnlySpan<string> environment, ReadOnlySpan<byte> random, IElfProcessImageTarget target,
        out Elf64PreparedProcess? process)
    {
        process = null;
        ElfLoadStatus status = ElfExecutableFile.Read(path, maximumFileBytes, out byte[]? image);
        return status != ElfLoadStatus.Success ? status :
            LoadSnapshot(image!, policy, stackTop, stackBytes, arguments, environment, random, target, out process);
    }

    internal static ElfLoadStatus LoadFromPath(string path, int maximumFileBytes,
        ElfLoadPolicy policy, ulong stackTop, int stackBytes, ReadOnlySpan<string> arguments,
        ReadOnlySpan<string> environment, ReadOnlySpan<byte> random, IElfProcessImageTarget target,
        Func<string, IVfsFileHandle?> open, out Elf64PreparedProcess? process)
    {
        process = null;
        ElfLoadStatus status = ElfExecutableFile.Read(path, maximumFileBytes, open, out byte[]? image);
        return status != ElfLoadStatus.Success ? status :
            LoadSnapshot(image!, policy, stackTop, stackBytes, arguments, environment, random, target, out process);
    }

    // The buffer and vectors must remain immutable during this operation.
    // The stack is fully checked before Begin; the ELF image loader then
    // populates segments and calls CompleteTarget.Commit as a single transaction.
    internal static ElfLoadStatus LoadSnapshot(ReadOnlySpan<byte> image, ElfLoadPolicy policy,
        ulong stackTop, int stackBytes, ReadOnlySpan<string> arguments, ReadOnlySpan<string> environment,
        ReadOnlySpan<byte> random, IElfProcessImageTarget target, out Elf64PreparedProcess? process)
    {
        process = null;
        if (target is null)
        {
            return ElfLoadStatus.InvalidPolicy;
        }

        ElfLoadStatus status = Elf64InitialStackBuilder.Build(image, policy, stackTop, stackBytes,
            arguments, environment, random, out Elf64InitialStack? stack);
        if (status != ElfLoadStatus.Success)
        {
            return status;
        }
        if (stack is null)
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        var complete = new CompleteTarget(target, policy.Machine, stack);
        status = Elf64ImageLoader.Load(image, policy, complete, out Elf64LoadPlan? plan);
        if (status != ElfLoadStatus.Success)
        {
            return status;
        }
        // Elf64ImageLoader sets its plan only on successful Commit.
        if (plan is null)
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        process = new Elf64PreparedProcess(policy.Machine, plan.EntryPoint, stack.StackPointer,
            stack.GuardStart, stack.StackStart, stack.StackTop,
            plan.MappedBytes + (stack.StackTop - stack.StackStart));
        return ElfLoadStatus.Success;
    }

    // Interpose on the image-only transaction's final commit. If any of the
    // additional steps fail or throw, its existing finally block rolls back
    // EVERY mapping, guard reservation and staged native thread.
    private sealed class CompleteTarget : IElfImageTarget
    {
        private readonly IElfProcessImageTarget _target;
        private readonly ElfMachine _machine;
        private readonly Elf64InitialStack _stack;

        internal CompleteTarget(IElfProcessImageTarget target, ElfMachine machine, Elf64InitialStack stack)
        {
            _target = target;
            _machine = machine;
            _stack = stack;
        }

        public bool Begin() => _target.Begin();
        public bool Map(ulong address, ulong bytes) => _target.Map(address, bytes);
        public bool Zero(ulong address, ulong bytes) => _target.Zero(address, bytes);
        public bool Write(ulong address, ReadOnlySpan<byte> bytes) => _target.Write(address, bytes);
        public bool Protect(ulong address, ulong bytes, ElfSegmentFlags permissions) =>
            _target.Protect(address, bytes, permissions);

        public bool Commit(Elf64LoadPlan plan)
        {
            ulong length = _stack.StackTop - _stack.StackStart;
            return _target.ReserveGuard(_stack.GuardStart, _stack.StackStart - _stack.GuardStart) &&
                _target.Map(_stack.StackStart, length) &&
                _target.Zero(_stack.StackStart, length) &&
                _target.Write(_stack.StackStart, _stack.Bytes) &&
                _target.Protect(_stack.StackStart, length, _stack.Permissions) &&
                _target.StageInitialThread(_machine, plan.EntryPoint, _stack.StackPointer) &&
                _target.Commit(plan);
        }

        public void Rollback() => _target.Rollback();
    }
}
