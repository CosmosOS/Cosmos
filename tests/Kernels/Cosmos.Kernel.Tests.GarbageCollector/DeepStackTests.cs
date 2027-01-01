// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using Cosmos.Kernel.Core.Memory.GarbageCollector.GcInfo;
using Cosmos.Kernel.Core.Runtime.GcInfo;
using Cosmos.TestRunner.Framework;
using CoreGC = Cosmos.Kernel.Core.Memory.GarbageCollector.GarbageCollector;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.GarbageCollector;

/// <summary>
/// Objects held only by a frame far up the stack of the thread that collects, or by a register of
/// a frame the precise scan cannot describe. The collector has to reach them whatever the number of
/// frames in between: freed, they would still be used once the calls return.
/// </summary>
/// <remarks>
/// The holder looks at its object through a weak reference kept in a static field, so the reference
/// under test is the only one on the stack.
/// </remarks>
internal static class DeepStackTests
{
    /// <summary>
    /// Number of tests <see cref="RunAll"/> registers; the suite adds it to its expected count.
    /// </summary>
    public const int TestCount = 4;

    /// <summary>Calls between the holder and the collection, each one a frame to walk.</summary>
    private const int CallDepth = 1000;

    /// <summary>
    /// Catches still running when the last one collects. Each keeps the frames of its throw and of
    /// the dispatcher on the stack, about seven to walk.
    /// </summary>
    private const int CatchDepth = 60;

    /// <summary>References in one frame, more than the decoder's slot table takes.</summary>
    private const int LargeFrameReferences = GcInfoDecoder.MaxSlots + 44;

    private const int Pattern = 0x3D5A0000;

    private static readonly WeakReference<Node> s_held = new(null!);
    private static int s_runningCatches;
    private static bool s_aliveOnThread;

    private sealed class Node
    {
        public int Value;
    }

    [InlineArray(LargeFrameReferences)]
    private struct ReferenceBlock
    {
        private object? _element;
    }

    public static void RunAll()
    {
        TR.Run("GC_DeepStack_RecursionRoot", TestRecursionRoot);
        TR.Run("GC_DeepStack_RecursionRootOnThread", TestRecursionRootOnThread);
        TR.Run("GC_DeepStack_NestedCatchesRoot", TestNestedCatchesRoot);
        TR.Run("GC_DeepStack_RegisterRootOfLargeFrame", TestRegisterRootOfLargeFrame);
    }

    private static void TestRecursionRoot()
    {
        Assert.True(HoldBelowCalls(CallDepth), $"GC: an object held {CallDepth} calls up must survive");
    }

    private static void TestRecursionRootOnThread()
    {
        s_aliveOnThread = false;
        Thread thread = new(() => s_aliveOnThread = HoldBelowCalls(CallDepth));
        thread.Start();
        thread.Join();

        Assert.True(s_aliveOnThread, $"GC: an object held {CallDepth} calls up a thread's stack must survive");
    }

    private static void TestNestedCatchesRoot()
    {
        Assert.True(HoldBelowCatches(CatchDepth), $"GC: an object held below {CatchDepth} nested catches must survive");
    }

    private static unsafe void TestRegisterRootOfLargeFrame()
    {
        // The cell proves nothing unless the scan gives up on the holder's own frame.
        delegate*<bool> holder = &HoldInLargeFrame;
        bool found = MethodGcInfoLookup.TryGetMethodGcInfo((nuint)(void*)holder, out MethodGcInfoLookup.MethodGcInfo info);
        Assert.True(found, "GC: the holder's GCInfo must be found");
        GcInfoDecoder decoder = new(info.GcInfo, GcInfoEncoding.GCINFO_VERSION, GcInfoDecoderFlags.DECODE_GC_LIFETIMES, info.CodeOffset);
        Assert.True(decoder.GetGcSlotCount() > GcInfoDecoder.MaxSlots, "GC: the holder's slot table must not fit the decoder");

        Assert.True(HoldInLargeFrame(), "GC: an object in a register of a frame scanned word by word must survive");
    }

    /// <summary>
    /// Allocates the object under test. A frame of its own, so that the holder's has no second copy
    /// of the reference.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Node CreateHeld()
    {
        Node node = new() { Value = Pattern };
        s_held.SetTarget(node);
        return node;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HoldBelowCalls(int depth)
    {
        Node held = CreateHeld();
        CollectBelowCalls(depth);
        bool alive = s_held.TryGetTarget(out _);
        GC.KeepAlive(held);
        return alive;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CollectBelowCalls(int depth)
    {
        if (depth == 0)
        {
            CoreGC.Collect();
            return 0;
        }

        // The addition keeps this from being a tail call, which would reuse the frame.
        return CollectBelowCalls(depth - 1) + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HoldBelowCatches(int depth)
    {
        Node held = CreateHeld();
        s_runningCatches = 0;
        try
        {
            CatchAndThrow(depth, depth);
        }
        catch (InvalidOperationException)
        {
        }

        bool alive = s_held.TryGetTarget(out _);
        GC.KeepAlive(held);
        return alive;
    }

    /// <summary>
    /// Each level catches the exception of the level below and throws its own from the catch, so
    /// every catch is still running when the last one, on top of them all, collects.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CatchAndThrow(int remaining, int depth)
    {
        try
        {
            if (remaining == 1)
            {
                throw new InvalidOperationException("bottom");
            }

            CatchAndThrow(remaining - 1, depth);
        }
        catch (InvalidOperationException)
        {
            s_runningCatches++;
            if (s_runningCatches == depth)
            {
                CoreGC.Collect();
            }

            throw new InvalidOperationException("level");
        }
    }

    /// <summary>
    /// Holds the object in a callee-saved register, which the loop makes worth it, across a call
    /// whose frames save that register below this one: a word by word scan that starts at this frame
    /// finds the reference in no stack slot.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HoldInLargeFrame()
    {
        Node held = CreateHeld();
        ReferenceBlock block = default;
        int sum = 0;
        for (int i = 0; i < 3; i++)
        {
            CollectBeside(ref block);
            sum += held.Value - Pattern;
        }

        return s_held.TryGetTarget(out _) && sum == 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectBeside(ref ReferenceBlock block)
    {
        block[0] = null;
        CoreGC.Collect();
    }
}
