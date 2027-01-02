using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Runtime.ExceptionHandling;

/// <summary>
/// Runtime exception IDs.
/// </summary>
internal enum ExceptionIDs
{
    OutOfMemory = 1,
    NullReference = 2,
    DivideByZero = 3,
    InvalidCast = 4,
    IndexOutOfRange = 5,
    ArrayTypeMismatch = 6,
    Overflow = 7,
    Arithmetic = 8,
}

/// <summary>
/// Exception handling clauses as defined in ICodeManager.h.
/// </summary>
internal enum EHClauseKind
{
    EH_CLAUSE_TYPED = 0,   // Catch handler for specific exception type
    EH_CLAUSE_FAULT = 1,   // Finally or fault handler: runs while an exception leaves its try region
    EH_CLAUSE_FILTER = 2,  // Filter expression before catch
}

/// <summary>
/// Exception handling clause structure matching NativeAOT format.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct EHClause
{
    public EHClauseKind ClauseKind;
    public uint TryStartOffset;
    public uint TryEndOffset;
    public byte* FilterAddress;
    public byte* HandlerAddress;
    public void* TargetType;  // MethodTable* for the exception type to catch
}

/// <summary>
/// The record of one throw, in flight until the catch that takes it is over. <c>RhpThrowEx</c>
/// builds it on the stack of the thread that throws and links it in front of the thread's chain
/// (<see cref="ExceptionDispatchState.ExInfoHead"/>); <c>RhpCallCatchFunclet</c> unlinks those of the
/// frames it unwinds, once the funclet has returned.
/// </summary>
/// <remarks>
/// The offsets are those of <c>CPU/ExceptionHandling.s</c> in both native packages. So is the size,
/// <c>SIZEOF__ExInfo</c> there, which follows <see cref="Frames"/>: it holds the registers of the
/// architecture.
/// </remarks>
[StructLayout(LayoutKind.Explicit)]
internal unsafe struct ExInfo
{
    /// <summary>The throw before this one on the thread, further up the stack.</summary>
    [FieldOffset(0x00)] public ExInfo* Previous;

    /// <summary>The registers at the throw site.</summary>
    [FieldOffset(0x08)] public PAL_LIMITED_CONTEXT* ThrowContext;

    /// <summary>How it was thrown, an <c>ExKind</c> of the native stubs: <c>throw;</c> sets its rethrow flag.</summary>
    [FieldOffset(0x18)] public byte Kind;

    /// <summary>
    /// The clause whose funclet runs for this throw, a catch or a finally, as an index in its
    /// method's clause table; negative when none does, which <c>RhpThrowEx</c> starts it at.
    /// </summary>
    [FieldOffset(0x1c)] public int FuncletClauseIndex;

    /// <summary>
    /// The walk from the throw site, which both passes of the dispatch make. While a funclet runs it
    /// stays at the frame the funclet runs for. <c>RhpThrowEx</c> leaves it unset: the dispatcher
    /// starts it.
    /// </summary>
    [FieldOffset(0x20)] public StackFrameIterator Frames;

    /// <summary>
    /// Records the funclet about to run for the frame <see cref="Frames"/> is at, so an exception
    /// thrown while it does is dispatched past the frames and clauses this throw went past.
    /// </summary>
    public void EnterFunclet(int clauseIndex)
    {
        FuncletClauseIndex = clauseIndex;
    }

    /// <summary>Drops the record of a finally funclet that returned to the dispatcher.</summary>
    public void LeaveFunclet()
    {
        FuncletClauseIndex = -1;
    }
}

/// <summary>
/// One frame of a stack walk.
/// </summary>
internal unsafe struct StackFrame
{
    public nuint ReturnAddress;   // Where this frame returns to
    public nuint FramePointer;    // RBP/FP value for this frame
    public nuint StackPointer;    // RSP/SP value for this frame
}
