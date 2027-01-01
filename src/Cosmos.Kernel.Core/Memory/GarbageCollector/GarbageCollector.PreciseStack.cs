// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.Memory.GarbageCollector.GcInfo;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Cosmos.Kernel.Core.Runtime.GcInfo;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

#pragma warning disable CS8500

/// <summary>
/// Precise GC stack scanning for the GC-triggering thread, driven by NativeAOT GCInfo (issue #346).
/// Walks the thread's managed frames one at a time with the CFI unwinder from
/// <see cref="ExceptionHelper"/>, decoding each method's GCInfo at the matching instruction pointer
/// — including exception-funclet frames (catch / filter / finally bodies), which share their main
/// method's slot table — and reporting only the slots it names. A CFI-described asm trampoline (the
/// funclet-invoke stubs) carries no GCInfo of its own; the walk steps through it reporting nothing —
/// its frame holds no managed references the managed frames on either side don't already cover.
/// Falls back to a conservative scan of the last frame's registers and of the remaining stack only
/// when the walk leaves everything it can describe (asm entry stubs, native imports, IRQ entry: no
/// CFI at all), a frame's slot table is too large to decode, or an unwound frame makes no sense.
/// </summary>
internal static unsafe partial class GarbageCollector
{
    /// <summary>
    /// Precisely scans the GC-triggering (current) thread. Captures this frame's register context
    /// via <see cref="ContextSwitchNative.CaptureRegDisplay"/> and walks up from there.
    /// <paramref name="threadStackEnd"/> bounds the conservative fallback tail (top-of-stack address).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void PreciseScanCurrentThread(nuint threadStackEnd)
    {
        REGDISPLAY rd = default;
        nuint ip = ContextSwitchNative.CaptureRegDisplay(&rd);
        PreciseScanFrameChain(&rd, ip, threadStackEnd);
    }

    /// <summary>
    /// Walks managed frames starting from the one <paramref name="rd"/> and <paramref name="ip"/>
    /// describe, precisely reporting GC slots per frame and CFI-unwinding to the caller, up to the
    /// top of the stack or to the first frame it cannot scan or step out of: that one and all the
    /// older ones are scanned conservatively. <paramref name="rd"/> is overwritten with each older
    /// frame's registers.
    /// </summary>
    private static void PreciseScanFrameChain(REGDISPLAY* rd, nuint ip, nuint threadStackEnd)
    {
        UnwindState st = default;
        ExceptionHelper.SeedUnwindStateFromRegDisplay(ref st, rd, ip);

        // The stack bounds the walk, whatever its depth: each older frame has a strictly higher
        // stack pointer. A cap on the number of frames would leave the roots above it unmarked.
        while (rd->SP < threadStackEnd)
        {
            if (!TryScanFrame(rd, ip, out MethodGcInfoLookup.MethodCFIInfo cfi)
                || !ExceptionHelper.UnwindOneFrameWithCFI(ref st, ip, in cfi))
            {
                ScanFromFrameConservatively(rd, threadStackEnd);
                return;
            }

            if (st.StackPointer == threadStackEnd)
            {
                // The oldest frame ends where the stack does: every root has been reported, and what
                // the registers still hold is dead.
                return;
            }

            if (st.ReturnAddress == 0 || st.StackPointer <= rd->SP || st.StackPointer > threadStackEnd)
            {
                // The unwind produced garbage: go back to the frame it started from.
                ScanFromFrameConservatively(rd, threadStackEnd);
                return;
            }

            ip = st.ReturnAddress;
            ExceptionHelper.ProjectRegDisplay(ref st, rd);
        }
    }

    /// <summary>
    /// Scans word by word the frame <paramref name="rd"/> describes and every older one: its
    /// registers, then the stack from its stack pointer up.
    /// </summary>
    /// <remarks>
    /// The registers are roots of their own: what this frame or an older one keeps in a
    /// callee-saved register was spilled by a younger frame, below the stack pointer the scan
    /// starts at, or is still in the register. A <see cref="REGDISPLAY"/> holds nothing but register
    /// values (and, on x64, pointers to them, which are not in the GC heap), so it is scanned as memory.
    /// </remarks>
    private static void ScanFromFrameConservatively(REGDISPLAY* rd, nuint threadStackEnd)
    {
        ScanMemoryRange((nint*)rd, (nint*)(rd + 1));
        ScanMemoryRange((nint*)rd->SP, (nint*)threadStackEnd);
    }

