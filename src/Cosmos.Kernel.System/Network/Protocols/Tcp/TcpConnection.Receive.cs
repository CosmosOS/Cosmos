// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The receive side: the receive buffer, the window the connection announces
/// from the room it has left (RFC 9293, section 3.8.6.2.2), and the reads
/// that empty it.
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// The TCP window size, which bounds the receive buffer too: the peer may
    /// send this much past the bytes the application read before it waits
    /// for the window to open again. 32 KiB (23 full segments) fits the 32
    /// receive descriptors of an e1000 between two drains, where the
    /// controller's interrupt does not reach the kernel and a timer drains
    /// it; at 8 KiB a download ran at 8 KiB per round trip.
    /// </summary>
    public const ushort TcpWindowSize = 32768;

    /// <summary>
    /// The received bytes not read yet, from <see cref="_dataOffset"/>.
    /// Borrowed from <see cref="TcpBufferPool"/> when bytes arrive, grown up
    /// to <see cref="TcpWindowSize"/>, which the window the connection
    /// announces keeps the peer within, and given back once the application
    /// read them all or the connection ends: empty while nothing waits. The
    /// receive path appends on the kit worker under the stack's lock
    /// (<see cref="NetworkStackLock"/>), and every other access takes the
    /// same lock.
    /// </summary>
    private byte[] _data = [];

    /// <summary>
    /// Holds real data length as _data is usually longer.
    /// </summary>
    private int _dataLength;

    private int _dataOffset;

    /// <summary>
    /// The right edge of the window the last segment sent announced,
    /// RCV.NXT+RCV.WND in RFC 9293: the sequence number past the last byte
    /// the peer may send. Set once RcvNxt is known, moved on by
    /// <see cref="AnnounceWindow"/> and never back. Under the stack's lock.
    /// </summary>
    private uint _receiveEdge;

    /// <summary>
    /// The received bytes not consumed yet, unsynchronized: the receive path
    /// appends to them on the kit worker and may move them to a bigger array
    /// at any moment. The hosted tests read it; kernel code uses
    /// <see cref="DataLength"/> and <see cref="ReadData"/>.
    /// </summary>
    public ReadOnlySpan<byte> Data => _data.AsSpan().Slice(_dataOffset, _dataLength);

    /// <summary>
    /// How many received bytes wait to be consumed. A single read of one
    /// field, so any thread may take it without the stack's lock: it never
    /// sees a half-updated buffer, only a count the receive path may raise
    /// right after.
    /// </summary>
    public int DataLength => Volatile.Read(ref _dataLength);

    /// <summary>
    /// What is left of the window the last segment sent announced: RCV.WND
    /// in RFC 9293, whose right edge RCV.NXT+RCV.WND stays put while the
    /// bytes it covers arrive (section 3.8.6.2.2). Zero once they all
    /// arrived. Under the stack's lock.
    /// </summary>
    private uint ReceiveWindow => SequenceBefore(TCB.RcvNxt, _receiveEdge) ? _receiveEdge - TCB.RcvNxt : 0;

    /// <summary>
    /// The room the receive buffer has past RcvNxt, RCV.BUFF - RCV.USER in
    /// RFC 9293: <see cref="TcpWindowSize"/> less the bytes waiting to be
    /// read. Once this end closed (FIN_WAIT1, FIN_WAIT2) the bytes that
    /// arrive are skipped rather than kept, so the room is the whole buffer
    /// and the peer is never held back on its way to its FIN. Under the
    /// stack's lock.
    /// </summary>
    private uint ReceiveRoom => Status is Status.FIN_WAIT1 or Status.FIN_WAIT2 ? TcpWindowSize : (uint)(TcpWindowSize - _dataLength);

    /// <summary>
    /// The window the next segment announces, after the receiver's silly
    /// window syndrome avoidance (RFC 9293, section 3.8.6.2.2): the right
    /// edge moves on only once the room past it reaches min(half the
    /// buffer, Eff.snd.MSS), the segment size this end sends, so a reader
    /// that takes a few bytes at a time does not have the peer send a few
    /// bytes at a time. It never moves back, which section 3.8.6 strongly
    /// discourages. Under the stack's lock.
    /// </summary>
    private uint SelectWindow()
    {
        uint window = ReceiveWindow;
        uint room = ReceiveRoom;
        return room >= window + Math.Min(TcpWindowSize / 2u, _sendSegmentSize) ? room : window;
    }

    /// <summary>
    /// Takes the window <see cref="SelectWindow"/> gives for a segment about
    /// to be sent: moves the right edge to it and keeps it in
    /// <see cref="TransmissionControlBlock.RcvWnd"/>. Under the stack's lock.
    /// </summary>
    /// <returns>The window the segment announces.</returns>
    private ushort AnnounceWindow()
    {
        uint window = SelectWindow();
        _receiveEdge = TCB.RcvNxt + window;
        TCB.RcvWnd = window;
        return (ushort)window;
    }

    /// <summary>
    /// Whether a read freed enough of the receive buffer to announce the
    /// window at once rather than with the next segment, as Linux's
    /// __tcp_cleanup_rbuf does: what is left of the window announced is at
    /// most half the buffer, and the window <see cref="SelectWindow"/> gives
    /// is not zero and at least twice that. A peer that filled the window
    /// otherwise waits for its persist timer to learn it opened. Only while
    /// the peer may still send bytes this end keeps. Under the stack's lock.
    /// </summary>
    private bool WindowWorthAnnouncing()
    {
        if (Status != Status.ESTABLISHED)
        {
            return false;
        }

        uint window = ReceiveWindow;
        if (2 * window > TcpWindowSize)
        {
            return false;
        }

        uint next = SelectWindow();
        return next != 0 && next >= 2 * window;
    }

    /// <summary>
    /// Copies up to <paramref name="destination"/>'s length of the received
    /// bytes into it and consumes them, as one step under the stack's lock.
    /// The receive path appends on the kit worker, under the same lock: a
    /// copy and a consume made apart could read a buffer the worker just
    /// moved, or race its append and lose acknowledged bytes. A read that
    /// opened the window enough (<see cref="WindowWorthAnnouncing"/>)
    /// announces it with an acknowledgment, queued under the lock and
    /// pumped once it is let go. Any thread.
    /// </summary>
    /// <param name="destination">Where the bytes go.</param>
    /// <returns>How many bytes were copied; zero when none are waiting.</returns>
    public int ReadData(Span<byte> destination)
    {
        int count;
        bool announce = false;
        using (NetworkStackLock.Enter())
        {
            count = Math.Min(_dataLength, destination.Length);
            if (count > 0)
            {
                _data.AsSpan(_dataOffset, count).CopyTo(destination);
                ConsumeData(count);

                announce = WindowWorthAnnouncing();
                if (announce)
                {
                    TransmitControl(TcpFlags.ACK, TCB.SndNxt);
                }
            }
        }

        if (announce)
        {
            NetworkStack.Update();
        }

        return count;
    }

    /// <summary>
    /// Consumes bytes a reader took from <see cref="Data"/>, unsynchronized
    /// like it: for the hosted tests, while kernel code uses
    /// <see cref="ReadData"/>.
    /// </summary>
    /// <param name="offset">How many bytes were taken.</param>
    public void AdvanceDataOffset(int offset)
    {
        if (offset == 0)
        {
            return;
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, _dataLength);

        ConsumeData(offset);
    }

    /// <summary>
    /// Drops the first <paramref name="count"/> received bytes, at most
    /// <see cref="_dataLength"/>. Once all of them are gone the buffer goes
    /// back to <see cref="TcpBufferPool"/>, and the next append borrows
    /// another. Never throws.
    /// </summary>
    private void ConsumeData(int count)
    {
        _dataOffset += count;
        _dataLength -= count;
        if (_dataLength == 0)
        {
            ReturnReceiveBuffer();
        }
    }

    /// <summary>
    /// Gives the receive buffer back to <see cref="TcpBufferPool"/> and
    /// leaves the connection with an empty one: the application read every
    /// byte, or the connection receives no more. Under the stack's lock.
    /// </summary>
    private void ReturnReceiveBuffer()
    {
        TcpBufferPool.Return(_data);
        _data = [];
        _dataOffset = 0;
        _dataLength = 0;
    }

    /// <summary>
    /// Appends bytes to <see cref="_data"/>. Called by the receive path, under
    /// the stack's lock, so a reader's <see cref="ReadData"/> never sees it
    /// half-done. At most <see cref="TcpWindowSize"/> bytes wait: the window
    /// the connection announces never lets the peer past that.
    /// </summary>
    /// <exception cref="InvalidOperationException">The bytes would take the buffer past <see cref="TcpWindowSize"/>; nothing is appended.</exception>
    internal void AppendToData(ReadOnlySpan<byte> other)
    {
        if (other.Length == 0)
        {
            return;
        }

        if (_dataLength + other.Length > TcpWindowSize)
        {
            throw new InvalidOperationException("The receive buffer holds at most TcpWindowSize bytes");
        }

        Span<byte> target;
        // if new data fits into existing buffer, then no need to allocate a new one and write there
        // just append to existing buffer
        if (_dataOffset + _dataLength + other.Length <= _data.Length)
        {
            target = _data.AsSpan(_dataOffset + _dataLength);
            other.CopyTo(target);
            _dataLength += other.Length;
            return;
        }

        // _dataLength already excludes the bytes a reader consumed, so the
        // live data is _dataLength bytes from _dataOffset. When the array
        // holds them plus the new bytes, they move to its front (CopyTo
        // copies overlapping spans correctly); otherwise they move to an array
        // twice as large, borrowed from the pool, which takes the old one
        // back: the copies stay linear in the bytes received.
        int requiredLength = _dataLength + other.Length;
        byte[] result = requiredLength <= _data.Length
            ? _data
            : TcpBufferPool.Lend(Math.Min(Math.Max(requiredLength, _data.Length * 2), TcpWindowSize));
        _data.AsSpan(_dataOffset, _dataLength).CopyTo(result);
        target = result.AsSpan(_dataLength);
        other.CopyTo(target);

        if (result != _data)
        {
            TcpBufferPool.Return(_data);
        }

        _data = result;
        _dataOffset = 0;
        _dataLength = requiredLength;
    }
}
