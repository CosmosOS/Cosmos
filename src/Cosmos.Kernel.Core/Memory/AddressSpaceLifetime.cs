// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Adapted from the Cosmospolitan root-membership and TLB-generation protocols.

using SchedSpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.Core.Memory;

// Thread-context coordinator for a sealed, immutable process root. The
// scheduler/architecture adapter must use dense online CPU indices, prevent
// migration during a root switch, and report exit only after restoring a
// safe root. Acknowledgement is valid only after the CPU has invalidated all
// translations for this root (including any retained PCID context).
// No interrupt handler may acquire this plain lock. An IPI handler may
// complete an issued invalidation request through its lock-free mailbox. No callbacks,
// allocations, allocator calls or hardware operations occur under the lock.
internal sealed class AddressSpaceLifetime
{
    private enum State { Preparing, Sealed, Retiring, Reclaiming, Reclaimed }

    private struct CpuSlot
    {
        internal ulong Ticket { get; set; }
        internal bool Used { get; set; }
        internal bool Pending { get; set; }
        internal long _issuedGeneration;
        internal long _completedGeneration;
    }

    // A root-bound, CPU-bound capability issued only after safe exit.
    // Pass the request to the target CPU. The handler must perform the
    // actual architecture flush before publishing completion. It never
    // acquires the thread-context lock or touches allocator state.
    internal readonly struct InvalidationRequest
    {
        private readonly AddressSpaceLifetime? _owner;
        private readonly int _cpu;
        private readonly ulong _generation;

        internal InvalidationRequest(AddressSpaceLifetime owner, int cpu, ulong generation)
        {
            _owner = owner;
            _cpu = cpu;
            _generation = generation;
        }

        internal int Cpu => _cpu;
        internal bool IsIssued => _owner is not null && _generation != 0;

        internal bool TryCompleteAfterFlush(int actualCpu) =>
            _owner?.TryPublishCompletion(_cpu, actualCpu, _generation) == true;
    }

    private SchedSpinLock _lock;
    private State _state;
    private CpuSlot[]? _cpus;
    private ulong _nextTicket;
    private ulong _generation;
    private int _active;
    private int _pending;
    private bool _inactiveAccess;

