// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Devices.Network;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The send side: the send buffer, the segments that leave it as the peer's
/// window allows, the acknowledgments that empty it, the close that queues a
/// FIN behind its bytes, and the segments this end builds.
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// The maximum segment size the SYN segments announce over IPv4: a
    /// 1500 byte Ethernet payload less the IPv4 and TCP headers (20 bytes
    /// each). The drivers take frames up to 2048 bytes.
    /// </summary>
    private const ushort MaximumSegmentSizeIPv4 = 1460;

    /// <summary>
    /// The maximum segment size the SYN segments announce over IPv6: a
    /// 1500 byte Ethernet payload less the 40 byte IPv6 header and the
    /// 20 byte TCP header.
    /// </summary>
    private const ushort MaximumSegmentSizeIPv6 = 1440;

    /// <summary>
    /// The most bytes the send buffer holds: the ones sent and not
    /// acknowledged yet, then the ones waiting for room in the peer's
    /// window. A send blocks while it is full, so what a connection holds to
    /// send stays within 32 KiB whatever the application writes.
    /// </summary>
    internal const int SendBufferSize = 32768;

    /// <summary>
    /// The segment size this end sends until the peer announces one: a
    /// sender that receives no maximum segment size option assumes 536
    /// bytes (RFC 9293, section 3.7.1).
    /// </summary>
    private const ushort DefaultSendSegmentSize = 536;

    /// <summary>
    /// The smallest segment size a peer's option is taken at, Linux's
    /// TCP_MIN_SND_MSS: a peer that announces less would have this end cut
    /// what it sends into a flood of tiny segments.
    /// </summary>
    private const ushort MinimumSendSegmentSize = 48;

    /// <summary>
    /// The duplicate acknowledgments that tell a segment was lost, which is
    /// then sent again without waiting for the timeout (RFC 5681, section
    /// 3.2).
    /// </summary>
    private const int DuplicateAcknowledgmentThreshold = 3;

    /// <summary>
    /// The bytes waiting to leave or to be acknowledged, the ones at
    /// <see cref="TransmissionControlBlock.SndUna"/> first, from
    /// <see cref="_sendOffset"/>. Borrowed from <see cref="TcpBufferPool"/>
    /// when bytes are queued, grown up to <see cref="SendBufferSize"/>, and
    /// given back once the peer acknowledged them all or the connection
    /// ends: empty while nothing waits, unless the pool had no room for it
    /// and the connection kept it. Under the stack's lock.
    /// </summary>
    private byte[] _send = [];

    private int _sendOffset;

    /// <summary>
    /// How many bytes <see cref="_send"/> holds: the ones in flight, then the
    /// ones not sent yet.
    /// </summary>
    private int _sendLength;

    /// <summary>Whether a close asked for a FIN after the bytes the send buffer holds.</summary>
    private bool _finQueued;

    /// <summary>Whether that FIN went out; it takes the sequence number after the last byte.</summary>
    private bool _finSent;

    /// <summary>
    /// The largest segment this end sends: the size the peer's SYN
    /// announced, at most the one this end announced.
    /// </summary>
    private ushort _sendSegmentSize = DefaultSendSegmentSize;

    private int _duplicateAcknowledgments;

    /// <summary>
    /// Whether the segments up to <see cref="_recover"/> are being sent again
    /// one at a time: each acknowledgment that stops short of it sends the
    /// next one at once, so a peer that dropped the segments after a loss
    /// gets them back a round trip apart, not a timeout apart.
    /// </summary>
    private bool _recovering;

    private uint _recover;

    /// <summary>
    /// Room left in the send buffer. A single read of one field, so any
    /// thread may take it without the stack's lock.
    /// </summary>
    public int SendSpace => SendBufferSize - Volatile.Read(ref _sendLength);

    /// <summary>
    /// How many queued bytes have not been sent yet: the ones past
    /// <see cref="TransmissionControlBlock.SndNxt"/>. Under the stack's lock.
    /// </summary>
    private int UnsentLength => _sendLength - (int)Math.Min(TCB.SndNxt - TCB.SndUna, (uint)_sendLength);

    /// <summary>
    /// Copies as many of <paramref name="data"/>'s bytes as the send buffer
    /// has room for, and sends what the peer's window allows. The rest of
    /// the buffer leaves as the peer acknowledges, from the receive path,
    /// and a lost segment is sent again from the timers. Any thread.
    /// </summary>
    /// <returns>How many bytes were taken, 0 when the buffer is full, or -1 once the connection sends no more: it is closing, closed, reset or given up.</returns>
    internal int QueueSend(ReadOnlySpan<byte> data)
    {
        int count;
        using (NetworkStackLock.Enter())
        {
            if (Status is not (Status.ESTABLISHED or Status.CLOSE_WAIT) || _finQueued)
            {
                return -1;
            }

            count = Math.Min(data.Length, SendBufferSize - _sendLength);
            if (count > 0)
            {
                ReserveSend(count);
                data[..count].CopyTo(_send.AsSpan(_sendOffset + _sendLength));
                Volatile.Write(ref _sendLength, _sendLength + count);
                Output();
            }
        }

        if (count > 0)
        {
            NetworkStack.Update();
        }

        return count;
    }

    /// <summary>
    /// Closes this end's sending side, as a socket's close does: the FIN
    /// leaves after every byte the send buffer holds. ESTABLISHED moves to
    /// FIN_WAIT1 and CLOSE_WAIT to LAST_ACK, one step under the stack's lock
    /// with the receive path's own moves, so a FIN the peer sent meanwhile
    /// is not overwritten. Any thread.
    /// </summary>
    /// <returns>The status the connection moved to, or the one it was in when it had nothing to close: its FIN out already, or not connected.</returns>
    internal Status BeginClose()
    {
        Status status;
        using (NetworkStackLock.Enter())
        {
            if (Status == Status.ESTABLISHED)
            {
                Status = Status.FIN_WAIT1;
            }
            else if (Status == Status.CLOSE_WAIT)
            {
                Status = Status.LAST_ACK;
            }
            else
            {
                return Status;
            }

            _finQueued = true;
            Output();
            status = Status;

            // A receive another thread blocks in on the socket ends on the
            // close.
            SignalChanged();
        }

        NetworkStack.Update();
        return status;
    }

    /// <summary>
    /// Sends the queued bytes the peer's window has room for, in segments of
    /// the size the peer announced, then the FIN once every byte went out
    /// and a close asked for it. A short segment waits while bytes are in
    /// flight unless it ends the queued bytes, so a window that opens a
    /// little at a time is not answered with tiny segments (RFC 9293, section
    /// 3.8.6.2.1). Under the stack's lock; the caller sends the outgoing
    /// queue once it lets the lock go.
    /// </summary>
    private void Output()
    {
        // CLOSING as well: the peer's FIN may arrive after a close and before
        // the last queued bytes left, and it still reads them.
        if (Status is not (Status.ESTABLISHED or Status.CLOSE_WAIT or Status.FIN_WAIT1 or Status.CLOSING or Status.LAST_ACK) || _finSent)
        {
            return;
        }

        bool idle = TCB.SndNxt == TCB.SndUna;
        int inFlight = (int)(TCB.SndNxt - TCB.SndUna);
        int unsent = _sendLength - inFlight;
        int room = TCB.SndWnd - inFlight;
        while (unsent > 0 && room > 0)
        {
            int length = Math.Min(Math.Min(unsent, room), _sendSegmentSize);
            if (length < _sendSegmentSize && length < unsent && inFlight > 0)
            {
                break;
            }

            TransmitData(TCB.SndNxt, inFlight, length, length == unsent ? TcpFlags.PSH | TcpFlags.ACK : TcpFlags.ACK);
            TCB.SndNxt += (uint)length;
            StartRoundTrip(TCB.SndNxt);
            inFlight += length;
            unsent -= length;
            room -= length;
        }

        if (_finQueued && unsent == 0)
        {
            TransmitControl(TcpFlags.FIN | TcpFlags.ACK, TCB.SndNxt);
            TCB.SndNxt++;
            _finSent = true;
        }

        if (idle && TCB.SndNxt != TCB.SndUna)
        {
            ArmTimer(_retransmitTimeoutMs);
        }
        else if (idle && unsent > 0 && TCB.SndWnd == 0 && _timerDeadline == 0)
        {
            // Bytes wait behind a closed window: the timer probes it.
            ArmTimer(_retransmitTimeoutMs);
        }
    }

    /// <summary>
    /// Takes the acknowledgment and the window a segment carries (RFC 9293,
    /// section 3.10.7.4). Acknowledged bytes leave the send buffer and
    /// restart the timer; the window is taken unless an earlier segment set
    /// it from newer numbers; the third duplicate acknowledgment sends the
    /// oldest segment again without waiting for the timeout (RFC 5681,
    /// section 3.2), and with nothing in flight any acknowledgment answers
    /// the window probes. Then sends what the window has room for. Under the
    /// stack's lock.
    /// </summary>
    private void AcknowledgeSent(TcpPacket packet)
    {
        uint acknowledgment = packet.AckNumber;
        if (SequenceBefore(acknowledgment, TCB.SndUna) || SequenceBefore(TCB.SndNxt, acknowledgment))
        {
            // An old acknowledgment, or one of bytes never sent.
            return;
        }

        bool windowChanged = false;
        if (SequenceBefore(TCB.SndWl1, packet.SequenceNumber)
            || (TCB.SndWl1 == packet.SequenceNumber && !SequenceBefore(acknowledgment, TCB.SndWl2)))
        {
            windowChanged = TCB.SndWnd != packet.WindowSize;
            TCB.SndWnd = packet.WindowSize;
            TCB.SndWl1 = packet.SequenceNumber;
            TCB.SndWl2 = acknowledgment;
        }

        if (acknowledgment != TCB.SndUna)
        {
            DropAcknowledged((int)Math.Min(acknowledgment - TCB.SndUna, (uint)_sendLength));
            TCB.SndUna = acknowledgment;
            _retransmissions = 0;
            _duplicateAcknowledgments = 0;
            TakeRoundTrip(acknowledgment);

            if (_recovering)
            {
                if (SequenceBefore(acknowledgment, _recover))
                {
                    RetransmitFirst();
                }
                else
                {
                    _recovering = false;
                }
            }

            RestartTimer();
        }
        else if (TCB.SndNxt == TCB.SndUna)
        {
            // Nothing in flight: the peer answers a window probe, or sends
            // on its own. It is there, so the probes count from zero again.
            _retransmissions = 0;
        }
        else if (packet.TcpDataLength == 0 && !packet._syn && !packet._fin && !windowChanged)
        {
            _duplicateAcknowledgments++;
            if (_duplicateAcknowledgments == DuplicateAcknowledgmentThreshold)
            {
                _recover = TCB.SndNxt;
                _recovering = true;
                RetransmitFirst();
                ArmTimer(_retransmitTimeoutMs);
            }
        }

        Output();
    }

    /// <summary>
    /// Sends again the oldest segment the peer has not acknowledged: the
    /// bytes at <see cref="TransmissionControlBlock.SndUna"/>, or our FIN once
    /// every byte before it was acknowledged. Its round trip is not timed,
    /// since the acknowledgment cannot tell which copy arrived (Karn's
    /// algorithm). Under the stack's lock.
    /// </summary>
    private void RetransmitFirst()
    {
        int unacknowledged = (int)Math.Min(TCB.SndNxt - TCB.SndUna, (uint)_sendLength);
        if (unacknowledged > 0)
        {
            int length = Math.Min(unacknowledged, _sendSegmentSize);
            TransmitData(TCB.SndUna, 0, length, length == unacknowledged ? TcpFlags.PSH | TcpFlags.ACK : TcpFlags.ACK);
        }
        else if (_finSent)
        {
            TransmitControl(TcpFlags.FIN | TcpFlags.ACK, TCB.SndNxt - 1);
        }

        _timingRoundTrip = false;
    }

    /// <summary>
    /// Takes the segment size the peer's SYN announces, at most the one this
    /// end announced, 536 bytes when the SYN carries none.
    /// </summary>
    private void TakePeerSegmentSize(TcpPacket packet)
    {
        int size = DefaultSendSegmentSize;
        if (packet.Options is not null)
        {
            foreach (TcpOption option in packet.Options)
            {
                if (option.Kind == TcpPacket.MaximumSegmentSizeOptionKind && option.Data is { Length: 2 } data)
                {
                    size = (data[0] << 8) | data[1];
                }
            }
        }

        _sendSegmentSize = (ushort)Math.Clamp(size, MinimumSendSegmentSize, MaximumSegmentSize);
    }

    /// <summary>
    /// Makes room in <see cref="_send"/> for <paramref name="count"/> more
    /// bytes after the queued ones: moves them to the front of the array, or
    /// to one at least twice as large, at most <see cref="SendBufferSize"/>,
    /// borrowed from <see cref="TcpBufferPool"/>, which takes the old one
    /// back. Under the stack's lock.
    /// </summary>
    private void ReserveSend(int count)
    {
        if (_sendOffset + _sendLength + count <= _send.Length)
        {
            return;
        }

        int required = _sendLength + count;
        byte[] target = required <= _send.Length
            ? _send
            : TcpBufferPool.Lend(Math.Max(required, _send.Length * 2));
        _send.AsSpan(_sendOffset, _sendLength).CopyTo(target);
        if (target != _send)
        {
            TcpBufferPool.Return(_send);
            _send = target;
        }

        _sendOffset = 0;
    }

    /// <summary>
    /// Drops the first <paramref name="count"/> bytes of the send buffer,
    /// which the peer acknowledged. Once it holds no more, the buffer goes
    /// back to <see cref="TcpBufferPool"/> and the next queued bytes borrow
    /// another, unless the pool has no room for it: the connection then
    /// keeps it for them. Under the stack's lock.
    /// </summary>
    private void DropAcknowledged(int count)
    {
        _sendOffset += count;
        Volatile.Write(ref _sendLength, _sendLength - count);
        if (_sendLength == 0)
        {
            // Left to the collector, an array the pool refuses would cost
            // this connection a new one at its next send, and again each
            // time its peer has acknowledged everything.
            if (TcpBufferPool.Return(_send))
            {
                _send = [];
            }

            _sendOffset = 0;
        }
    }

    /// <summary>
    /// Gives the send buffer back to <see cref="TcpBufferPool"/> and leaves
    /// the connection with an empty one: the connection sends no more. An
    /// array the pool has no room for is left to the collector. Under the
    /// stack's lock.
    /// </summary>
    private void ReturnSendBuffer()
    {
        TcpBufferPool.Return(_send);
        _send = [];
        _sendOffset = 0;
        Volatile.Write(ref _sendLength, 0);
    }

    /// <summary>
    /// Sends a segment without data at <see cref="TransmissionControlBlock.SndNxt"/>.
    /// The segment is built from the TCB and queued under the stack's lock,
    /// so the numbers it carries are the ones the receive path sees next; the
    /// queue is pumped after the lock is let go. A SYN announces the largest
    /// segment this end takes, without which the peer sends 536 bytes at
    /// most; it takes a sequence number and is sent again until the peer
    /// acknowledges it. A FIN goes through <see cref="BeginClose"/>, behind
    /// the bytes the send buffer holds.
    /// </summary>
    /// <param name="flag">The segment's flags.</param>
    /// <param name="returnMac">For the answer to a SYN, the MAC address the SYN came from.</param>
    public void SendEmptyPacket(TcpFlags flag, MacAddress? returnMac = null)
    {
        using (NetworkStackLock.Enter())
        {
            TransmitControl(flag, TCB.SndNxt, returnMac);

            if ((flag & TcpFlags.SYN) != 0)
            {
                bool idle = TCB.SndNxt == TCB.SndUna;
                TCB.SndNxt++;
                StartRoundTrip(TCB.SndNxt);
                if (idle)
                {
                    ArmTimer(_retransmitTimeoutMs);
                }
            }
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// The maximum segment size this end's SYN announces, by the IP version
    /// of its local address.
    /// </summary>
    private ushort MaximumSegmentSize => LocalEndPoint.Address is Address6 ? MaximumSegmentSizeIPv6 : MaximumSegmentSizeIPv4;

    /// <summary>
    /// Queues a segment without data at <paramref name="sequenceNumber"/>; a
    /// SYN carries the maximum segment size option. Moves nothing on, so it
    /// sends a segment again as well as for the first time. Under the stack's
    /// lock.
    /// </summary>
    /// <param name="flags">The segment's flags.</param>
    /// <param name="sequenceNumber">The segment's sequence number.</param>
    /// <param name="returnMac">For the answer to a SYN, the MAC address the SYN came from.</param>
    private void TransmitControl(TcpFlags flags, uint sequenceNumber, MacAddress? returnMac = null)
    {
        ushort window = AnnounceWindow();
        TcpPacket packet = (flags & TcpFlags.SYN) != 0
            ? new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                sequenceNumber, TCB.RcvNxt, (byte)flags, window, MaximumSegmentSize)
            : new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                sequenceNumber, TCB.RcvNxt, 20, (byte)flags, window, 0);
        packet.Network.Enqueue(returnMac);
    }

    /// <summary>
    /// Queues a segment carrying <paramref name="length"/> bytes of the send
    /// buffer from <paramref name="offset"/>, offset 0 being the byte at
    /// <see cref="TransmissionControlBlock.SndUna"/>. A full segment goes in a
    /// lent frame, which the outgoing buffer hands back once the device took
    /// it. Moves nothing on. Under the stack's lock.
    /// </summary>
    private void TransmitData(uint sequenceNumber, int offset, int length, TcpFlags flags)
    {
        TcpPacket packet = TcpPacket.CreateInLentFrame(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
            sequenceNumber, TCB.RcvNxt, (byte)flags, AnnounceWindow(), _send.AsSpan(_sendOffset + offset, length));
        packet.Network.Enqueue();
    }
}
