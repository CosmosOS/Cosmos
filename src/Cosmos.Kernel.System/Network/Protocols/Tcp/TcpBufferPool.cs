// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Numerics;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The arrays TCP connections hold the bytes they send and the bytes they
/// received in, lent and taken back instead of allocated for each
/// connection. A connection borrows one when it is handed bytes to send or
/// receives bytes, a larger one when they outgrow it, and gives it back
/// once the peer acknowledged them all or the application read them all,
/// or the connection ends: a server that answers each request on a new
/// connection sends and receives in the same few arrays, and an idle
/// connection holds none while the pool has room for its send buffer. The
/// lengths are the powers of two from <see cref="SmallestLength"/> to
/// <see cref="LargestLength"/>, and the pool keeps
/// <see cref="KeptPerLength"/> of each. Past them <see cref="Return"/>
/// refuses an array. A connection that goes on keeps a send buffer the
/// pool refused for its next bytes, as it did before the pool: left to the
/// collector, it would cost a new array each time the peer has
/// acknowledged everything. A receive buffer the pool refused is left to
/// the collector. An array comes back with the bytes it last held, as one
/// from <c>ArrayPool</c> does: a connection reads only the ones it wrote.
/// Takes the stack's lock, which its callers hold already.
/// </summary>
internal static class TcpBufferPool
{
    /// <summary>The shortest array the pool lends, for a few queued bytes.</summary>
    internal const int SmallestLength = 1024;

    /// <summary>
    /// The longest array the pool lends: a send buffer at its fullest, and a
    /// receive buffer at its fullest, since <see cref="TcpConnection.TcpWindowSize"/>
    /// is the same 32 KiB.
    /// </summary>
    internal const int LargestLength = TcpConnection.SendBufferSize;

    /// <summary>
    /// How many arrays of each length the pool keeps. An array lent past
    /// them is a new one, and one given back past them is refused: its
    /// connection keeps it when it is a send buffer the connection goes on
    /// filling, and leaves it to the collector otherwise.
    /// </summary>
    internal const int KeptPerLength = 4;

    /// <summary>How many lengths the pool lends: 1 KiB to 32 KiB.</summary>
    private const int LengthCount = 6;

    private static readonly byte[]?[] s_kept = new byte[LengthCount * KeptPerLength][];
    private static readonly int[] s_counts = new int[LengthCount];

    /// <summary>
    /// Lends an array of the shortest pooled length that holds
    /// <paramref name="minimumLength"/> bytes: a kept one, or a new one when
    /// none of that length is kept.
    /// </summary>
    /// <param name="minimumLength">How many bytes the array must hold, at most <see cref="LargestLength"/>.</param>
    /// <returns>An array of a pooled length, holding whatever it held before.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumLength"/> is over <see cref="LargestLength"/>.</exception>
    internal static byte[] Lend(int minimumLength)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimumLength, LargestLength);
        int length = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(minimumLength, SmallestLength));
        int index = LengthIndex(length);
        using (NetworkStackLock.Enter())
        {
            if (s_counts[index] == 0)
            {
                return new byte[length];
            }

            s_counts[index]--;
            int slot = (index * KeptPerLength) + s_counts[index];
            byte[] buffer = s_kept[slot]!;
            s_kept[slot] = null;
            return buffer;
        }
    }

    /// <summary>
    /// Takes back an array <see cref="Lend"/> lent, once nothing reads it
    /// any more, unless the pool already keeps <see cref="KeptPerLength"/>
    /// of its length. An array of another length, the empty one a
    /// connection holds between two sends among them, is left alone.
    /// </summary>
    /// <param name="buffer">The array.</param>
    /// <returns>Whether the pool took the array, which the caller then holds no more. An array it did not take stays the caller's.</returns>
    internal static bool Return(byte[] buffer)
    {
        int length = buffer.Length;
        if (length < SmallestLength || length > LargestLength || !BitOperations.IsPow2(length))
        {
            return false;
        }

        int index = LengthIndex(length);
        using (NetworkStackLock.Enter())
        {
            if (s_counts[index] >= KeptPerLength)
            {
                return false;
            }

            s_kept[(index * KeptPerLength) + s_counts[index]] = buffer;
            s_counts[index]++;
            return true;
        }
    }

    /// <summary>Where the arrays of <paramref name="length"/>, a pooled length, are kept: 0 for 1 KiB, 5 for 32 KiB.</summary>
    private static int LengthIndex(int length) => BitOperations.Log2((uint)length) - BitOperations.Log2(SmallestLength);
}
