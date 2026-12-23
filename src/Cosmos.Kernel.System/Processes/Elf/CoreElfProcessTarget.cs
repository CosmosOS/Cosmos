// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Processes;

namespace Cosmos.Kernel.System.Processes.Elf;

// Bridges the existing filesystem/ELF transaction to Core-owned process
// memory through HAL. The caller supplies an inactive process factory.
internal sealed class CoreElfProcessTarget : IElfProcessImageTarget, IDisposable
{
    private readonly ElfLoadPolicy _policy;
    private readonly ulong _maximumResidentBytes;
    private readonly Func<ProcessPreparationPolicy, PreparedUserProcess?> _factory;
    private PreparedUserProcess? _process;
    private bool _used;

    internal CoreElfProcessTarget(ElfLoadPolicy policy, ulong maximumResidentBytes,
        Func<ProcessPreparationPolicy, PreparedUserProcess?> factory)
    {
        _policy = policy;
        _maximumResidentBytes = maximumResidentBytes;
        _factory = factory;
    }

    private ProcessMachine Architecture => _policy.Machine == ElfMachine.X64 ?
        ProcessMachine.X64 : ProcessMachine.Arm64;

    public bool Begin()
    {
        if (_used)
        {
            return false;
        }
        _used = true;
        if (_policy.Machine is not (ElfMachine.X64 or ElfMachine.Arm64))
        {
            return false;
        }
        _process = _factory(new ProcessPreparationPolicy(Architecture, _policy.UserStart,
            _policy.UserEnd, _policy.PageSize, _maximumResidentBytes));
        return _process is not null;
    }

    public bool Map(ulong address, ulong bytes) => _process?.TryMap(address, bytes) == true;
    public bool Zero(ulong address, ulong bytes) => _process?.TryZero(address, bytes) == true;
    public bool Write(ulong address, ReadOnlySpan<byte> bytes) =>
        _process is not null && _process.TryWrite(address, bytes);

    public bool Protect(ulong address, ulong bytes, ElfSegmentFlags permissions)
    {
        if (permissions != ElfSegmentFlags.Read && permissions != (ElfSegmentFlags.Read | ElfSegmentFlags.Write) &&
            permissions != (ElfSegmentFlags.Read | ElfSegmentFlags.Execute))
        {
            return false;
        }
        ProcessMemoryPermissions mapped = ProcessMemoryPermissions.Read;
        if ((permissions & ElfSegmentFlags.Write) != 0)
        {
            mapped |= ProcessMemoryPermissions.Write;
        }
        if ((permissions & ElfSegmentFlags.Execute) != 0)
        {
            mapped |= ProcessMemoryPermissions.Execute;
        }
        return _process?.TryProtect(address, bytes, mapped) == true;
    }

    public bool ReserveGuard(ulong address, ulong bytes) => _process?.TryReserveGuard(address, bytes) == true;
    public bool StageInitialThread(ElfMachine machine, ulong entryPoint, ulong stackPointer) =>
        machine == _policy.Machine && _process?.TryStageContext(Architecture, entryPoint, stackPointer) == true;
    public bool Commit(Elf64LoadPlan plan) => _process?.TrySeal(plan.EntryPoint) == true;

    // Ownership transfer only; the returned process remains unpublished.
    internal PreparedUserProcess? TakePreparedProcess()
    {
        if (_process?.IsSealed != true)
        {
            return null;
        }
        PreparedUserProcess process = _process;
        _process = null;
        return process;
    }

    public void Rollback()
    {
        _used = true;
        _process?.Dispose();
        _process = null;
    }

    public void Dispose() => Rollback();
}
