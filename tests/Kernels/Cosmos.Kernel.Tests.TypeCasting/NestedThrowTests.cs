// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.TestRunner.Framework;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.TypeCasting;

/// <summary>
/// Exceptions thrown from a catch or a finally that is still running, one on top of the other: what
/// each leaves on the stack, how far the next one walks, and what it must leave as it was.
/// </summary>
internal static unsafe class NestedThrowTests
{
    /// <summary>
    /// Number of tests <see cref="RunAll"/> registers; the suite adds it to its expected count.
    /// </summary>
    public const int TestCount = 4;

    /// <summary>Methods whose catch or finally throws, each called by the next.</summary>
    private const int Levels = 50;

    /// <summary>
    /// Stack a nested catch may take beside its <see cref="ExInfo"/>, in bytes: the frames of the
    /// method, of its catch and of the dispatcher. They take 704 on x64 and 752 on ARM64, 1040 and
    /// 1072 without optimizations. With an iterator per pass among them they took 2000 and 3008.
    /// </summary>
    private const int MaxStackBesideExInfo = 1200;

    // Per level, where the ExInfo of the throw its catch took is, and how many frames the search for
    // that catch went through.
    private static readonly nuint[] s_throws = new nuint[Levels + 1];
    private static readonly int[] s_walks = new int[Levels + 1];

    private static int s_finallyRuns;

    public static void RunAll()
    {
        TR.Run("TryCatch_CatchThrows_StackPerLevel", TestStackPerLevel);
        TR.Run("TryCatch_CatchThrows_SameWalkOnEveryLevel", TestSameWalkOnEveryLevel);
        TR.Run("TryCatch_CatchThrows_KeepsCallerRegisters", TestCallerRegistersSurvive);
        TR.Run("TryFinally_FinallyThrowsOnEveryLevel", TestFinallyThrowsOnEveryLevel);
    }

    private static void TestStackPerLevel()
    {
        CatchOnEveryLevel();

        int perLevel = (int)(s_throws[1] - s_throws[Levels]) / (Levels - 1);
        string figures = $"{perLevel} bytes of stack per nested catch, {sizeof(ExInfo)} of them its ExInfo";
        Log.WriteString($"[nested throw] {figures}\n");
        Assert.True(perLevel > sizeof(ExInfo) && perLevel - sizeof(ExInfo) <= MaxStackBesideExInfo, figures);
    }

    private static void TestSameWalkOnEveryLevel()
    {
        // The search starts in the catch that throws and ends one method up. It once went back
        // through every catch still running
        CatchOnEveryLevel();

        string figures = $"{s_walks[1]} frames to the catch of level 1, {s_walks[Levels]} to that of level {Levels}";
        Log.WriteString($"[nested throw] {figures}\n");
        Assert.True(s_walks[1] > 0 && s_walks[1] == s_walks[Levels], figures);
    }

    private static void TestCallerRegistersSurvive()
    {
        // No try here, so the compiler keeps these in callee-saved registers across the call. The
        // catch it returns from got them from the walk of the last throw
        int a = Read(1);
        int b = Read(2);
        int c = Read(3);
        int d = Read(4);
        int e = Read(5);
        int f = Read(6);

        CatchOnEveryLevel();

        Assert.Equal(654321, a + (10 * b) + (100 * c) + (1000 * d) + (10_000 * e) + (100_000 * f),
            "The caller must find its registers as they were");
    }

    private static void TestFinallyThrowsOnEveryLevel()
    {
        s_finallyRuns = 0;
        int caught = -1;
        try
        {
            ThrowFromFinally(Levels);
        }
        catch (CodedException ex)
        {
            caught = ex.Code;
        }

        Assert.Equal(Levels, caught, "The caller must catch the exception of the last finally");
        Assert.Equal(Levels + 1, s_finallyRuns, "Every finally must run once");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Read(int value)
    {
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CatchOnEveryLevel()
    {
        try
        {
            ThrowFromCatch(Levels);
        }
        catch (CodedException)
        {
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFromCatch(int level)
    {
        try
        {
            if (level == 0)
            {
                throw new CodedException(level);
            }

            ThrowFromCatch(level - 1);
        }
        catch (CodedException)
        {
            ExInfo* current = (ExInfo*)ExceptionHelper.State.ExInfoHead;
            s_throws[level] = (nuint)current;
            s_walks[level] = current->Frames.Index;
            throw new CodedException(level);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFromFinally(int level)
    {
        try
        {
            if (level == 0)
            {
                throw new CodedException(-1);
            }

            ThrowFromFinally(level - 1);
        }
        finally
        {
            s_finallyRuns++;
            throw new CodedException(level);
        }
    }
}
