// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Processes;

namespace Cosmos.Kernel.HAL.Processes;

internal enum ProcessMachine { X64, Arm64 }

[Flags]
internal enum ProcessMemoryPermissions { Read = 1, Write = 2, Execute = 4 }

internal readonly record struct ProcessPreparationPolicy(
    ProcessMachine Machine, ulong UserStart, ulong UserEnd, ulong PageSize, ulong MaximumResidentBytes);

internal readonly record struct PreparedUserContext(
    ProcessMachine Architecture, ulong EntryPoint, ulong StackPointer);

// HAL boundary for the inactive address space. Core remains the sole owner of
// frame allocation, page mappings, context validation and teardown.
internal sealed class PreparedUserProcess : IDisposable
{
    private UnpublishedUserProcess _owner = null!;

    private PreparedUserProcess() { }

    private static Func<X64KernelRootTemplate?>? s_captureKernelRoot;

    // The architecture initializer installs this once before any user
    // process preparation. There is intentionally no host-test native call.
    internal static void RegisterX64KernelRootProvider(Func<X64KernelRootTemplate?> provider)
    {
        s_captureKernelRoot = provider;
    }

    internal static PreparedUserProcess? CreateX64Inactive(ProcessPreparationPolicy policy, ulong maximumTablePages)
    {
        if (policy.Machine != ProcessMachine.X64 || maximumTablePages == 0 || maximumTablePages > int.MaxValue)
        {
            return null;
        }
        // Production must never silently build a user-only root.
        X64KernelRootTemplate? kernelMappings = s_captureKernelRoot?.Invoke();
        return kernelMappings is null ? null :
            CreateX64Inactive(policy, maximumTablePages, new KernelProcessFrameAllocator(), kernelMappings);
    }

    // Explicit allocator/template for inactive host-side tests. A null
    // template remains useful for the existing user-only table tests.
    internal static PreparedUserProcess? CreateX64Inactive(ProcessPreparationPolicy policy, ulong maximumTablePages,
        IProcessFrameAllocator allocator, X64KernelRootTemplate? kernelMappings = null)
    {
        if (policy.Machine != ProcessMachine.X64 || maximumTablePages == 0 || maximumTablePages > int.MaxValue)
        {
            return null;
        }
        return Create(policy, () => X64InactiveProcessPageTable.Create(allocator, maximumTablePages, kernelMappings), allocator);
    }

    internal static PreparedUserProcess? Create(ProcessPreparationPolicy policy,
        Func<IUnpublishedProcessPageTable?> tableFactory) =>
        Create(policy, tableFactory, new KernelProcessFrameAllocator());

    internal static PreparedUserProcess? Create(ProcessPreparationPolicy policy,
        Func<IUnpublishedProcessPageTable?> tableFactory, IProcessFrameAllocator allocator)
    {
        if (policy.Machine is not (ProcessMachine.X64 or ProcessMachine.Arm64))
        {
            return null;
        }
        var process = new PreparedUserProcess();
        var owner = UnpublishedUserProcess.Create(ToCore(policy.Machine), policy.UserStart,
            policy.UserEnd, policy.PageSize, policy.MaximumResidentBytes, allocator, tableFactory);
        if (owner is null)
        {
            return null;
        }
        process._owner = owner;
        return process;
    }

    private static UserProcessArchitecture ToCore(ProcessMachine machine) =>
        machine == ProcessMachine.X64 ? UserProcessArchitecture.X64 : UserProcessArchitecture.Arm64;

    internal UnpublishedUserProcess CoreOwner => _owner;
    internal ulong ResidentBytes => _owner.ResidentBytes;
    internal ulong ReservedBytes => _owner.ReservedBytes;
    internal bool IsSealed => _owner.IsSealed;
    internal ulong? GuardAddress => _owner.GuardAddress;
    internal PreparedUserContext? Context => _owner.Context is { } context
        ? new PreparedUserContext(context.Architecture == UserProcessArchitecture.X64
            ? ProcessMachine.X64 : ProcessMachine.Arm64, context.EntryPoint, context.StackPointer)
        : null;

    internal bool TryMap(ulong address, ulong bytes) => _owner.TryMap(address, bytes);
    internal bool TryZero(ulong address, ulong bytes) => _owner.TryZero(address, bytes);
    internal bool TryWrite(ulong address, ReadOnlySpan<byte> bytes) => _owner.TryWrite(address, bytes);
    internal bool TryProtect(ulong address, ulong bytes, ProcessMemoryPermissions permissions)
    {
        if (permissions != ProcessMemoryPermissions.Read &&
            permissions != (ProcessMemoryPermissions.Read | ProcessMemoryPermissions.Write) &&
            permissions != (ProcessMemoryPermissions.Read | ProcessMemoryPermissions.Execute))
        {
            return false;
        }
        var mapped = UserPagePermissions.Read;
        if ((permissions & ProcessMemoryPermissions.Write) != 0)
        {
            mapped |= UserPagePermissions.Write;
        }
        if ((permissions & ProcessMemoryPermissions.Execute) != 0)
        {
            mapped |= UserPagePermissions.Execute;
        }
        return _owner.TryProtect(address, bytes, mapped);
    }

    internal bool TryCopyFromInactiveUser(ulong address, Span<byte> destination) =>
        _owner.TryCopyFromInactiveUser(address, destination);
    internal bool TryCopyToInactiveUser(ulong address, ReadOnlySpan<byte> source) =>
        _owner.TryCopyToInactiveUser(address, source);

    internal bool TryReserveGuard(ulong address, ulong bytes) => _owner.TryReserveGuard(address, bytes);
    internal bool TryStageContext(ProcessMachine machine, ulong entry, ulong stackPointer) =>
        (machine is ProcessMachine.X64 or ProcessMachine.Arm64) &&
        _owner.TryStageContext(ToCore(machine), entry, stackPointer);
    internal bool TrySeal(ulong entryPoint) => _owner.TrySeal(entryPoint);
    public void Dispose() => _owner.Dispose();
}
