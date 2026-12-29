using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Runtime.GcInfo;
using Cosmos.Kernel.Core.Scheduler;
using Unsafe = System.Runtime.CompilerServices.Unsafe;

namespace Cosmos.Kernel.Core.Runtime.ExceptionHandling;

/// <summary>
/// Core exception handling implementation.
/// </summary>
internal static unsafe partial class ExceptionHelper
{
    // Maximum stack frames to walk: a guard against a corrupt frame chain, the walk ends at
    // the bottom of the stack first. Deep enough for a throw a few hundred frames below its
    // catch, as an interpreter's error raised from nested callbacks is.
    internal const int MAX_STACK_FRAMES = 4096;

    // Assembly funclet callers - use nint for object reference since P/Invoke doesn't support object.
    [LibraryImport("*", EntryPoint = "RhpCallCatchFunclet")]
    [SuppressGCTransition]
    private static partial void* RhpCallCatchFunclet(nint exceptionPtr, void* handlerAddress, void* pRegDisplay, void* pExInfo);

    [LibraryImport("*", EntryPoint = "RhpCallFilterFunclet")]
    [SuppressGCTransition]
    private static partial nint RhpCallFilterFunclet(nint exceptionPtr, void* filterAddress, void* pRegDisplay);

    [LibraryImport("*", EntryPoint = "RhpCallFinallyFunclet")]
    [SuppressGCTransition]
    private static partial void RhpCallFinallyFunclet(void* handlerAddress, void* pRegDisplay);

    // The dispatcher's state for the boot code, before it is a scheduler thread (see State).
    private static ExceptionDispatchState s_bootState;

    // Whether every throw is told on the serial port (its message and where it was thrown), and
    // the handler found for it: for debugging the dispatcher, whose crash would otherwise lose
    // the exception. Off, only an exception nothing catches is told: a line costs ~90 µs per
    // character over a 115200-baud UART, and code that catches what it throws (a script engine
    // running a page) throws dozens of times a second.
    internal static bool s_traceThrows;

    /// <summary>
    /// The dispatcher's state for the running thread: the scheduler thread's own once one runs,
    /// the boot code's before. A thread throws, unwinds and catches on its own stack, so its
    /// ExInfo chain and its dispatch guard are its own; shared, a thread preempted inside a
    /// dispatch made the next thread's throw a "recursive" one, and a <c>throw;</c> rethrew
    /// whichever thread had thrown last (valentinbreiz/nativeaot-patcher#440).
    /// </summary>
    internal static ref ExceptionDispatchState State
    {
        get
        {
            if (CosmosFeatures.SchedulerEnabled && SchedulerManager.CurrentCpuState?.CurrentThread is { } current)
            {
                return ref current.GetExceptionDispatchState();
            }

            return ref s_bootState;
        }
    }

    // Arch-specific hooks — defined in ExceptionHelper.X64.cs / ExceptionHelper.ARM64.cs.

    /// <summary>
    /// Seed an <see cref="UnwindState"/> from the throw-site <see cref="PAL_LIMITED_CONTEXT"/>
    /// captured by <c>RhpThrowEx</c>: copy the callee-saved registers (plus SP and IP) into the
    /// register table, then set every per-register rule to <c>SameValue</c>.
    /// </summary>
    internal static partial void InitUnwindStateFromContext(ref UnwindState state, PAL_LIMITED_CONTEXT* pContext);

    /// <summary>
    /// Pin the frame register (RBP on x64, FP on ARM64) to <paramref name="framePointer"/> in the
    /// REGDISPLAY a funclet runs against.
    /// </summary>
    private static partial void PinFrameRegister(REGDISPLAY* regDisplay, nuint framePointer);

    /// <summary>
    /// Fill a <see cref="REGDISPLAY"/> from the current register values in <paramref name="s"/>.
    /// On x64 the <c>pRxx</c> save-location pointers are wired to point at the value slots inside
    /// <paramref name="rd"/> itself. Used by the precise GC stack scan and by the exception
    /// dispatcher when it hands a REGDISPLAY to a filter/finally/catch funclet.
    /// </summary>
    internal static partial void ProjectRegDisplay(ref UnwindState s, REGDISPLAY* rd);

    /// <summary>
    /// Seed an <see cref="UnwindState"/> from a <see cref="REGDISPLAY"/> and an instruction pointer,
    /// ready for <see cref="UnwindOneFrameWithCFI"/>. All register rules start as <c>SameValue</c>.
    /// </summary>
    internal static partial void SeedUnwindStateFromRegDisplay(ref UnwindState s, REGDISPLAY* rd, nuint ip);

