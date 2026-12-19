// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Network.Protocols;

/// <summary>
/// The frames a TCP connection sends its full segments in, lent and taken
/// back instead of allocated for each segment. A full segment's frame is the
/// largest the stack sends and the one a transfer sends most: 11 of the 18
/// frames of a 16 KiB page. A connection builds the segment in a lent frame
/// and the outgoing buffer takes the frame back once the device copied it,
/// which every device does before its send returns, once it gives up on the
/// queue the segment waits in, or at once when it refuses the segment; a
/// packet anything else built keeps an array of its own. <c>ArrayPool</c>
/// does not fit: it lends an array at least as long as asked, 2048 bytes for
/// a frame, where the length of <see cref="EthernetPacket.RawData"/> is the
/// frame's. Takes the stack's lock, which its callers hold already.
/// </summary>
internal static class FramePool
{
    /// <summary>
    /// A full frame's length: the Ethernet header and 1500 bytes, the link's
    /// MTU. A segment of 1460 bytes over IPv4 and one of 1440 over IPv6, each
    /// behind its headers, fill one.
    /// </summary>
    internal const int FrameLength = 14 + 1500;

    /// <summary>
    /// How many frames the pool keeps: the full segments a connection's send
    /// buffer holds (32 KiB in segments of 1460 bytes), which one burst can
    /// queue at once. A frame lent past them is a new one, and one handed back
    /// past them is left to the collector.
    /// </summary>
    private const int Capacity = 22;

    private static readonly byte[]?[] s_frames = new byte[Capacity][];
    private static int s_count;

    /// <summary>Lends a zeroed full frame: a kept one, or a new one when none is kept.</summary>
    /// <returns>A frame of <see cref="FrameLength"/> bytes, all zero.</returns>
    internal static byte[] Lend()
    {
        using (NetworkStackLock.Enter())
        {
            if (s_count == 0)
            {
                return new byte[FrameLength];
            }

            s_count--;
            byte[] frame = s_frames[s_count]!;
            s_frames[s_count] = null;
            frame.AsSpan().Clear();
            return frame;
        }
    }

    /// <summary>Takes back a frame <see cref="Lend"/> lent, once nothing reads it any more.</summary>
    /// <param name="frame">The frame.</param>
    internal static void Return(byte[] frame)
    {
        using (NetworkStackLock.Enter())
        {
            if (s_count < Capacity)
            {
                s_frames[s_count] = frame;
                s_count++;
            }
        }
    }
}
