// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Net.Sockets;
using Cosmos.Kernel.Core.IO;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// The receive path: a received segment goes to the handler of the
/// connection's state (RFC 9293, section 3.10.7), once its sequence numbers
/// were tested against the window. The two moves that end a connection are
/// here as well: the failure its owner hears about, and TIME_WAIT.
/// </summary>
internal partial class TcpConnection
{
    /// <summary>
    /// How long a connection stays in TIME_WAIT: twice the maximum segment
    /// lifetime, 60 seconds as on Linux (TCP_TIMEWAIT_LEN). It answers a FIN
    /// the peer sends again because our acknowledgment of it was lost, and
    /// keeps a late segment of this connection out of a new one between the
    /// same ends.
    /// </summary>
    private const int TimeWaitMs = 60_000;

    /// <summary>
    /// The most connections kept in TIME_WAIT. A server that closes first
    /// leaves one per request, and each takes a slot every lookup of the
    /// connection table scans; past this count the oldest one ends early, as
    /// lwIP does when it runs out of control blocks.
    /// </summary>
    private const int MaximumTimeWaitConnections = 64;

    /// <summary>
    /// Handles incoming TCP packets according to the current connection
    /// status, which is not CLOSED: <see cref="Deliver"/> answers for a
    /// connection that ended.
    /// </summary>
    internal void ReceiveData(TcpPacket packet)
    {
        ReceiveDataInternal(packet);

        // A thread waiting on the connection looks again: a receive for
        // the bytes, a send for room in the buffer, a close for the
        // acknowledgment of its FIN.
        SignalChanged();

        // A detached connection has no owner left to clean it up: reap it
        // from the connection table once the state machine lands on CLOSED.
        if (Detached && Status == Status.CLOSED)
        {
            RemoveConnection(this);
        }

        // What the acknowledgment let out of the send buffer.
        NetworkStack.Update();
    }

    private void ReceiveDataInternal(TcpPacket packet)
    {
        if (Status == Status.LISTEN)
        {
            ProcessListen(packet);
        }
        else if (Status == Status.SYN_SENT)
        {
            ProcessSynSent(packet);
        }
        else if (Status == Status.TIME_WAIT)
        {
            ProcessTimeWait(packet);
        }
        else if (Status == Status.SYN_RECEIVED && packet._syn && !packet._ack && packet.SequenceNumber == TCB.IRS)
        {
            // The peer did not get our SYN|ACK and sent its SYN again.
            TransmitControl(TcpFlags.SYN | TcpFlags.ACK, TCB.ISS, packet.Network.SourceMac);
        }
        else
        {
            // Taken: a segment from RcvNxt on whose bytes end within the
            // window, its last byte at RCV.NXT+RCV.WND-1 at most (RFC 9293,
            // section 3.10.7.4), or one that repeats what came before
            // RcvNxt. Any other is acknowledged and dropped.
            uint end = packet.SequenceNumber + packet.TcpDataLength;
            bool fits = !SequenceBefore(TCB.RcvNxt + ReceiveWindow, end);
            if (fits && (!SequenceBefore(packet.SequenceNumber, TCB.RcvNxt) || IsRepeat(packet)))
            {
                switch (Status)
                {
                    case Status.SYN_RECEIVED:
                        ProcessSynReceived(packet);
                        break;
                    case Status.ESTABLISHED:
                        ProcessEstablished(packet);
                        break;
                    case Status.FIN_WAIT1:
                        ProcessFinWait1(packet);
                        break;
                    case Status.FIN_WAIT2:
                        ProcessFinWait2(packet);
                        break;
                    case Status.CLOSE_WAIT:
                        ProcessCloseWait(packet);
                        break;
                    case Status.CLOSING:
                        ProcessClosing(packet);
                        break;
                    case Status.LAST_ACK:
                        ProcessLastAck(packet);
                        break;
                    default:
                        Serial.WriteString($"[TCP] Unknown TCP connection state = {(int)Status}\n");
                        break;
                }
            }
            else
            {
                if (!packet._rst)
                {
                    // Bytes at RcvNxt the window has no room for, the peer's
                    // probe of a closed window among them: dropped, but the
                    // acknowledgment they carry is as valid as a bare one's,
                    // which the RFC takes under a closed window (section
                    // 3.10.7.4). Taken in the states that send data, so a
                    // peer that acknowledges on its own segments does not
                    // stall this end's sending while its window is shut.
                    if (!fits && packet.SequenceNumber == TCB.RcvNxt && packet._ack && !packet._syn
                        && Status is Status.ESTABLISHED or Status.CLOSE_WAIT)
                    {
                        AcknowledgeSent(packet);
                    }

                    SendEmptyPacket(TcpFlags.ACK);
                }
            }
        }
    }