    /// <summary>
    /// Managed entry point for a thrown exception, called from <c>RhThrowEx</c> (the assembly stub)
    /// with the throw-site register context. Walks the stack, runs filters and finally funclets,
    /// and transfers to the catch handler; if nothing catches it, halts.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowExceptionWithContext(Exception ex, nuint throwAddress, nuint throwRbp, nuint throwRsp, ExInfo* pExInfo)
    {
        if (ex is null)
        {
            FailFast("Null exception", ex);
            return;
        }

        // Guard against an exception thrown while this thread is already dispatching one.
        ref ExceptionDispatchState state = ref State;
        if (state.IsHandlingException)
        {
            FailFast("Recursive exception", ex);
            return;
        }
        state.IsHandlingException = true;

        // Before the stack walk, in case the walk crashes.
        if (s_traceThrows)
        {
            WriteThrow(ex, throwAddress, throwRbp, throwRsp);
        }

        DispatchExceptionWithContext(ex, throwAddress, throwRbp, throwRsp, pExInfo);

        // DispatchExceptionWithContext transfers to the handler on success; it only returns here
        // when no handler covered the throw.
        if (!s_traceThrows)
        {
            WriteThrow(ex, throwAddress, throwRbp, throwRsp);
        }

        Serial.WriteString("\n*** UNHANDLED EXCEPTION ***\n");
        Serial.WriteString("No catch handler found. System halting...\n");
        FailFast("Unhandled exception", ex);
    }

    /// <summary>Tells the serial port what was thrown, and where.</summary>
    private static void WriteThrow(Exception ex, nuint throwAddress, nuint throwRbp, nuint throwRsp)
    {
        Serial.WriteString("\n=== DOTNET EXCEPTION THROWN ===\n");
        // Avoid GetType().Name — it allocates.
        string? msg = ex.Message;
        if (msg is not null)
        {
            Serial.WriteString("Message: ");
            Serial.WriteString(msg);
            Serial.WriteString("\n");
        }
        Serial.WriteString("Exception at 0x");
        Serial.WriteNumber(throwAddress);
        Serial.WriteString("\n");
        Serial.WriteString("RBP: 0x");
        Serial.WriteNumber(throwRbp);
        Serial.WriteString("\n");
        Serial.WriteString("RSP: 0x");
        Serial.WriteNumber(throwRsp);
        Serial.WriteString("\n");
    }