    internal bool IsSealed
    {
        get
        {
            _lock.Acquire();
            try
            {
                return _state == State.Sealed;
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    internal bool TrySeal()
    {
        _lock.Acquire();
        try
        {
            if (_state != State.Preparing)
            {
                return false;
            }
            _state = State.Sealed;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    // Only an architecture adapter with stable online CPU membership may
    // configure this once. CPU hotplug must be coordinated externally.
    internal bool TryConfigureCpuTracking(int cpuCount)
    {
        if (cpuCount <= 0)
        {
            return false;
        }
        var cpus = new CpuSlot[cpuCount];
        _lock.Acquire();
        try
        {
            if (_state != State.Sealed || _cpus is not null)
            {
                return false;
            }
            _cpus = cpus;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    // Reserve membership before touching CR3. Failure after reservation
    // must retain membership until the architecture confirms safe exit.
    internal bool TryEnter(int cpu, out ulong ticket)
    {
        ticket = 0;
        _lock.Acquire();
        try
        {
            if (_state != State.Sealed || _inactiveAccess || _cpus is null || (uint)cpu >= (uint)_cpus.Length ||
                _cpus[cpu].Ticket != 0 || _nextTicket == ulong.MaxValue)
            {
                return false;
            }
            ticket = ++_nextTicket;
            _cpus[cpu].Ticket = ticket;
            _cpus[cpu].Used = true;
            _active++;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal bool TryConfirmExit(int cpu, ulong ticket)
    {
        _lock.Acquire();
        try
        {
            if (_cpus is null || (uint)cpu >= (uint)_cpus.Length || ticket == 0 ||
                _cpus[cpu].Ticket != ticket)
            {
                return false;
            }
            _cpus[cpu].Ticket = 0;
            _active--;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    // Exclusive thread-context access to the sealed inactive root. A copy
    // must bracket its whole validation and transfer in try/finally; no CPU
    // may enter and reclamation cannot start until the copy releases access.
    internal bool TryBeginInactiveAccess()
    {
        _lock.Acquire();
        try
        {
            if (_state != State.Sealed || _active != 0 || _inactiveAccess)
            {
                return false;
            }
            _inactiveAccess = true;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal void EndInactiveAccess()
    {
        _lock.Acquire();
        try
        {
            _inactiveAccess = false;
        }
        finally
        {
            _lock.Release();
        }
    }

    // One irreversible retirement generation per root instance. The root
    // identity must accompany the generation in architecture messages.
    // Even CPUs which left earlier may have retained translations.
    internal ulong RequestRetirement()
    {
        _lock.Acquire();
        try
        {
            if (_state is State.Preparing or State.Sealed)
            {
                _state = State.Retiring;
                _generation++;
                if (_cpus is not null)
                {
                    for (int i = 0; i < _cpus.Length; i++)
                    {
                        if (_cpus[i].Used)
                        {
                            _cpus[i].Pending = true;
                            _pending++;
                        }
                    }
                }
            }
            return _generation;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal bool NeedsInvalidation(int cpu, ulong generation)
    {
        _lock.Acquire();
        try
        {
            return _state == State.Retiring && generation == _generation && _cpus is not null &&
                (uint)cpu < (uint)_cpus.Length && _cpus[cpu].Pending && _cpus[cpu].Ticket == 0;
        }
        finally
        {
            _lock.Release();
        }
    }

    // Thread-context request issuance. Retrying returns the same capability,
    // so a dropped IPI does not lose the pending obligation.
    internal bool TryGetInvalidationRequest(int cpu, ulong generation, out InvalidationRequest request)
    {
        request = default;
        _lock.Acquire();
        try
        {
            if (_state != State.Retiring || generation != _generation || _cpus is null ||
                (uint)cpu >= (uint)_cpus.Length || !_cpus[cpu].Pending || _cpus[cpu].Ticket != 0)
            {
                return false;
            }
            Volatile.Write(ref _cpus[cpu]._issuedGeneration, (long)generation);
            request = new InvalidationRequest(this, cpu, generation);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    // IRQ-safe single-store acknowledgement. The CPU must have left this
    // root and flushed its translations before calling. CPU tracking is
    // immutable once configured, and a root retires exactly once.
    private bool TryPublishCompletion(int cpu, int actualCpu, ulong generation)
    {
        CpuSlot[]? cpus = _cpus;
        if (cpu != actualCpu || cpus is null || (uint)cpu >= (uint)cpus.Length || generation == 0 ||
            Volatile.Read(ref cpus[cpu]._issuedGeneration) != (long)generation)
        {
            return false;
        }
        return Interlocked.CompareExchange(ref cpus[cpu]._completedGeneration, (long)generation, 0) == 0;
    }

    // Thread context consumes only the actual completion of an issued
    // request. Posting alone never calls the allocator or frees a frame.
    internal bool TryDrainInvalidation(int cpu, ulong generation)
    {
        _lock.Acquire();
        try
        {
            if (_state != State.Retiring || generation != _generation || _cpus is null ||
                (uint)cpu >= (uint)_cpus.Length || !_cpus[cpu].Pending || _cpus[cpu].Ticket != 0 ||
                Volatile.Read(ref _cpus[cpu]._completedGeneration) != (long)generation)
            {
                return false;
            }
            Volatile.Write(ref _cpus[cpu]._issuedGeneration, 0);
            _cpus[cpu].Pending = false;
            _pending--;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal bool TryAcknowledgeInvalidation(int cpu, ulong generation)
    {
        _lock.Acquire();
        try
        {
            if (_state != State.Retiring || generation != _generation || _cpus is null ||
                (uint)cpu >= (uint)_cpus.Length || !_cpus[cpu].Pending || _cpus[cpu].Ticket != 0)
            {
                return false;
            }
            Volatile.Write(ref _cpus[cpu]._issuedGeneration, 0);
            _cpus[cpu].Pending = false;
            _pending--;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal bool IsReclaimed
    {
        get
        {
            _lock.Acquire();
            try
            {
                return _state == State.Reclaimed;
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    // Exactly one owner gets the reclamation claim. Freeing may take
    // allocator locks; perform it outside this lock, then finish the claim.
    internal bool TryClaimReclamation()
    {
        _lock.Acquire();
        try
        {
            if (_state != State.Retiring || _active != 0 || _pending != 0 || _inactiveAccess)
            {
                return false;
            }
            _state = State.Reclaiming;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal bool FinishReclamation(bool succeeded)
    {
        _lock.Acquire();
        try
        {
            if (_state != State.Reclaiming)
            {
                return false;
            }
            _state = succeeded ? State.Reclaimed : State.Retiring;
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }
}
