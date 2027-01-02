// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Bridge;

namespace Cosmos.Kernel.Core.Runtime.ExceptionHandling;

/// <summary>
/// Walks a live stack from a captured call site towards its callers.
/// </summary>
internal unsafe struct StackFrameIterator
{
    private UnwindState _state;
    private StackFrame _frame;
    private int _count;

    /// <summary>
    /// Starts at the physical method that calls this factory.
    /// </summary>
    /// <remarks>
    /// Returns an empty iterator if the capture or the initial unwind fails.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static StackFrameIterator FromCurrentMethod()
    {
        REGDISPLAY registers = default;
        nuint ip = ContextSwitchNative.CaptureRegDisplay(&registers);
        if (ip == 0 || registers.SP == 0)
        {
            return default;
        }

        // CaptureRegDisplay saved this factory's frame. Unwind it while its stack slots
        // are still live. Leave the count at zero so MoveNext yields our caller first.
        StackFrameIterator frames = new(&registers, ip);
        return frames.StepToCaller() ? frames : default;
    }

    /// <summary>
    /// Initializes a stack walk from a register display and a return address.
    /// </summary>
    internal StackFrameIterator(REGDISPLAY* registers, nuint returnAddress)
    {
        if (registers != null)
        {
            ExceptionHelper.SeedUnwindStateFromRegDisplay(ref _state, registers, returnAddress);
            ReadFrame();
        }
    }

    /// <summary>
    /// Frames stepped to before the current one, or -1 before the first frame and after the walk ends.
    /// </summary>
    internal readonly int Index => _count - 1;

    /// <summary>
    /// The current frame, or default when the iterator is unpositioned.
    /// </summary>
    internal readonly StackFrame Current => _count > 0 ? _frame : default;

    /// <summary>
    /// Address inside the call for EH clause lookup. The saved return address can land
    /// exactly at the exclusive end of a try, including on the first frame.
    /// </summary>
    internal readonly nuint ControlPC => _count > 0 ? _frame.ReturnAddress - 1 : 0;

    /// <summary>
    /// Starts the walk over from a throw site. Writes the iterator in place: a new one assigned over
    /// it would first take its size on the stack of the dispatcher, for as long as the catch runs.
    /// </summary>
    internal void Start(PAL_LIMITED_CONTEXT* context)
    {
        this = default;
        ExceptionHelper.InitUnwindStateFromContext(ref _state, context);
        ReadFrame();
    }

    /// <summary>
    /// Advances the iterator to the next stack frame.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if <see cref="Current"/> contains a valid frame, or
    /// <see langword="false"/> if the walk has ended or cannot continue.
    /// </returns>
    internal bool MoveNext()
    {
        if (_count >= ExceptionHelper.MAX_STACK_FRAMES || (_count != 0 && !StepToCaller())
            || _frame.ReturnAddress == 0 || _frame.StackPointer == 0)
        {
            _frame = default;
            _count = 0;
            return false;
        }

        _count++;
        return true;
    }

    /// <summary>
    /// Takes the place of the current frame for the one <paramref name="other"/> is at, with the
    /// registers it found there. <see cref="Index"/> stays that of this walk.
    /// </summary>
    internal void MoveTo(in StackFrameIterator other)
    {
        _state = other._state;
        _frame = other._frame;
    }

    /// <summary>
    /// Attempts to retrieve the register state of the current stack frame.
    /// </summary>
    /// <param name="destination">A pointer to the register display to populate.</param>
    /// <returns>
    /// <see langword="true"/> if the register display was populated, or
    /// <see langword="false"/> if there is no current frame or
    /// <paramref name="destination"/> is null.
    /// </returns>
    internal bool TryGetRegisterDisplay(REGDISPLAY* destination)
    {
        if (_count == 0 || destination == null)
        {
            return false;
        }

        ExceptionHelper.ProjectRegDisplay(ref _state, destination);
        return true;
    }

    private void ReadFrame()
    {
        _frame.ReturnAddress = _state.ReturnAddress;
        _frame.StackPointer = _state.StackPointer;
        _frame.FramePointer = _state.GetRegValue(CfiArch.FramePointerReg);
    }

    private bool StepToCaller()
    {
        // Preserve the dispatcher's raw return PC for CFI. Never switch to an FP chain on
        // missing CFI: an intervening frameless method can leave a stale frame register.
        if (!ExceptionHelper.UnwindOneFrameWithCFI(ref _state, _frame.ReturnAddress))
        {
            return false;
        }

        // An ARM64 leaf can return via LR without changing SP. A repeated PC with a
        // higher SP is also valid (recursion). Reject a stationary or backward walk.
        if (_state.StackPointer < _frame.StackPointer
            || (_state.StackPointer == _frame.StackPointer && _state.ReturnAddress == _frame.ReturnAddress))
        {
            return false;
        }

        ReadFrame();
        return true;
    }
}
