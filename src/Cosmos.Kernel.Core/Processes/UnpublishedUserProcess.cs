// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.Core.Processes;

internal enum UserProcessArchitecture
{
    X64,
    Arm64
}

internal readonly record struct UserProcessContext(
    UserProcessArchitecture Architecture, ulong EntryPoint, ulong StackPointer);

// Process-specific context and initial stack policy only. All virtual range,
// frame ownership, mapping and protection operations belong to Core.Memory.
internal sealed class UnpublishedUserProcess : IDisposable
{
    internal const ulong PageSize = VirtualRegionMap.PageSize;
    private const UserPagePermissions Writable = UserPagePermissions.Read | UserPagePermissions.Write;
    private readonly UserProcessArchitecture _architecture;
    private VirtualMemorySpace _memory = null!;
    private ulong? _guard;
    private UserProcessContext? _context;

    private UnpublishedUserProcess(UserProcessArchitecture architecture)
    {
        _architecture = architecture;
    }

    internal static UnpublishedUserProcess? Create(UserProcessArchitecture architecture,
        ulong start, ulong end, ulong pageSize, ulong maximumBytes,
        IProcessFrameAllocator allocator, Func<IUnpublishedProcessPageTable?> tableFactory)
    {
        if (architecture is not (UserProcessArchitecture.X64 or UserProcessArchitecture.Arm64))
        {
            return null;
        }
        var process = new UnpublishedUserProcess(architecture);
        // Allocate the process owner before acquiring any private root.
        VirtualMemorySpace? memory = VirtualMemorySpace.Create(start, end, pageSize, maximumBytes, allocator, tableFactory);
        if (memory is null)
        {
            return null;
        }
        process._memory = memory;
        return process;
    }

    // Scheduler-facing lifetime remains in Core. Preparation is still
    // single-owner; the scheduler can only admit a sealed address space.
    internal AddressSpaceLifetime Lifetime => _memory.Lifetime;
    internal ulong ResidentBytes => _memory.ResidentBytes;
    internal ulong ReservedBytes => _memory.ReservedBytes;
    internal bool IsSealed => _memory.IsSealed;
    internal ulong? GuardAddress => _guard;
    internal UserProcessContext? Context => _context;
    private bool Preparing => !_context.HasValue && _memory.IsPreparing;

    internal bool TryMap(ulong address, ulong bytes) => Preparing && _memory.TryMap(address, bytes);
    internal bool TryZero(ulong address, ulong bytes) => Preparing && _memory.TryZero(address, bytes);
    internal bool TryWrite(ulong address, ReadOnlySpan<byte> bytes) => Preparing && _memory.TryWrite(address, bytes);
    internal bool TryProtect(ulong address, ulong bytes, UserPagePermissions permissions) =>
        Preparing && _memory.TryProtect(address, bytes, permissions);

    internal bool TryCopyFromInactiveUser(ulong address, Span<byte> destination) =>
        _memory.TryCopyFromInactiveUser(address, destination);
    internal bool TryCopyToInactiveUser(ulong address, ReadOnlySpan<byte> source) =>
        _memory.TryCopyToInactiveUser(address, source);

    internal bool TryReserveGuard(ulong address, ulong bytes)
    {
        if (!Preparing || _guard.HasValue || bytes != PageSize ||
            !_memory.TryReserve(address, bytes, VirtualRegionKind.Guard))
        {
            return false;
        }
        _guard = address;
        return true;
    }

    private bool FinalizedWith(ulong address, UserPagePermissions permissions) =>
        _memory.TryQuery(address, out VirtualPageInfo info) && info.IsCommitted &&
        info.IsFinalized && info.Permissions == permissions;

    internal bool TryStageContext(UserProcessArchitecture architecture, ulong entry, ulong stackPointer)
    {
        if (!Preparing || architecture != _architecture || !_guard.HasValue ||
            stackPointer % 16 != 0 || !_memory.ContainsRange(stackPointer, 1) ||
            !_memory.ContainsRange(entry, 1) || (architecture == UserProcessArchitecture.Arm64 && entry % 4 != 0) ||
            !FinalizedWith(entry, UserPagePermissions.Read | UserPagePermissions.Execute))
        {
            return false;
        }

        ulong stackPage = stackPointer & ~(PageSize - 1);
        ulong stackStart = _guard.Value + PageSize;
        if (stackPage < stackStart || (stackPage - stackStart) / PageSize >= ResidentBytes / PageSize)
        {
            return false;
        }
        for (ulong p = stackStart; p <= stackPage; p += PageSize)
        {
            if (!FinalizedWith(p, Writable))
            {
                return false;
            }
        }

        _context = new UserProcessContext(architecture, entry, stackPointer);
        return true;
    }

    internal bool TrySeal(ulong entryPoint) => _context.HasValue &&
        _context.Value.EntryPoint == entryPoint && _memory.TrySeal();

    // No physical handles leave Core. Only the sealed x64 owner with a
    // mapped RX entry and RW initial stack in one PML4 slot is eligible.
    internal bool TryGetX64DiagnosticContext(out X64InactiveProcessPageTable? table,
        out UserProcessContext context, bool requireTwoStackPages = false)
    {
        table = null;
        context = default;
        if (_context is not { } staged || staged.Architecture != UserProcessArchitecture.X64 ||
            (staged.EntryPoint >> 39) != (staged.StackPointer >> 39) ||
            !_memory.TryGetX64DiagnosticWord(staged.EntryPoint,
                UserPagePermissions.Read | UserPagePermissions.Execute, out var codeTable) ||
            !_memory.TryGetX64DiagnosticWord(staged.StackPointer, Writable, out var stackTable) ||
            codeTable is null || !ReferenceEquals(codeTable, stackTable))
        {
            return false;
        }
        if (requireTwoStackPages)
        {
            // The native syscall copy uses [stackPage-PageSize, stackPage+PageSize).
            // Only the exact guarded two-page layout is admitted. Validate both
            // physical leaves against our owned frames and finalized RW/NX policy.
            ulong stackPage = staged.StackPointer & ~(PageSize - 1);
            if (stackPage < 3 * PageSize ||
                _guard is not ulong guard || guard != stackPage - 2 * PageSize ||
                (guard >> 39) != (stackPage >> 39) ||
                !_memory.TryQuery(guard, out var guardInfo) ||
                guardInfo.Region.Kind != VirtualRegionKind.Guard || guardInfo.IsCommitted ||
                codeTable.TryGetLeafEntry(guard, out _) ||
                !_memory.TryGetX64DiagnosticWord(stackPage - PageSize, Writable, out var lowerTable) ||
                !ReferenceEquals(codeTable, lowerTable))
            {
                return false;
            }
        }
        table = codeTable;
        context = staged;
        return true;
    }

    internal bool TryRetire()
    {
        if (!_memory.TryRetire())
        {
            return false;
        }
        _context = null;
        _guard = null;
        return true;
    }

    public void Dispose()
    {
        if (!TryRetire())
        {
            throw new InvalidOperationException("Process address space is not yet quiescent.");
        }
    }
}