    /// <summary>
    /// Whether a segment starts before RcvNxt and reaches it, its FIN
    /// counted: the peer sends again bytes or a FIN this end took, and the
    /// acknowledgment it carries may be newer. When both ends close at
    /// once, a BSD peer, QEMU's user network among them, acknowledges our
    /// FIN with its own FIN again. Such a segment goes to the state's
    /// handler, which takes its acknowledgment but not its bytes or its
    /// FIN, since they do not start at RcvNxt, and acknowledges it. Under
    /// RFC 9293 (section 3.10.7.4) a segment that ends at RcvNxt is dropped
    /// whole, and our FIN, which it acknowledged, went out again at the
    /// retransmission timeout; Linux and BSD take its acknowledgment. A
    /// segment that goes past RcvNxt is acceptable to the RFC, which takes
    /// its new bytes, as Linux and BSD do: here they are left for the peer
    /// to send again from RcvNxt.
    /// A reset or a SYN before RcvNxt is still dropped, and so is any
    /// segment in SYN_RECEIVED, where only the peer's SYN precedes RcvNxt.
    /// </summary>
    private bool IsRepeat(TcpPacket packet)
    {
        uint end = packet.SequenceNumber + packet.TcpDataLength + (packet._fin ? 1u : 0u);
        return packet._ack && !packet._rst && !packet._syn && Status != Status.SYN_RECEIVED
            && SequenceBefore(packet.SequenceNumber, TCB.RcvNxt) && !SequenceBefore(end, TCB.RcvNxt);
    }

    /// <summary>
    /// Processes a segment that reaches a listening connection (RFC 9293,
    /// section 3.10.7.2): a reset is ignored, an acknowledgment gets a reset,
    /// and a SYN starts a handshake. Anything else, a FIN without the ACK
    /// flag or a SYN|FIN, opens nothing and is dropped, as Linux drops it.
    /// </summary>
    public void ProcessListen(TcpPacket packet)
    {
        if (packet._rst)
        {
            // Dropped: a reset on a port that only listens resets nothing.
            return;
        }

        if (packet._ack)
        {
            // An acknowledgment of nothing this listener sent: a late segment
            // of a connection that ended, a FIN the peer sends again
            // included. It gets a reset, so the peer drops its side. The
            // listener keeps listening.
            SendReset(packet);
        }
        else if (packet._syn && !packet._fin)
        {
            _children ??= [];
            if (_children.Count >= _backlog)
            {
                // The port holds as many connections as its backlog. No
                // answer, so the peer sends its SYN again a second or more
                // later, when an accept may have made room, as Linux drops a
                // SYN its full accept queue has no room for.
                return;
            }

            // The listener stays in LISTEN: the SYN opens a connection of
            // its own, which the port holds until a socket accepts it. Its
            // local address is the one the SYN was sent to (RFC 9293,
            // section 3.9.1.1), so the answer leaves by the adapter that has
            // it, and the peer's next segment finds the connection.
            TcpConnection connection = CreateConnection(LocalEndPoint.Port, packet.SourcePort, packet.DestinationIP, packet.SourceIP);
            connection._listener = this;
            _children.Add(connection);
            connection.OpenPassive(packet);
        }
    }

