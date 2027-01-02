// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.TestRunner.Framework;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.TypeCasting;

/// <summary>
/// Exceptions thrown from a catch that is still running, one on top of the other: what each leaves
/// on the stack.
/// </summary>
internal static unsafe class NestedThrowTests
{
    /// <summary>
    /// Number of tests <see cref="RunAll"/> registers; the suite adds it to its expected count.
    /// </summary>
    public const int TestCount = 1;

    /// <summary>Methods whose catch throws, each called by the next.</summary>
    private const int Levels = 50;

    /// <summary>
    /// Stack a nested catch may take beside its <see cref="ExInfo"/>, in bytes: the frames of the
    /// method, of its catch and of the dispatcher. They take 704 on x64 and 752 on ARM64, 1040 and
    /// 1072 without optimizations. With an iterator per pass among them they took 2000 and 3008.
    /// </summary>
    private const int MaxStackBesideExInfo = 1200;

    // Per level, where the ExInfo of the throw its catch took is.
    private static readonly nuint[] s_throws = new nuint[Levels + 1];

    public static void RunAll()
    {
        TR.Run("TryCatch_CatchThrows_StackPerLevel", TestStackPerLevel);
    }

    private static void TestStackPerLevel()
    {
        CatchOnEveryLevel();

        int perLevel = (int)(s_throws[1] - s_throws[Levels]) / (Levels - 1);
        string figures = $"{perLevel} bytes of stack per nested catch, {sizeof(ExInfo)} of them its ExInfo";
        Log.WriteString($"[nested throw] {figures}\n");
        Assert.True(perLevel > sizeof(ExInfo) && perLevel - sizeof(ExInfo) <= MaxStackBesideExInfo, figures);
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
            s_throws[level] = ExceptionHelper.State.ExInfoHead;
            throw new CodedException(level);
        }
    }
}
