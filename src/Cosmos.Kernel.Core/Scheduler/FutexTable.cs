// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>
/// Waits on a 32-bit word until another thread changes it and wakes the waiters, as the
/// Linux futex does: what CoreLib's thread blocker (<c>LowLevelThreadBlocker</c>, under
/// <c>LowLevelLock</c> and the thread pool's semaphore) calls on Linux.
/// </summary>
/// <remarks>
/// Each word hashes to one of <see cref="BucketCount"/> monitors. A waiter checks the word
/// under its bucket's monitor and waits there; a waker takes the same monitor, so a wake that
/// follows a change of the word reaches a waiter that saw the old value. A wake wakes every
/// waiter of the bucket, those of other words too: the callers check their word again when the
/// wait returns, as they do after a spurious wake-up of the futex.
/// </remarks>
internal static unsafe class FutexTable
{
    /// <summary>The number of buckets: a power of two.</summary>
    private const int BucketCount = 64;

    /// <summary>The buckets' monitors, each made by the first wait or wake that hashes to it.</summary>
    private static Monitor?[]? s_buckets;

    /// <summary>
    /// Blocks while the word at <paramref name="address"/> holds <paramref name="comparand"/>,
    /// until a wake on that word; returns at once when the word holds another value. May
    /// return without a wake.
    /// </summary>
    public static void Wait(int* address, int comparand)
    {
        Monitor bucket = BucketFor(address);
        bucket.Acquire();
        if (Volatile.Read(ref *address) == comparand)
        {
            bucket.Wait();
        }

        bucket.Release();
    }

    /// <summary>
    /// As <see cref="Wait(int*, int)"/>, for at most <paramref name="timeoutMilliseconds"/>.
    /// </summary>
    /// <returns>false when the time ran out before a wake.</returns>
    public static bool Wait(int* address, int comparand, int timeoutMilliseconds)
    {
        Monitor bucket = BucketFor(address);
        bucket.Acquire();
        bool woken = true;
        if (Volatile.Read(ref *address) == comparand)
        {
            woken = bucket.Wait(timeoutMilliseconds);
        }

        bucket.Release();
        return woken;
    }

    /// <summary>Wakes the threads waiting on the word at <paramref name="address"/>.</summary>
    public static void Wake(int* address)
    {
        Monitor bucket = BucketFor(address);
        bucket.Acquire();
        bucket.SignalAll();
    }

    /// <summary>The monitor of the bucket <paramref name="address"/> hashes to.</summary>
    private static Monitor BucketFor(int* address)
    {
        Monitor?[]? buckets = Volatile.Read(ref s_buckets);
        if (buckets is null)
        {
            Interlocked.CompareExchange(ref s_buckets, new Monitor?[BucketCount], null);
            buckets = s_buckets!;
        }

        // The words are int-aligned, and CoreLib puts each blocker's on its own cache line.
        int index = (int)(((nuint)address >> 6) & (BucketCount - 1));
        Monitor? bucket = Volatile.Read(ref buckets[index]);
        if (bucket is null)
        {
            Monitor created = new();
            bucket = Interlocked.CompareExchange(ref buckets[index], created, null) ?? created;
            if (!ReferenceEquals(bucket, created))
            {
                created.Dispose();
            }
        }

        return bucket;
    }
}
