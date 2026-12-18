// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using SchedMutex = Cosmos.Kernel.Core.Scheduler.Mutex;

namespace Cosmos.Kernel.Plugs.System.Net;

/// <summary>
/// A table a plug keeps per object of the type it plugs, keyed by the
/// object's address (the plugs' <c>GetId</c>), which several threads may use
/// at once. Every socket shares its plug's tables, as every end point and
/// address shares theirs, so two threads working on two different sockets
/// write the same dictionary: a write a preemption cut in two would lose the
/// other thread's entry, or link a bucket's chain into a loop.
/// <para>
/// Each call takes the table's own lock, a blocking one, as the dictionary
/// allocates when it grows; it costs nothing before the scheduler runs. Not
/// the network stack's lock: the kit worker holds that one for the whole of
/// each received frame and never reads these tables, and every socket call
/// waiting on it behind the worker made eight requests in ten to a
/// <c>TcpListener</c> serving a page one after the other take 18 ms instead
/// of 7. A call takes no other lock and waits on nothing else, so it may be
/// made under the stack's lock. Two calls are two steps: ordering what one
/// socket's threads do between them is the application's, as with .NET's
/// sockets.
/// </para>
/// </summary>
/// <typeparam name="TValue">What the plug keeps per object.</typeparam>
internal sealed class PlugTable<TValue>
{
    private readonly Dictionary<int, TValue> _entries = [];

    private readonly SchedMutex _lock = new();

    /// <summary>The entry of <paramref name="id"/>; setting it adds or replaces it.</summary>
    /// <exception cref="KeyNotFoundException">No entry has the id, on a get.</exception>
    public TValue this[int id]
    {
        get
        {
            _lock.Acquire();
            try
            {
                return _entries[id];
            }
            finally
            {
                _lock.Release();
            }
        }

        set
        {
            _lock.Acquire();
            try
            {
                _entries[id] = value;
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <returns>Whether an entry has <paramref name="id"/>.</returns>
    public bool ContainsKey(int id)
    {
        _lock.Acquire();
        try
        {
            return _entries.ContainsKey(id);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Adds an entry for <paramref name="id"/> unless one exists.</summary>
    /// <returns>Whether the entry was added.</returns>
    public bool TryAdd(int id, TValue value)
    {
        _lock.Acquire();
        try
        {
            return _entries.TryAdd(id, value);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Gets the entry of <paramref name="id"/>.</summary>
    /// <returns>Whether an entry has the id.</returns>
    public bool TryGetValue(int id, [MaybeNullWhen(false)] out TValue value)
    {
        _lock.Acquire();
        try
        {
            return _entries.TryGetValue(id, out value);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Removes the entry of <paramref name="id"/>.</summary>
    /// <returns>Whether an entry had the id.</returns>
    public bool Remove(int id)
    {
        _lock.Acquire();
        try
        {
            return _entries.Remove(id);
        }
        finally
        {
            _lock.Release();
        }
    }
}