    /// <summary>
    /// Two-pass exception dispatch from the throw-site context: pass 1 walks the stack to find a
    /// handler (unwinding the register state at each frame so filters can run); pass 2 walks it
    /// again to run the finally funclets of the try regions the exception leaves
    /// (<see cref="RunFinallyFunclets"/>), then transfers to the catch handler via
    /// <see cref="InvokeCatchHandler"/>, which does not return. Returns only when no handler was
    /// found (or the throw-site frame pointer was missing); the finally funclets do not run then,
    /// as in NativeAOT, which fails fast on an unhandled exception before its second pass.
    /// </summary>
    private static void DispatchExceptionWithContext(Exception ex, nuint throwAddress, nuint throwRbp, nuint throwRsp, ExInfo* pExInfo)
    {
        // No frame pointer from the throw-site context → can't walk the stack.
        if (throwRbp == 0)
        {
            return;
        }

        // REGDISPLAY built from the unwound register state, passed to filter / catch funclets.
        REGDISPLAY regDisplay = default;
        REGDISPLAY* pRegDisplay = null;

        // Seed the CFI unwind state from the throw-site context.
        UnwindState unwindState = default;
        PAL_LIMITED_CONTEXT* pThrowContext = null;
        if (pExInfo != null)
        {
            pThrowContext = pExInfo->ThrowContext;
            if (pThrowContext != null)
            {
                InitUnwindStateFromContext(ref unwindState, pThrowContext);
            }
        }

        StackFrame throwFrame;
        throwFrame.FramePointer = throwRbp;
        throwFrame.StackPointer = throwRsp;
        throwFrame.ReturnAddress = throwAddress;

        // Pass 1: walk the frame-pointer chain looking for a handler, unwinding registers as we go.
        StackFrame catchFrame = default;
        EHClause catchClause = default;
        int catchClauseIndex = -1;
        int catchFrameIndex = -1;
        bool foundHandler = false;

        RunningFunclets runningFunclets = new(pExInfo);
        nuint tracedFuncletMethod = 0;
        nuint tracedFuncletFramePointer = 0;

        StackFrame frame = throwFrame;
        int frameCount = 0;
        while (frameCount < MAX_STACK_FRAMES && frame.FramePointer != 0)
        {
            // Refresh the REGDISPLAY from the current unwind state so a filter can be evaluated.
            // Filter funclets run on the current frame's establisher, so we pin the frame pointer
            // and SP to `frame.FramePointer` regardless of what the CFI unwind resolved them to.
            if (pThrowContext != null)
            {
                pRegDisplay = &regDisplay;
                ProjectRegDisplay(ref unwindState, pRegDisplay);
                PinFrameRegister(pRegDisplay, frame.FramePointer);
                regDisplay.SP = frame.FramePointer;
            }

            // Does this frame have a handler covering the call that threw? Not if it is a frame
            // of a throw whose funclet is running, and not that funclet's clause again.
            // Probe one byte back into the call: every ReturnAddress here — including frame 0's
            // throwAddress, captured as RhpThrowEx's return address — points at the instruction
            // AFTER the call, and clause try-ends are exclusive, so a call ending a try region
            // would otherwise miss its handler (#387). RyuJIT pads such calls with nop/int3
            // today, making this adjustment behavior-preserving on the current codegen.
            if (runningFunclets.TryEnterFrame(frame.StackPointer, out int lastPassedClause)
                && TryGetFrameClauses(frame.ReturnAddress - 1, lastPassedClause, out FrameClauses clauses))
            {
                // A funclet shares the frame pointer of its method, whose own frame comes further
                // up: the method goes into the stack trace once for both.
                if (clauses.MethodStart != tracedFuncletMethod || frame.FramePointer != tracedFuncletFramePointer)
                {
                    AppendToStackTrace(ex, clauses.MethodStart);
                    if (clauses.IsFunclet)
                    {
                        tracedFuncletMethod = clauses.MethodStart;
                        tracedFuncletFramePointer = frame.FramePointer;
                    }
                }

                if (TryFindHandler(ex, ref clauses, out EHClause clause, out int clauseIndex, pRegDisplay))
                {
                    if (s_traceThrows)
                    {
                        Serial.WriteString("[EH] Handler found at 0x");
                        Serial.WriteHex((nuint)clause.HandlerAddress);
                        Serial.WriteString("\n");
                    }

                    catchFrame = frame;
                    catchClause = clause;
                    catchClauseIndex = clauseIndex;
                    catchFrameIndex = frameCount;
                    foundHandler = true;
                    break;
                }
            }

            // Step to the caller. CFI (the .eh_frame unwinder) is the source of truth: it works
            // regardless of whether the current method keeps RBP/X29 (RyuJIT omits the frame
            // pointer on methods with no EH, small frames, no localloc, no address-taken locals —
            // the managed equivalent of `-fomit-frame-pointer`; tail-called methods don't even
            // get their own frame). The frame-pointer chain breaks across any such intermediate,
            // so we drive the walk from CFI and reserve `UnwindOneFrame` for the (defensive)
            // case where there is no throw context to seed the unwind state with.
            if (pThrowContext != null)
            {
                if (!UnwindToCaller(ref unwindState, ref frame))
                {
                    break;   // No CFI for this IP — can't unwind further precisely.
                }
            }
            else if (!UnwindOneFrame(ref frame))
            {
                break;
            }

            frameCount++;
        }

        if (!foundHandler)
        {
            return;
        }

        // Pass 2, from the throw-site context the walk rebuilds each frame's registers from:
        // without it, the catch below fails fast anyway.
        if (pThrowContext != null)
        {
            RunFinallyFunclets(pThrowContext, throwFrame, catchFrameIndex, catchClauseIndex, pExInfo);

            // Build the REGDISPLAY the catch funclet runs with — and that RhpCallCatchFunclet
            // resumes the catching method from once the funclet returns. The pass 1 walk that
            // landed on the catching frame already reconstructed its body register state at the
            // call that threw, so `unwindState` carries the callee-saved registers and the resume
            // SP directly — that's what `ProjectRegDisplay` copies in (and, on x64, what it wires
            // the pRxx pointers to point at). The frame pointer is overridden separately:
            // `catchFrame.FramePointer` was derived from the same CFI walk, so the two should
            // agree, but we pin it explicitly to match what the funclet expects to find at
            // function entry (`push rbp; mov rbp, rsp` semantics on x64; the establisher's X29 on
            // ARM64).
            pRegDisplay = &regDisplay;
            ProjectRegDisplay(ref unwindState, pRegDisplay);
            PinFrameRegister(pRegDisplay, catchFrame.FramePointer);

            // The record lasts as long as the catch: RhpCallCatchFunclet unlinks the ExInfo once
            // the funclet returns.
            pExInfo->EnterFunclet(catchFrame.StackPointer, catchClauseIndex);
        }

        InvokeCatchHandler(ex, ref catchClause, pExInfo, pRegDisplay);
        // InvokeCatchHandler jumps to the resume address and does not return.
    }