    /// <summary>
    /// Answers a segment of a connection this end does not have, or a wrong
    /// acknowledgment during a handshake, with a reset, made from the segment
    /// alone (RFC 9293, sections 3.5.2 and 3.10.7.1): at the sequence number
    /// it acknowledges or, without the ACK flag, at 0, acknowledging all it
    /// holds, a SYN and a FIN counted for one each. A reset gets none. It
    /// goes straight back to the MAC address the segment came from, as an
    /// ICMPv6 echo reply does: any host can send such a segment, and the
    /// receive path would hold the stack's lock while it waited for ARP or
    /// Neighbor Discovery. A reset the device refuses is not sent again: the
    /// peer's next segment gets another. Under the stack's lock.
    /// </summary>
    private static void SendReset(TcpPacket packet)
    {
        if (packet._rst || !NetworkStack.AddressMap.TryGetValue(packet.DestinationIP, out INetworkDevice? device))
        {
            return;
        }

        uint sequenceNumber = packet.AckNumber;
        uint acknowledgment = 0;
        TcpFlags flags = TcpFlags.RST;
        if (!packet._ack)
        {
            sequenceNumber = 0;
            acknowledgment = packet.SequenceNumber + packet.TcpDataLength + (packet._syn ? 1u : 0u) + (packet._fin ? 1u : 0u);
            flags |= TcpFlags.ACK;
        }

        TcpPacket reset = new(packet.DestinationIP, packet.SourceIP, packet.DestinationPort, packet.SourcePort,
            sequenceNumber, acknowledgment, 20, (byte)flags, 0, 0);
        reset.Network.DestinationMac = packet.Network.SourceMac;
        device.Send(reset.RawData, reset.RawData.Length);
    }

    /// <summary>
    /// Processes a TCP SYN_RECEIVED state packet and updates the connection status accordingly.
    /// A reset drops the handshake (<see cref="DropHandshake"/>).
    /// </summary>
    public void ProcessSynReceived(TcpPacket packet)
    {
        if (packet._rst)
        {
            DropHandshake();
        }
        else if (packet._ack)
        {
            // It must acknowledge our SYN|ACK: SND.UNA < SEG.ACK <= SND.NXT.
            if (SequenceBefore(TCB.SndUna, packet.AckNumber) && !SequenceBefore(TCB.SndNxt, packet.AckNumber))
            {
                TCB.SndUna = packet.AckNumber;
                TCB.SndWnd = packet.WindowSize;
                TCB.SndWl1 = packet.SequenceNumber;
                TCB.SndWl2 = packet.AckNumber;
                TakeRoundTrip(packet.AckNumber);
                _retransmissions = 0;
                _timerDeadline = 0;

                Status = Status.ESTABLISHED;

                // The handshake's last segment may carry the peer's first
                // bytes, or its FIN.
                if (packet.TcpDataLength > 0 || packet._fin)
                {
                    ProcessEstablished(packet);
                }

                // A socket waiting to accept on the port takes it.
                _listener?.SignalChanged();
            }
            else
            {
                SendReset(packet);
            }
        }
    }

