// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Threading;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Sessions;

namespace Cosmos.Kernel.System.Diagnostics;

// One bounded foreground workload on the boot CPU at a time. The keyboard
// sink requests cancellation; it never runs the process cleanup on an IRQ.
internal sealed class ForegroundCommandCancellation : IDisposable
{
    private static ForegroundCommandCancellation? s_active;
    private readonly ConsoleSession _owner;
    private int _requested;

    private ForegroundCommandCancellation(ConsoleSession owner) => _owner = owner;

    internal bool IsCancellationRequested => Volatile.Read(ref _requested) != 0 || _owner.IsClosed;

    internal static ForegroundCommandCancellation? TryBegin()
    {
        if (!KeyboardManager.IsEnabled || SessionManager.Current is not { IsRemote: false, IsClosed: false } owner ||
            !ReferenceEquals(owner, SessionManager.Active))
        {
            return null;
        }

        var candidate = new ForegroundCommandCancellation(owner);
        return Interlocked.CompareExchange(ref s_active, candidate, null) is null ? candidate : null;
    }

    internal static bool IsCancelKey(KeyEvent key) =>
        key.Type == KeyEvent.KeyEventType.Make && key.Key == Key.C &&
        (key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) == ConsoleModifiers.Control;

    // Called from the existing keyboard sink, before it queues or routes
    // the key. Does not allocate, block, poll a device or touch user memory.
    internal static bool TryConsume(KeyEvent key)
    {
        ForegroundCommandCancellation? active = Volatile.Read(ref s_active);
        if (active is null || !IsCancelKey(key) || !ReferenceEquals(active._owner, SessionManager.Active))
        {
            return false;
        }

        Volatile.Write(ref active._requested, 1);
        return true;
    }

    /// <summary>Releases only this registration, even when called more than once.</summary>
    public void Dispose() => Interlocked.CompareExchange(ref s_active, null, this);
}
