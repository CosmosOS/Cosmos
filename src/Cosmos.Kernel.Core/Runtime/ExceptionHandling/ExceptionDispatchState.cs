namespace Cosmos.Kernel.Core.Runtime.ExceptionHandling;

/// <summary>
/// What the exception dispatcher keeps for one thread while it throws, unwinds and catches: the
/// head of the <see cref="ExInfo"/> chain <c>RhpThrowEx</c> links every throw into, and the guard
/// against a throw from inside a dispatch. A thread dispatches on its own stack, so none of it is
/// the kernel's: shared, a thread preempted inside a dispatch made the next thread's throw a
/// "recursive" one, and a <c>throw;</c> rethrew whichever thread had thrown last
/// (valentinbreiz/nativeaot-patcher#440). Each <see cref="Scheduler.SchedulerThread"/> carries
/// one, and <see cref="ExceptionHelper.State"/> finds the running thread's, or the boot code's
/// before it is a scheduler thread.
/// </summary>
internal struct ExceptionDispatchState
{
    /// <summary>
    /// The innermost in-flight ExInfo of the thread, the head of the chain through each one's
    /// <see cref="ExInfo.Previous"/>. The native stubs reach it through <c>__cosmos_exinfo_head</c>:
    /// <c>RhpThrowEx</c> links a throw in, <c>RhpCallCatchFunclet</c> unlinks the throws a catch
    /// ends, <c>RhpRethrow</c> reads the exception a <c>throw;</c> rethrows from it.
    /// </summary>
    public nuint ExInfoHead;

    /// <summary>Whether the thread is inside a dispatch: a throw there is fatal.</summary>
    public bool IsHandlingException;
}