    /// <summary>
    /// Processes a SYN_SENT state TCP packet and updates the connection state
    /// accordingly. An acknowledgment must be the one of our SYN: a reset
    /// that carries it refuses the connection, one that does not is ignored,
    /// and any other acknowledgment is answered with a reset (RFC 9293,
    /// section 3.10.7.3), followed the first time by our SYN again. A SYN|ACK
    /// establishes the connection; a bare SYN, a simultaneous open, closes
    /// it.
    /// </summary>
    public void ProcessSynSent(TcpPacket packet)
    {
        bool acknowledgesSyn = packet._ack && packet.AckNumber == TCB.SndNxt;

        if (packet._rst)
        {
            if (acknowledgesSyn)
            {
                Abort(SocketError.ConnectionRefused);
                Serial.WriteString("[TCP] Connection refused by remote computer.\n");
            }

            return;
        }

        if (packet._ack && !acknowledgesSyn)
        {
            SendReset(packet);
            Serial.WriteString("[TCP] Bad ACK received at SYN_SENT.\n");

            // Such a peer still holds a connection between the same ends,
            // one this end closed or lost in a restart, and the reset ends
            // it. The SYN goes again behind the reset instead of a second
            // later at its timeout, as on Linux. The timeout does not
            // double, since nothing was lost. Only once: a peer that answers
            // each SYN this way would otherwise exchange segments with this
            // end without a pause.
            if (_retransmissions == 0)
            {
                _retransmissions++;
                _timingRoundTrip = false;
                TransmitControl(TcpFlags.SYN, TCB.ISS);
                ArmTimer(_retransmitTimeoutMs);
            }

            return;
        }

        if (!packet._syn)
        {
            return;
        }

        TCB.IRS = packet.SequenceNumber;
        TCB.RcvNxt = packet.SequenceNumber + 1;

        // The window our SYN announced starts after the peer's SYN.
        _receiveEdge = TCB.RcvNxt + TCB.RcvWnd;

        if (packet._ack)
        {
            TCB.SndUna = packet.AckNumber;
            TCB.SndWnd = packet.WindowSize;
            TCB.SndWl1 = packet.SequenceNumber;
            TCB.SndWl2 = packet.AckNumber;
            TakePeerSegmentSize(packet);
            TakeRoundTrip(packet.AckNumber);
            _retransmissions = 0;
            _timerDeadline = 0;

            Status = Status.ESTABLISHED;

            SendEmptyPacket(TcpFlags.ACK);
        }
        else
        {
            Status = Status.CLOSED;
            Serial.WriteString("[TCP] Simultaneous open not supported.\n");
        }
    }

    /// <summary>
    /// Processes a ESTABLISHED state TCP packet.
    /// </summary>
    public void ProcessEstablished(TcpPacket packet)
    {
        if (packet._rst)
        {
            Abort(SocketError.ConnectionReset);
            return;
        }

        // A segment without the ACK flag is dropped once the connection is
        // synchronized (RFC 9293, section 3.10.7.4), a FIN included: taken,
        // it ended the peer's stream without the gap test below.
        if (packet._ack)
        {
            // Something not yet sent
            if (SequenceBefore(TCB.SndNxt, packet.AckNumber))
            {
                SendEmptyPacket(TcpFlags.ACK);
                return;
            }

            AcknowledgeSent(packet);

            // Data is taken from every segment that carries it, PSH or not: a
            // peer sets PSH on the last segment of a write only. The segment
            // that continues the stream is appended. One past a gap, a lost
            // segment before it, is held with its FIN until the bytes before
            // it arrive (RFC 9293, section 3.10.7.4, SHLD-31); one before
            // RcvNxt repeats bytes taken already. Every segment is
            // acknowledged at once (RFC 5681, section 4.2): past a gap the
            // acknowledgment repeats RcvNxt, which tells the peer where to
            // resend from, and the one of the segment that fills the gap
            // covers what was held behind it.
            if (packet.TcpDataLength > 0 || packet._fin)
            {
                if (packet.SequenceNumber != TCB.RcvNxt)
                {
                    if (SequenceBefore(TCB.RcvNxt, packet.SequenceNumber))
                    {
                        HoldSegment(packet);
                    }

                    SendEmptyPacket(TcpFlags.ACK);
                    return;
                }

                // Appended before RcvNxt moves on, so bytes the buffer has
                // no room for, which throw, move nothing on.
                AppendToData(packet.TcpData);
                TCB.RcvNxt += packet.TcpDataLength;

                if (packet._fin || TakeHeld())
                {
                    ReceiveFin();
                }
                else
                {
                    SendEmptyPacket(TcpFlags.ACK);
                }
            }
        }
    }