    /// <summary>
    /// The first half of pass 2: walks the frames again from the throw site to the catching frame
    /// and runs, innermost first, the finally (and fault) funclets of the try regions covering
    /// each frame's call site — in the catching frame only those listed before the catching
    /// clause, which are nested inside its try region. The frames and clauses pass 1 went past
    /// for a running funclet are passed again.
    /// </summary>
    private static void RunFinallyFunclets(PAL_LIMITED_CONTEXT* pThrowContext, StackFrame frame, int catchFrameIndex, int catchClauseIndex, ExInfo* pExInfo)
    {
        UnwindState unwindState = default;
        InitUnwindStateFromContext(ref unwindState, pThrowContext);

        RunningFunclets runningFunclets = new(pExInfo);
        REGDISPLAY regDisplay = default;
        for (int frameIndex = 0; ; frameIndex++)
        {
            if (runningFunclets.TryEnterFrame(frame.StackPointer, out int lastPassedClause)
                && TryGetFrameClauses(frame.ReturnAddress - 1, lastPassedClause, out FrameClauses clauses))
            {
                // A finally funclet runs on its frame's registers, as a filter does in pass 1.
                ProjectRegDisplay(ref unwindState, &regDisplay);
                PinFrameRegister(&regDisplay, frame.FramePointer);

                int clauseLimit = frameIndex == catchFrameIndex ? catchClauseIndex : int.MaxValue;
                while (clauses.MoveNext(out EHClause clause, out int clauseIndex) && clauseIndex < clauseLimit)
                {
                    if (clause.ClauseKind == EHClauseKind.EH_CLAUSE_FAULT)
                    {
                        InvokeFinallyHandler(clause.HandlerAddress, clauseIndex, frame.StackPointer, &regDisplay, pExInfo);
                    }
                }
            }

            if (frameIndex == catchFrameIndex || !UnwindToCaller(ref unwindState, ref frame))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Steps <paramref name="frame"/> to its caller with the CFI unwinder, carrying
    /// <paramref name="state"/> along. Returns <c>false</c> when no CFI covers the frame's IP.
    /// </summary>
    private static bool UnwindToCaller(ref UnwindState state, ref StackFrame frame)
    {
        if (!UnwindOneFrameWithCFI(ref state, frame.ReturnAddress))
        {
            return false;
        }

        frame.ReturnAddress = state.ReturnAddress;
        frame.FramePointer = state.GetRegValue(CfiArch.FramePointerReg);
        frame.StackPointer = state.StackPointer;
        return true;
    }

    /// <summary>
    /// Steps one frame up the frame-pointer chain: <c>[RBP]</c> holds the caller's saved RBP and
    /// <c>[RBP+8]</c> the return address. Returns <c>false</c> at the bottom of the chain or on a
    /// frame pointer / return address that doesn't look valid.
    /// </summary>
    private static bool UnwindOneFrame(ref StackFrame frame)
    {
        nuint* rbpPtr = (nuint*)frame.FramePointer;
        if (rbpPtr == null || frame.FramePointer < 0x1000)
        {
            Serial.WriteString("[EH] Corrupt frame pointer, stopping stack walk\n");
            return false;
        }

        nuint savedRbp = rbpPtr[0];
        nuint returnAddr = rbpPtr[1];

        // savedRbp == 0 is the bottom of the chain.
        if (savedRbp == 0)
        {
            return false;
        }

        if (returnAddr == 0 || returnAddr < 0x1000)
        {
            Serial.WriteString("[EH] Corrupt return address, stopping stack walk\n");
            return false;
        }

        frame.FramePointer = savedRbp;
        frame.StackPointer = savedRbp + 16;  // approximate RSP after `pop rbp; ret`
        frame.ReturnAddress = returnAddr;
        return true;
    }

    /// <summary>
    /// Looks for the clause of <paramref name="clauses"/> that catches <paramref name="ex"/>: a typed
    /// catch, or a <c>when</c>-filter clause whose filter accepts it (<see cref="FilterAccepts"/>,
    /// against <paramref name="pRegDisplay"/> when non-null). Finally and fault clauses do not catch:
    /// pass 2 runs them on the way to the catch. <paramref name="clauseIndex"/> is the clause's
    /// position in the method's clause table.
    /// </summary>
    private static bool TryFindHandler(Exception ex, ref FrameClauses clauses, out EHClause clause, out int clauseIndex, REGDISPLAY* pRegDisplay)
    {
        while (clauses.MoveNext(out clause, out clauseIndex))
        {
            if (clause.ClauseKind == EHClauseKind.EH_CLAUSE_FAULT)
            {
                continue;
            }

            // A typed clause catches its type and the types derived from it, nothing else:
            // `catch (A) {} catch (B) {}` must leave a B to the second clause.
            if (clause.ClauseKind == EHClauseKind.EH_CLAUSE_TYPED
                && Casting.RhTypeCast_IsInstanceOfClass(ex, (Internal.Runtime.MethodTable*)clause.TargetType) is null)
            {
                continue;
            }

            // A `when`-filter clause matches only if its filter accepts the exception, and that
            // needs a register context to run the funclet against.
            if (clause.ClauseKind == EHClauseKind.EH_CLAUSE_FILTER
                && (pRegDisplay == null || clause.FilterAddress == null || !FilterAccepts(ex, clause.FilterAddress, pRegDisplay)))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Runs a filter funclet via <see cref="RhpCallFilterFunclet"/>. An exception that escapes the
    /// filter ends here and counts as a refusal, as in .NET.
    /// </summary>
    private static bool FilterAccepts(Exception ex, byte* filterAddress, REGDISPLAY* pRegDisplay)
    {
        // The funclet is program code: an exception thrown while it runs is a dispatch of its own
        // rather than a recursive one.
        ref ExceptionDispatchState state = ref State;
        state.IsHandlingException = false;

        bool accepts;
        try
        {
            accepts = RhpCallFilterFunclet(Unsafe.As<Exception, nint>(ref ex), filterAddress, pRegDisplay) != 0;
        }
        catch (Exception)
        {
            accepts = false;
        }

        state.IsHandlingException = true;
        return accepts;
    }

    /// <summary>
    /// Appends the method starting at <paramref name="methodStart"/> to the exception's stack trace,
    /// when the kernel carries the metadata that names it.
    /// </summary>
    private static void AppendToStackTrace(Exception ex, nuint methodStart)
    {
        if (StackTraceMetadata.IsSupported
            && StackTraceMetadata.TryGetMethodNameFromStartAddress(methodStart, out string methodName))
        {
            ref string? stackTraceString = ref StackTraceMetadata.GetStackTraceString(ex);
            stackTraceString = stackTraceString is null
                ? methodName
                : $"{stackTraceString}{Environment.NewLine}at {methodName}";
        }
    }

    /// <summary>
    /// The EH clauses of a frame that cover <paramref name="instructionPointer"/>, past
    /// <paramref name="lastPassedClause"/> when a running funclet's dispatch went past clauses of the
    /// frame (see <see cref="RunningFunclets"/>). Returns <c>false</c> when no LSDA describes the
    /// method.
    /// </summary>
    private static bool TryGetFrameClauses(nuint instructionPointer, int lastPassedClause, out FrameClauses clauses)
    {
        if (!MethodGcInfoLookup.TryGetMethodLSDA(instructionPointer, out nuint methodStart, out byte* pLSDA, out bool isFunclet))
        {
            clauses = default;
            return false;
        }

        clauses = new FrameClauses(pLSDA, methodStart, isFunclet, (uint)(instructionPointer - methodStart), lastPassedClause);
        return true;
    }

    /// <summary>
    /// Unwind one frame using DWARF CFI: looks up the method's FDE/CIE via the
    /// <c>.eh_frame</c> walker, seeds the CFA + RA rule for function entry, replays the CIE initial
    /// instructions then the FDE's body up to <paramref name="returnAddress"/>, and resolves the
    /// resulting rules into caller-side register values.
    /// </summary>
    internal static bool UnwindOneFrameWithCFI(ref UnwindState state, nuint returnAddress)
    {
        if (!MethodGcInfoLookup.TryGetMethodCFI(returnAddress, out MethodGcInfoLookup.MethodCFIInfo cfi))
        {
            return false;
        }

        if (!DwarfCfiParser.ParseCIE(cfi.pCIE, out int codeAlignFactor, out int dataAlignFactor,
                                     out byte returnAddressReg, out byte* initialInstructions, out byte* initialInstructionsEnd))
        {
            return false;
        }

        // Each frame's FDE describes only its own saves, so rules replayed for the previous
        // frame must not leak into this one: a frameless shim (e.g. RhCollect's two-instruction
        // `push rax; call` body) would inherit its callee's AtCfaOffset rules and "restore"
        // registers from slots its frame doesn't have — handing the GC's precise stack scan and
        // the exception dispatcher garbage register values (return addresses, spilled scratch)
        // as callee-saved state. Reset every rule to SameValue; this FDE re-adds its own saves.
        DwarfCfiParser.InitRegRulesSameValue(ref state);

        // Default CFA + RA rule at function entry. On x64 the RA pseudo-reg lives at CFA-8; on
        // ARM64 LR is a normal reg and SameValue is the seeded default, so the SetRegLocation call
        // is a no-op there, letting the FDE's prologue rules describe where LR was spilled.
        state.CfaRegister = CfiArch.CfaRegAtEntry;
        state.CfaOffset = CfiArch.CfaOffsetAtEntry;
        state.SetRegLocation(returnAddressReg, CfiArch.RaInitRule, CfiArch.RaInitOffset);

        if (initialInstructions != null && initialInstructionsEnd != null)
        {
            DwarfCfiParser.ParseCFIInstructions(initialInstructions, initialInstructionsEnd,
                                                cfi.MethodStart, returnAddress,
                                                codeAlignFactor, dataAlignFactor, ref state);
        }
        DwarfCfiParser.ParseCFIInstructions(cfi.pFDEInstrs, cfi.pFDEInstrsEnd,
                                            cfi.MethodStart, returnAddress,
                                            codeAlignFactor, dataAlignFactor, ref state);

        DwarfCfiParser.ApplyUnwindRules(ref state);
        return true;
    }

    /// <summary>
    /// Tells a walk up the stack which frames and clauses the throws whose funclet is still running
    /// went past.
    /// </summary>
    /// <remarks>
    /// A funclet, a catch or a finally the second pass entered, runs on top of the dispatcher, itself
    /// on top of the frames of its throw. An exception thrown while it runs, a <c>throw;</c> or a new
    /// exception, so walks back from the funclet through that throw's frames: they are unwound as far
    /// as the program goes, and must not see it. In the frame the funclet belongs to, the clauses the
    /// first dispatch went past, the funclet's and those listed before it, must neither catch it nor
    /// run again.
    /// <para>
    /// Each throw's <see cref="ExInfo"/> holds the record of its funclet, and the chain links the
    /// throws newest first, so in the order a walk meets them. Frames are told apart by their stack
    /// pointer: a funclet has the frame pointer of its method, and a <c>try</c> inside a <c>catch</c>
    /// has its clauses in the funclet's frame, not in the method's.
    /// </para>
    /// </remarks>
    private struct RunningFunclets
    {
        private ExInfo* _throw;

        public RunningFunclets(ExInfo* current)
        {
            _throw = current == null ? null : current->Previous;
        }

        /// <summary>
        /// Steps to the frame at <paramref name="stackPointer"/>. Returns <c>false</c> when it is one
        /// a running funclet's throw unwound; otherwise <paramref name="lastPassedClause"/> is the
        /// clause whose funclet runs for that frame, or -1.
        /// </summary>
        public bool TryEnterFrame(nuint stackPointer, out int lastPassedClause)
        {
            while (_throw != null && (_throw->FuncletClauseIndex < 0 || _throw->FuncletFrameSP < stackPointer))
            {
                _throw = _throw->Previous;
            }

            lastPassedClause = -1;
            if (_throw == null || stackPointer < (nuint)_throw)
            {
                return true;
            }

            if (stackPointer < _throw->FuncletFrameSP)
            {
                return false;
            }

            lastPassedClause = _throw->FuncletClauseIndex;
            return true;
        }
    }

    /// <summary>
    /// The EH clauses of one frame whose try region covers its call site, innermost first, read
    /// from the method's LSDA clause table (NativeAOT's encoding: ILCompiler's EncodeEHInfo). The
    /// clauses the dispatch of a funclet running for the frame went past are left out: that
    /// funclet's clause and those listed before it, then the clauses sharing its try region, the
    /// other catches of its try (ILCompiler separates distinct try regions at the same native
    /// offsets with an empty marker clause).
    /// </summary>
    private struct FrameClauses
    {
        /// <summary>Where the method starts, for a funclet's frame too.</summary>
        public readonly nuint MethodStart;

        /// <summary>Whether the frame is one of the method's funclets rather than its body.</summary>
        public readonly bool IsFunclet;

        private readonly uint _codeOffset;
        private readonly uint _count;
        private byte* _next;
        private int _index;
        private int _lastPassed;
        private uint _passedTryStart;
        private uint _passedTryEnd;

        public FrameClauses(byte* pLSDA, nuint methodStart, bool isFunclet, uint codeOffset, int lastPassed)
        {
            MethodStart = methodStart;
            IsFunclet = isFunclet;
            _codeOffset = codeOffset;
            _lastPassed = lastPassed;
            _next = FindClauseTable(pLSDA, out _count);
        }

        /// <summary>
        /// Steps to the next clause covering the call site; <paramref name="index"/> is its
        /// position in the clause table. Returns <c>false</c> past the last.
        /// </summary>
        public bool MoveNext(out EHClause clause, out int index)
        {
            while ((uint)_index < _count)
            {
                index = _index++;
                clause = ReadClause(ref _next, MethodStart);

                if (_lastPassed >= 0)
                {
                    if (index <= _lastPassed)
                    {
                        _passedTryStart = clause.TryStartOffset;
                        _passedTryEnd = clause.TryEndOffset;
                        continue;
                    }

                    if (clause.TryStartOffset == _passedTryStart && clause.TryEndOffset == _passedTryEnd)
                    {
                        continue;
                    }

                    _lastPassed = -1;
                }

                if (_codeOffset >= clause.TryStartOffset && _codeOffset < clause.TryEndOffset)
                {
                    return true;
                }
            }

            clause = default;
            index = -1;
            return false;
        }

        /// <summary>
        /// The clause table of the method whose LSDA is <paramref name="pLSDA"/>, with its clause
        /// <paramref name="count"/>; null with a count of 0 when the method has no EH clauses.
        /// </summary>
        private static byte* FindClauseTable(byte* pLSDA, out uint count)
        {
            count = 0;

            byte* p = pLSDA;
            byte unwindBlockFlags = *p++;

            // Skip the associated-data offset if present.
            if ((unwindBlockFlags & MethodGcInfoLookup.UBF_FUNC_HAS_ASSOCIATED_DATA) != 0)
            {
                p += sizeof(int);
            }

            if ((unwindBlockFlags & MethodGcInfoLookup.UBF_FUNC_HAS_EHINFO) == 0)
            {
                return null;
            }

            // Follow the EH-info offset to the clause table.
            byte* pEHInfo = p + *(int*)p;
            count = ReadUnsigned(ref pEHInfo);
            return pEHInfo;
        }

        /// <summary>Reads the clause at <paramref name="p"/> and steps past it.</summary>
        private static EHClause ReadClause(ref byte* p, nuint methodStart)
        {
            EHClause clause = default;
            clause.TryStartOffset = ReadUnsigned(ref p);
            uint tryEndDeltaAndKind = ReadUnsigned(ref p);
            clause.ClauseKind = (EHClauseKind)(tryEndDeltaAndKind & 0x3);
            clause.TryEndOffset = clause.TryStartOffset + (tryEndDeltaAndKind >> 2);
            clause.HandlerAddress = (byte*)(methodStart + ReadUnsigned(ref p));

            switch (clause.ClauseKind)
            {
                case EHClauseKind.EH_CLAUSE_TYPED:
                    byte* pTypeBase = p;
                    clause.TargetType = pTypeBase + ReadInt32(ref p);
                    break;

                case EHClauseKind.EH_CLAUSE_FILTER:
                    clause.FilterAddress = (byte*)(methodStart + ReadUnsigned(ref p));
                    break;
            }

            return clause;
        }
    }

    /// <summary>
    /// Read variable-length encoded unsigned integer (NativePrimitiveDecoder format used in LSDA).
    /// </summary>
    private static uint ReadUnsigned(ref byte* p)
    {
        uint val = *p;
        uint value;

        if ((val & 1) == 0)
        {
            value = val >> 1;
            p += 1;
        }
        else if ((val & 2) == 0)
        {
            value = (val >> 2) | ((uint)*(p + 1) << 6);
            p += 2;
        }
        else if ((val & 4) == 0)
        {
            value = (val >> 3) | ((uint)*(p + 1) << 5) | ((uint)*(p + 2) << 13);
            p += 3;
        }
        else if ((val & 8) == 0)
        {
            value = (val >> 4) | ((uint)*(p + 1) << 4) | ((uint)*(p + 2) << 12) | ((uint)*(p + 3) << 20);
            p += 4;
        }
        else
        {
            value = (uint)(*(p + 1) | (*(p + 2) << 8) | (*(p + 3) << 16) | (*(p + 4) << 24));
            p += 5;
        }

        return value;
    }

    /// <summary>
    /// Read a little-endian 32-bit signed integer (used in LSDA).
    /// </summary>
    private static int ReadInt32(ref byte* p)
    {
        int value = *p | (*(p + 1) << 8) | (*(p + 2) << 16) | (*(p + 3) << 24);
        p += 4;
        return value;
    }

    /// <summary>
    /// Runs a finally (or fault) funclet of the frame at <paramref name="stackPointer"/> via
    /// <see cref="RhpCallFinallyFunclet"/>, which returns once the funclet does.
    /// </summary>
    private static void InvokeFinallyHandler(byte* handlerAddress, int clauseIndex, nuint stackPointer, REGDISPLAY* pRegDisplay, ExInfo* pExInfo)
    {
        if (s_traceThrows)
        {
            Serial.WriteString("[EH] Finally at 0x");
            Serial.WriteHex((nuint)handlerAddress);
            Serial.WriteString("\n");
        }

        // The funclet is program code: an exception it throws, or one thrown and caught below it,
        // is a dispatch of its own rather than a recursive one, and goes past the frames and
        // clauses this dispatch went past.
        ref ExceptionDispatchState state = ref State;
        pExInfo->EnterFunclet(stackPointer, clauseIndex);
        state.IsHandlingException = false;
        RhpCallFinallyFunclet(handlerAddress, pRegDisplay);
        state.IsHandlingException = true;
        pExInfo->LeaveFunclet();
    }

    /// <summary>
    /// Hands the in-flight exception to its catch funclet via <see cref="RhpCallCatchFunclet"/>,
    /// which restores the establisher frame's registers, runs the funclet, then resumes the catching
    /// method at the address the funclet returns. Does not return.
    /// </summary>
    private static void InvokeCatchHandler(Exception ex, ref EHClause clause, ExInfo* pExInfo, REGDISPLAY* pRegDisplay)
    {
        if (pRegDisplay == null)
        {
            Serial.WriteString("[EH] No register context for the catch funclet\n");
            FailFast("Invalid exception context", ex);
            return;
        }

        nint exceptionPtr = Unsafe.As<Exception, nint>(ref ex);

        // The exception is about to be handled — clear the recursion guard before transferring out
        // (RhpCallCatchFunclet jumps to the resume address and never comes back here).
        State.IsHandlingException = false;
        RhpCallCatchFunclet(exceptionPtr, clause.HandlerAddress, pRegDisplay, pExInfo);
    }

    /// <summary>
    /// Fail fast - terminate the system.
    /// </summary>
    public static void FailFast(string message, Exception? exception = null)
    {
        Serial.WriteString("[FAILFAST] ");
        Serial.WriteString(message);
        Serial.WriteString("\n");

        if (exception is not null)
        {
            Serial.WriteString("Exception: ");
            Serial.WriteString(exception.Message);
            Serial.WriteString("\n");
            if (exception.StackTrace is not null)
            {
                Serial.WriteString("Stack Trace:\n");
                Serial.WriteString(exception.StackTrace);
                Serial.WriteString("\n");
            }
        }

        // Halt the system - infinite loop.
        while (true) { }
    }

    /// <summary>
    /// Create a runtime exception from exception ID.
    /// </summary>
    public static Exception GetRuntimeException(ExceptionIDs id)
    {
        return id switch
        {
            ExceptionIDs.NullReference => new NullReferenceException(),
            ExceptionIDs.DivideByZero => new DivideByZeroException(),
            ExceptionIDs.IndexOutOfRange => new IndexOutOfRangeException(),
            ExceptionIDs.InvalidCast => new InvalidCastException(),
            ExceptionIDs.Overflow => new OverflowException(),
            ExceptionIDs.ArrayTypeMismatch => new ArrayTypeMismatchException(),
            _ => new Exception($"Unknown runtime exception: {id}"),
        };
    }
}