    /// <summary>
    /// Resolves the frame's CFI and reports its live GC roots. Returns <c>false</c> when the frame
    /// has no CFI or a slot table too large to decode. Otherwise <paramref name="cfi"/> describes the
    /// same physical frame and can be reused to unwind it.
    /// </summary>
    private static bool TryScanFrame(REGDISPLAY* rd, nuint ip, out MethodGcInfoLookup.MethodCFIInfo cfi)
    {
        if (!MethodGcInfoLookup.TryGetMethodCFI(ip, out cfi))
        {
            return false;
        }

        if (!MethodGcInfoLookup.TryGetMethodGcInfo(ip, in cfi, out MethodGcInfoLookup.MethodGcInfo mi) || mi.GcInfo == null)
        {
            // Assembly trampolines have unwind information but no managed slots of their own.
            // Keep their CFI so the walk can reach the managed caller.
            return true;
        }

        // A funclet (catch / filter / finally body) carries no GCInfo of its own — it shares the
        // main method's slot table at a synthetic code offset past the main body (MethodGcInfoLookup
        // already resolved mi.CodeOffset against the main method start). It runs on the establisher
        // (main) frame's frame register — RhpCallCatchFunclet restores it and the funclet sets up no
        // frame of its own — so the main method's frame-relative slots resolve against this frame's
        // REGDISPLAY. A filter runs mid-throw, so the main method's *untracked* slots may be stale
        // and must not be reported (NoReportUntracked); a catch / finally funclet re-reports them —
        // the parent frame's own scan reports them again too, but mark is idempotent. Mirrors
        // UnixNativeCodeManager::EnumGcRefs; this is the scan path that targets issue #227.
        CodeManagerFlags flags = (mi.IsFunclet && mi.IsFilter) ? CodeManagerFlags.NoReportUntracked : CodeManagerFlags.None;

        GcInfoDecoder decoder = new(mi.GcInfo, GcInfoEncoding.GCINFO_VERSION, GcInfoDecoderFlags.DECODE_GC_LIFETIMES, mi.CodeOffset);
        return decoder.EnumerateLiveSlots(rd, reportScratchSlots: false, flags, &PreciseRootTrampoline, null);
    }

    /// <summary>
    /// <see cref="GcInfoDecoder.EnumerateLiveSlots"/> callback: marks each reported root via
    /// <see cref="TryMarkRoot"/>. <paramref name="pObjRef"/> is null for scratch registers Cosmos's
    /// REGDISPLAY does not track (skipped). An interior pointer (<c>GC_CALL_INTERIOR</c>: a byref or a
    /// span) is resolved to the object that contains it by <see cref="GetParentObject"/>, and marks
    /// nothing when it lies in no object; pinned (<c>GC_CALL_PINNED</c>) is a no-op for the non-moving
    /// mark phase.
    /// </summary>
    private static void PreciseRootTrampoline(void* ctx, nuint* pObjRef, uint gcRefFlags)
    {
        if (pObjRef == null)
        {
            return;
        }

        if ((gcRefFlags & GcRefFlags.GC_CALL_INTERIOR) != 0)
        {
            GCObject* parent = GetParentObject((byte*)*pObjRef);
            if (parent != null)
            {
                TryMarkRoot((nint)parent);
            }

            return;
        }

        TryMarkRoot((nint)(*pObjRef));
    }

    /// <summary>
    /// Resolves an interior pointer to the GC object that contains it.
    /// </summary>
    /// <remarks>
    /// The segment is found by address, in the SOH or the pinned heap. The slot's
    /// <c>GC_CALL_PINNED</c> flag cannot choose the heap: it describes the stack slot (a <c>fixed</c>
    /// local), not the heap the object was allocated on, and the pinned sweep's free runs feed the
    /// shared free lists, so SOH TLABs can sit inside pinned segments.
    /// </remarks>
    /// <param name="interior">
    /// The pointer reported by the GCInfo decoder, or a word found by conservative scanning.
    /// </param>
    /// <returns>
    /// The containing object, or <c>null</c> when the pointer is outside every segment or lies in a
    /// free block, filler or unallocated space.
    /// </returns>
    private static GCObject* GetParentObject(byte* interior)
    {
        GCSegment* segment = GetSegmentContaining(interior);
        return segment != null ? FindObjectContaining(segment, interior) : null;
    }

    /// <summary>
    /// Walks <paramref name="segment"/> from its first object to the object whose extent covers
    /// <paramref name="interior"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The walk steps with <see cref="GetHeapEntrySize"/>, so the object it returns is one the sweep
    /// also visits as an object start and unmarks.
    /// </para>
    /// <para>
    /// It starts at <see cref="GCSegment.Start"/>, not at a brick-table entry. Objects allocated inside
    /// a TLAB, and TLABs refilled from the free list, are never recorded in the brick table, and its
    /// entries are never cleared when a sweep or a free-list refill reshapes the segment, so an entry
    /// can point inside a live object. The cost is one walk of one segment per interior root (a precise
    /// interior slot, or a conservatively scanned word that falls in the heap), and segments are sized
    /// for one TLAB refill or one large allocation.
    /// </para>
    /// </remarks>
    /// <param name="segment">The segment that contains <paramref name="interior"/>.</param>
    /// <param name="interior">The address to resolve.</param>
    /// <returns>The containing object, or <c>null</c> when no object covers the address.</returns>
    private static GCObject* FindObjectContaining(GCSegment* segment, byte* interior)
    {
        if (interior >= segment->Bump)
        {
            return null;
        }

        byte* ptr = segment->Start;
        while (ptr < segment->Bump)
        {
            uint size = GetHeapEntrySize(segment, ptr, out bool isObject);
            if (size == 0)
            {
                return null;
            }

            if (interior < ptr + size)
            {
                return isObject ? (GCObject*)ptr : null;
            }

            ptr += size;
        }

        return null;
    }
}