    /// <summary>
    /// Takes the peer's FIN in ESTABLISHED, its data already appended. The
    /// peer sends nothing more, so the connection waits in CLOSE_WAIT for
    /// its owner to close it, and may still send until then: a client that
    /// shuts down its sending side after a request reads the answer. Our
    /// FIN leaves when the socket closes, with the ACK flag. Bytes held
    /// past the FIN, which a peer has no reason to send, are dropped, as
    /// Linux drops them (tcp_fin).
    /// </summary>
    private void ReceiveFin()
    {
        DropHeld();
        TCB.RcvNxt++;

        // Moved on after the data, so a reader that sees CLOSE_WAIT also
        // finds every byte the peer sent.
        Status = Status.CLOSE_WAIT;

        SendEmptyPacket(TcpFlags.ACK);
    }

    /// <summary>
    /// Process FIN_WAIT1 Status: our FIN is queued or out. The peer's
    /// acknowledgment of it moves on to FIN_WAIT2; the peer's own FIN moves
    /// on to TIME_WAIT once ours is acknowledged, to CLOSING before.
    /// </summary>
    public void ProcessFinWait1(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
            return;
        }

        if (packet._ack)
        {
            AcknowledgeSent(packet);
        }

        bool finAcknowledged = _finSent && TCB.SndUna == TCB.SndNxt;
        if (SkipDataAfterClose(packet))
        {
            TCB.RcvNxt++;

            SendEmptyPacket(TcpFlags.ACK);

            if (finAcknowledged)
            {
                EnterTimeWait();
            }
            else
            {
                Status = Status.CLOSING;
            }
        }
        else if (finAcknowledged)
        {
            Status = Status.FIN_WAIT2;
            ArmFinWait2Timer();
        }
    }

    /// <summary>
    /// Process FIN_WAIT2 Status: our FIN is acknowledged, and the peer's ends
    /// the connection in TIME_WAIT. Once no socket owns the connection, the
    /// wait for it is bounded (<see cref="ArmFinWait2Timer"/>).
    /// </summary>
    public void ProcessFinWait2(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
        }
        else if (SkipDataAfterClose(packet))
        {
            TCB.RcvNxt++;

            SendEmptyPacket(TcpFlags.ACK);

            EnterTimeWait();
        }
    }

    /// <summary>
    /// Skips the bytes a segment carries after this end closed: nothing
    /// reads them any more, but their acknowledgment lets the peer go on to
    /// its FIN. A segment past a gap is held as in ESTABLISHED, its
    /// sequence numbers only (<see cref="HoldSegment"/>), and skipped with
    /// the segment that fills the gap. Under the stack's lock.
    /// </summary>
    /// <returns>Whether the peer's FIN comes next, the segment's own or one held past a gap it filled: the caller takes it.</returns>
    private bool SkipDataAfterClose(TcpPacket packet)
    {
        if (packet.SequenceNumber != TCB.RcvNxt)
        {
            if (SequenceBefore(TCB.RcvNxt, packet.SequenceNumber))
            {
                HoldSegment(packet);
            }

            SendEmptyPacket(TcpFlags.ACK);
            return false;
        }

        TCB.RcvNxt += packet.TcpDataLength;
        if (packet._fin)
        {
            // Nothing follows the peer's FIN.
            DropHeld();
            return true;
        }

        if (TakeHeld())
        {
            return true;
        }

        if (packet.TcpDataLength > 0)
        {
            SendEmptyPacket(TcpFlags.ACK);
        }

        return false;
    }

    /// <summary>
    /// Process CLOSING Status: the peer's FIN came before the acknowledgment
    /// of ours, which moves on to TIME_WAIT, from the peer's FIN sent again
    /// as well (<see cref="IsRepeat"/>). Our FIN may not have left yet,
    /// behind bytes still queued: an acknowledgment of those bytes lets more
    /// of them out and ends nothing.
    /// </summary>
    public void ProcessClosing(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
        }
        else if (packet._ack)
        {
            AcknowledgeSent(packet);
            AcknowledgeRepeat(packet);
            if (_finSent && TCB.SndUna == TCB.SndNxt)
            {
                EnterTimeWait();
            }
        }
    }

    /// <summary>
    /// Process TIME_WAIT Status: a FIN the peer sends again, because our
    /// acknowledgment of it was lost, is acknowledged again and the wait
    /// starts over (RFC 9293, section 3.10.7.4).
    /// </summary>
    private void ProcessTimeWait(TcpPacket packet)
    {
        if (packet._fin && !packet._rst)
        {
            SendEmptyPacket(TcpFlags.ACK);
            ArmTimer(TimeWaitMs);
        }
    }

    /// <summary>
    /// Process CLOSE_WAIT Status: the peer closed its side and acknowledges
    /// what this end still sends, until the socket closes.
    /// </summary>
    public void ProcessCloseWait(TcpPacket packet)
    {
        if (packet._rst)
        {
            Abort(SocketError.ConnectionReset);
        }
        else if (packet._ack)
        {
            AcknowledgeSent(packet);
            AcknowledgeRepeat(packet);
        }
    }

    /// <summary>
    /// Process LAST_ACK Status: our FIN follows the peer's, and the
    /// acknowledgment that covers it ends the connection. One that only
    /// covers data sent before it moves the send window on.
    /// </summary>
    public void ProcessLastAck(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;
        }
        else if (packet._ack)
        {
            AcknowledgeSent(packet);
            if (_finSent && TCB.SndUna == TCB.SndNxt)
            {
                Status = Status.CLOSED;
            }
            else
            {
                AcknowledgeRepeat(packet);
            }
        }
    }

    /// <summary>
    /// Acknowledges a segment that carries bytes or a FIN once the peer's
    /// FIN was taken, in CLOSE_WAIT, CLOSING and LAST_ACK: it can only
    /// repeat what the peer sent, our acknowledgment of it lost. Under the
    /// stack's lock.
    /// </summary>
    private void AcknowledgeRepeat(TcpPacket packet)
    {
        if (packet.TcpDataLength > 0 || packet._fin)
        {
            SendEmptyPacket(TcpFlags.ACK);
        }
    }

    /// <summary>
    /// Ends the connection on a failure its owner hears about through
    /// <see cref="Error"/>: the peer reset or refused it, or stopped
    /// acknowledging. The send buffer goes; what was received stays readable.
    /// Under the stack's lock.
    /// </summary>
    private void Abort(SocketError error)
    {
        Error = error;
        Status = Status.CLOSED;
        _timerDeadline = 0;
        ReturnSendBuffer();
        DropHeld();
    }

    /// <summary>
    /// Enters TIME_WAIT once both FINs are acknowledged, for
    /// <see cref="TimeWaitMs"/>. The buffers go: nothing reads or sends on
    /// the connection any more. Past <see cref="MaximumTimeWaitConnections"/>
    /// the oldest connection in TIME_WAIT ends now. Under the stack's lock.
    /// </summary>
    private void EnterTimeWait()
    {
        Status = Status.TIME_WAIT;
        ReleaseBuffers();
        ArmTimer(TimeWaitMs);

        int waiting = 0;
        TcpConnection? oldest = null;
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.Status == Status.TIME_WAIT)
            {
                waiting++;
                if (oldest is null || connection._timerDeadline - oldest._timerDeadline < 0)
                {
                    oldest = connection;
                }
            }
        }

        if (waiting > MaximumTimeWaitConnections && oldest is not null)
        {
            oldest.Status = Status.CLOSED;
            oldest._timerDeadline = 0;
        }
    }
}
