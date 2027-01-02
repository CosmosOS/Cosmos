// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using NUnit.Framework;

// The segments these cases hand a connection are built through the
// experimental packet seam, so they opt into it rather than the project doing
// so for every other fixture.
#pragma warning disable COSMOS0002

namespace Cosmos.Kernel.Tests.System.Network.Protocols.Tcp;

public class TcpConnectionTest
{
    private TcpConnection _target = null!;

    [SetUp]
    public void Setup()
    {
        _target = TcpConnection.CreateConnection(0, 0, new Address4(1, 2, 3, 4), new Address4(1, 2, 3, 4));
    }

    [TestFixture]
    public class AppendToData : TcpConnectionTest
    {
        [Test]
        public void WhenBothData_AndOtherAreEmpty_DataIsEmpty()
        {
            _target.AppendToData([]);

            Assert.That(_target.Data.Length, Is.EqualTo(0));
        }

        [Test]
        public void WhenDataIsNotEmpty_AndOtherIsEmpty_DataDoesNotChange()
        {
            _target.AppendToData([0, 1]);

            _target.AppendToData([]);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([0, 1]));
        }

        [Test]
        public void WhenDataIsNotEmpty_AndOtherIsNotEmpty_OtherIsAppendedToData()
        {
            _target.AppendToData([0, 1]);

            _target.AppendToData([2, 3]);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([0, 1, 2, 3]));
        }

        [Test]
        public void WhenPartOfDataWasRead_AndOtherIsAppended_TheUnreadDataIsKept()
        {
            _target.AppendToData([0, 1, 2, 3]);
            _target.AdvanceDataOffset(3);

            _target.AppendToData([4, 5]);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(new byte[] { 3, 4, 5 }));
        }

        [Test]
        public void WhenPartOfDataWasRead_AndOtherOutgrowsTheBuffer_TheUnreadDataIsKept()
        {
            _target.AppendToData([0, 1, 2, 3]);
            _target.AdvanceDataOffset(3);

            byte[] other = Enumerable.Range(4, 100).Select(i => (byte)i).ToArray();
            _target.AppendToData(other);

            byte[] expected = [3, .. other];
            Assert.That(_target.Data.ToArray(), Is.EqualTo(expected));
        }

        [Test]
        public void WhenAllDataWasRead_AndOtherIsAppended_OnlyOtherIsKept()
        {
            _target.AppendToData([0, 1, 2]);
            _target.AdvanceDataOffset(3);

            _target.AppendToData([3, 4]);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
        }

        [Test]
        public void WhenOtherWouldTakeTheBufferPastTheWindow_ItThrows_AndDataDoesNotChange()
        {
            _target.AppendToData(new byte[TcpConnection.TcpWindowSize - 1]);

            Assert.Throws<InvalidOperationException>(() => _target.AppendToData([0, 1]));
            Assert.That(_target.Data.Length, Is.EqualTo(TcpConnection.TcpWindowSize - 1));
        }

        [Test]
        public void WhenTheBufferGrows_ItStaysWithinTheWindow()
        {
            for (int i = 0; i < 22; i++)
            {
                _target.AppendToData(new byte[1460]);
            }

            _target.AppendToData(new byte[TcpConnection.TcpWindowSize - (22 * 1460)]);

            Assert.That(_target.Data.Length, Is.EqualTo(TcpConnection.TcpWindowSize));
            Assert.That(ReceiveBuffer(_target).Length, Is.EqualTo(TcpConnection.TcpWindowSize));
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_data")]
    private static extern ref byte[] ReceiveBuffer(TcpConnection connection);

    // Segments handed to the state's handler as the stack hands them, in the
    // orders a lossy link gives. The acknowledgments the connection answers
    // with find no interface here and are dropped; the Network suite reads
    // them off a device.
    [TestFixture]
    public class SegmentsPastAGap : TcpConnectionTest
    {
        private const uint First = 5000;
        private const int SegmentSize = 1460;

        private static readonly Address4 s_local = new(10, 0, 2, 15);
        private static readonly Address4 s_peer = new(10, 0, 2, 2);

        [SetUp]
        public void Establish()
        {
            _target.Status = Status.ESTABLISHED;
            _target.TCB.RcvNxt = First;
        }

        private static byte[] Stream(int length)
        {
            byte[] bytes = new byte[length];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)((i * 7) + (i >> 8));
            }

            return bytes;
        }

        private static TcpPacket Segment(byte[] stream, int offset, int length, uint first, bool fin)
        {
            byte flags = (byte)(fin ? TcpFlags.ACK | TcpFlags.FIN : TcpFlags.ACK);
            uint sequence = first + (uint)offset;
            return length == 0
                ? new TcpPacket(s_peer, s_local, 40000, 6000, sequence, 0, 20, flags, 8192, 0)
                : new TcpPacket(s_peer, s_local, 40000, 6000, sequence, 0, 20, flags, 8192, 0, stream.AsSpan(offset, length).ToArray());
        }

        // The stream's bytes from offset on reach the connection as one
        // segment, the stream's first byte at sequence number first.
        private void Arrive(byte[] stream, int offset, int length, uint first = First, bool fin = false)
        {
            _target.ProcessEstablished(Segment(stream, offset, length, first, fin));
        }

        [Test]
        public void WhenASegmentArrivesPastAGap_NothingIsReadable_AndRcvNxtStays()
        {
            byte[] stream = Stream(3000);

            Arrive(stream, 1000, 1000);

            Assert.That(_target.Data.Length, Is.Zero);
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First));
        }

        [Test]
        public void WhenTheGapFills_TheHeldBytesFollowTheOnesThatFilledIt()
        {
            byte[] stream = Stream(3000);
            Arrive(stream, 1000, 1000);
            Arrive(stream, 2000, 1000);

            Arrive(stream, 0, 1000);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 3000));
        }

        [Test]
        public void WhenOnlyTheFirstGapFills_TheBytesPastTheNextOneStayHeld()
        {
            byte[] stream = Stream(5000);
            Arrive(stream, 1000, 1000);
            Arrive(stream, 3000, 1000);

            Arrive(stream, 0, 1000);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(0, 2000).ToArray()));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 2000));

            Arrive(stream, 2000, 1000);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(0, 4000).ToArray()));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 4000));
        }

        [Test]
        public void WhenAWindowOfSegmentsArrivesLastFirst_TheStreamIsWhole()
        {
            byte[] stream = Stream(TcpConnection.TcpWindowSize);

            for (int offset = (stream.Length - 1) / SegmentSize * SegmentSize; offset >= 0; offset -= SegmentSize)
            {
                Arrive(stream, offset, Math.Min(SegmentSize, stream.Length - offset));
            }

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + (uint)stream.Length));
            Assert.That(ReceiveBuffer(_target).Length, Is.EqualTo(TcpConnection.TcpWindowSize));
        }

        [Test]
        public void WhenEveryOtherSegmentOfAWindowIsLost_TheStreamIsWholeOnceTheyArrive()
        {
            byte[] stream = Stream(TcpConnection.TcpWindowSize);

            // The segments at odd places first, eleven ranges apart from each
            // other, then the ones between them.
            for (int pass = 1; pass >= 0; pass--)
            {
                for (int index = pass; index * SegmentSize < stream.Length; index += 2)
                {
                    int offset = index * SegmentSize;
                    Arrive(stream, offset, Math.Min(SegmentSize, stream.Length - offset));
                }

                if (pass == 1)
                {
                    Assert.That(_target.Data.Length, Is.Zero);
                }
            }

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + (uint)stream.Length));
        }

        [Test]
        public void WhenHeldSegmentsOverlapAndRepeat_EachByteIsKeptOnce()
        {
            byte[] stream = Stream(3500);
            Arrive(stream, 1000, 1000);
            Arrive(stream, 1500, 1000);
            Arrive(stream, 1000, 1000);
            Arrive(stream, 3000, 500);
            Arrive(stream, 2400, 700);
            Arrive(stream, 1200, 300);

            Arrive(stream, 0, 1000);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 3500));
        }

        [Test]
        public void WhenTheSegmentThatFillsAGapRunsOverHeldBytes_TheStreamGoesOnPastThem()
        {
            byte[] stream = Stream(4000);
            Arrive(stream, 1000, 200);
            Arrive(stream, 1500, 1000);
            Arrive(stream, 3000, 1000);

            // Covers the first range whole and ends inside the second.
            Arrive(stream, 0, 2000);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(0, 2500).ToArray()));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 2500));

            Arrive(stream, 2500, 500);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
        }

        [Test]
        public void WhenTheBufferGrowsWhileBytesAreHeld_TheyKeepTheirPlace()
        {
            byte[] stream = Stream(5460);
            Arrive(stream, 0, 1000);
            _target.AdvanceDataOffset(600);

            // Each ends past the buffer, which grows: the first time with
            // the unread bytes in front, the second with the held ones too.
            Arrive(stream, 2000, SegmentSize);
            Arrive(stream, 4000, SegmentSize);
            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(600, 400).ToArray()));

            // Every byte read while others are held: the buffer stays.
            _target.AdvanceDataOffset(400);
            Assert.That(ReceiveBuffer(_target).Length, Is.Not.Zero);

            Arrive(stream, 1000, 1000);
            Arrive(stream, 3460, 540);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(1000).ToArray()));

            _target.AdvanceDataOffset(_target.Data.Length);
            Assert.That(ReceiveBuffer(_target).Length, Is.Zero);
        }

        [Test]
        public void WhenTheBufferMovesItsBytesToItsFront_TheHeldOnesMoveWithThem()
        {
            byte[] stream = Stream(34000);
            for (int offset = 0; offset < 30000; offset += 1000)
            {
                Arrive(stream, offset, 1000);
            }

            // 10,000 bytes left to read near the end of the full-size
            // buffer. The first segment past the gap fits behind them, the
            // second does not: the unread bytes and the first move to the
            // front.
            _target.AdvanceDataOffset(20000);
            Arrive(stream, 31000, 1000);
            Arrive(stream, 33000, 1000);

            Arrive(stream, 30000, 1000);
            Arrive(stream, 32000, 1000);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(20000).ToArray()));
            Assert.That(ReceiveBuffer(_target).Length, Is.EqualTo(TcpConnection.TcpWindowSize));
        }

        [Test]
        public void WhenASegmentEndsPastTheRoomOfTheBuffer_ItIsNotHeld()
        {
            byte[] stream = Stream(TcpConnection.TcpWindowSize + 2000);
            Arrive(stream, 0, 1000);

            // The window never reaches there: 1,000 bytes wait to be read.
            Arrive(stream, TcpConnection.TcpWindowSize - 500, 1000);
            Arrive(stream, 1000, TcpConnection.TcpWindowSize - 1500);

            Assert.That(_target.Data.Length, Is.EqualTo(TcpConnection.TcpWindowSize - 500));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + TcpConnection.TcpWindowSize - 500));
        }

        [Test]
        public void WhenMoreRangesArriveThanAreHeld_TheLastIsLeftForThePeerToSendAgain()
        {
            byte[] stream = Stream(2000);

            // Seventeen ranges of ten bytes, a hundred apart.
            for (int range = 1; range <= 17; range++)
            {
                Arrive(stream, range * 100, 10);
            }

            Arrive(stream, 0, 100);
            for (int range = 1; range <= 16; range++)
            {
                Arrive(stream, (range * 100) + 10, 90);
            }

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(0, 1700).ToArray()));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 1700));

            Arrive(stream, 1700, 300);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
        }

        [Test]
        public void WhenSequenceNumbersWrap_TheHeldBytesStillFollow()
        {
            const uint Wrapping = uint.MaxValue - 1500;
            _target.TCB.RcvNxt = Wrapping;
            byte[] stream = Stream(5000);

            // The first range ends before the wrap, the second lies across
            // it, the third after it.
            Arrive(stream, 4000, 1000, Wrapping);
            Arrive(stream, 1000, 1000, Wrapping);
            Arrive(stream, 500, 300, Wrapping);
            Arrive(stream, 2500, 1000, Wrapping);
            Arrive(stream, 2000, 500, Wrapping);
            Arrive(stream, 800, 200, Wrapping);
            Arrive(stream, 3500, 500, Wrapping);

            Arrive(stream, 0, 500, Wrapping);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(unchecked(Wrapping + 5000)));
        }

        [Test]
        public void WhenAFinArrivesPastAGap_ItIsTakenOnceTheGapFills()
        {
            byte[] stream = Stream(1500);
            Arrive(stream, 1000, 500, fin: true);

            Assert.That(_target.Status, Is.EqualTo(Status.ESTABLISHED));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First));

            Arrive(stream, 0, 1000);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSE_WAIT));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 1501));
            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
        }

        [Test]
        public void WhenAFinWithoutBytesArrivesPastAGap_ItIsTakenOnceTheGapFills()
        {
            byte[] stream = Stream(1000);
            Arrive(stream, 1000, 0, fin: true);

            Assert.That(_target.Status, Is.EqualTo(Status.ESTABLISHED));

            Arrive(stream, 0, 400);

            Assert.That(_target.Status, Is.EqualTo(Status.ESTABLISHED));

            Arrive(stream, 400, 600);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSE_WAIT));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 1001));
            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream));
        }

        [Test]
        public void WhenTheFinArrivesInOrder_BytesHeldPastItAreDropped()
        {
            byte[] stream = Stream(3000);
            Arrive(stream, 2000, 1000);

            Arrive(stream, 0, 1000, fin: true);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSE_WAIT));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 1001));
            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(0, 1000).ToArray()));

            _target.AdvanceDataOffset(1000);
            Assert.That(ReceiveBuffer(_target).Length, Is.Zero);
        }

        [Test]
        public void WhenBytesArrivePastAHeldFin_TheyAreNotHeld()
        {
            byte[] stream = Stream(3000);
            Arrive(stream, 1000, 500, fin: true);
            Arrive(stream, 2000, 1000);

            Arrive(stream, 0, 1000);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSE_WAIT));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 1501));
            Assert.That(_target.Data.ToArray(), Is.EqualTo(stream.AsSpan(0, 1500).ToArray()));
        }

        [Test]
        public void OnceThisEndClosed_SegmentsPastAGapAreSkippedWithTheOneThatFillsIt()
        {
            byte[] stream = Stream(2500);
            _target.Status = Status.FIN_WAIT1;
            _target.ProcessFinWait1(Segment(stream, 1000, 1000, First, false));
            _target.ProcessFinWait1(Segment(stream, 2000, 500, First, true));

            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First));
            Assert.That(_target.Status, Is.EqualTo(Status.FIN_WAIT1));

            _target.ProcessFinWait1(Segment(stream, 0, 1000, First, false));

            // Our FIN is not acknowledged: the peer's, held past the gap,
            // crosses it.
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(First + 2501));
            Assert.That(_target.Status, Is.EqualTo(Status.CLOSING));
            Assert.That(_target.Data.Length, Is.Zero);
        }

        // Segments of any length anywhere in the window, repeated,
        // overlapping, some before RcvNxt, with reads between them: what is
        // read is the stream, byte for byte, and segments that fill a gap
        // bring the bytes held behind it.
        [Test]
        public void WhenSegmentsArriveInAnyOrder_TheStreamIsReadInOrder([Range(1, 24)] int seed)
        {
            Random random = new(seed);
            byte[] stream = Stream(150_000);
            int received = 0;
            int read = 0;
            int broughtHeld = 0;

            for (int step = 0; step < 400_000 && read < stream.Length; step++)
            {
                int unread = _target.Data.Length;
                Assert.That(unread, Is.EqualTo(received - read));

                // The widest window the connection may have announced.
                int room = TcpConnection.TcpWindowSize - unread;
                int action = random.Next(10);
                if (unread > 0 && (action < 2 || room == 0 || received == stream.Length))
                {
                    int count = random.Next(1, unread + 1);
                    Assert.That(_target.Data.Slice(0, count).SequenceEqual(stream.AsSpan(read, count)), Is.True,
                        "The bytes read from " + read + " on should be the stream's");
                    _target.AdvanceDataOffset(count);
                    read += count;
                }
                else if (room > 0 && received < stream.Length)
                {
                    int limit = Math.Min(stream.Length, received + room);
                    int start = action < 4 ? received : Math.Max(0, received + random.Next(-2000, room));
                    if (start < limit)
                    {
                        int length = random.Next(1, Math.Min(SegmentSize, limit - start) + 1);
                        Arrive(stream, start, length);
                        int before = received;
                        received = (int)(_target.TCB.RcvNxt - First);
                        broughtHeld += start == before && received > before + length ? 1 : 0;
                        Assert.That(ReceiveBuffer(_target).Length, Is.LessThanOrEqualTo(TcpConnection.TcpWindowSize));
                    }
                }
            }

            Assert.That(read, Is.EqualTo(stream.Length));
            Assert.That(broughtHeld, Is.GreaterThan(0));
            Assert.That(ReceiveBuffer(_target).Length, Is.Zero);
        }
    }

    [TestFixture]
    public class GetDynamicPort : TcpConnectionTest
    {
        private const int First = TcpConnection.DynamicPortStart;
        private const int Last = 65534;

        private readonly List<TcpConnection> _taken = [];

        [TearDown]
        public void GiveBack()
        {
            foreach (TcpConnection connection in _taken)
            {
                TcpConnection.RemoveConnection(connection);
            }

            _taken.Clear();
        }

        [Test]
        public void WhenOnePortIsLeft_ReturnsIt_ThenZeroOnceTaken()
        {
            const int Left = 50123;
            for (int port = First; port <= Last; port++)
            {
                if (port != Left)
                {
                    Take(port);
                }
            }

            Assert.That(TcpConnection.GetDynamicPort(), Is.EqualTo(Left));

            Take(Left);

            Assert.That(TcpConnection.GetDynamicPort(), Is.Zero);
        }

        private void Take(int port)
        {
            _taken.Add(TcpConnection.CreateConnection((ushort)port, 80, new Address4(1, 2, 3, 4), new Address4(5, 6, 7, 8)));
        }
    }

    [TestFixture]
    public class TryOpenActive : TcpConnectionTest
    {
        private const ushort LocalPort = 6150;
        private const ushort RemotePort = 80;

        private static readonly Address4 s_local = new(10, 0, 0, 1);
        private static readonly Address4 s_remote = new(10, 0, 0, 2);

        private readonly List<TcpConnection> _opened = [];

        [TearDown]
        public void Remove()
        {
            foreach (TcpConnection connection in _opened)
            {
                TcpConnection.RemoveConnection(connection);
            }

            _opened.Clear();
        }

        [TestCase("SYN_SENT")]
        [TestCase("SYN_RECEIVED")]
        [TestCase("ESTABLISHED")]
        [TestCase("FIN_WAIT1")]
        [TestCase("CLOSE_WAIT")]
        [TestCase("CLOSING")]
        [TestCase("LAST_ACK")]
        public void WhenAConnectionIsOpenBetweenTheEnds_ReturnsNull(string status)
        {
            TcpConnection held = Hold(status);

            Assert.That(Open(LocalPort, RemotePort), Is.Null);
            Assert.That(Find(), Is.SameAs(held));
        }

        [TestCase("FIN_WAIT2")]
        [TestCase("TIME_WAIT")]
        public void WhenThisEndClosedTheOneBetweenTheEnds_TakesItsPlace_PastItsNumbers(string status)
        {
            TcpConnection held = Hold(status);
            held.TCB.SndNxt += 3000;

            TcpConnection? opened = Open(LocalPort, RemotePort);

            Assert.That(opened, Is.Not.Null);
            Assert.That(Find(), Is.SameAs(opened));
            Assert.That(held.Status, Is.EqualTo(Status.CLOSED));
            Assert.That((int)(opened!.TCB.ISS - held.TCB.SndNxt), Is.GreaterThan(128 * 1024));
            Assert.That(TcpConnection.RemoveConnection(held), Is.False);
        }

        [Test]
        public void WhenTheOneBetweenTheEndsEnded_OpensBesideIt()
        {
            TcpConnection held = Hold("CLOSED");

            TcpConnection? opened = Open(LocalPort, RemotePort);

            Assert.That(opened, Is.Not.Null);
            Assert.That(Find(), Is.SameAs(opened));
            Assert.That(TcpConnection.RemoveConnection(held), Is.True);
        }

        [Test]
        public void WhenThePortListens_OrIsConnectedToAnotherPeer_Opens()
        {
            _opened.Add(TcpConnection.TryOpenListener(Address4.Zero, LocalPort, 1)!);

            TcpConnection? first = Open(LocalPort, RemotePort);
            TcpConnection? second = Open(LocalPort, RemotePort + 1);

            Assert.That(first?.LocalEndPoint.Port, Is.EqualTo(LocalPort));
            Assert.That(second?.LocalEndPoint.Port, Is.EqualTo(LocalPort));
        }

        [Test]
        public void WhenThePortIsZero_OpensFromAFreeOne()
        {
            TcpConnection? first = Open(0, RemotePort);
            TcpConnection? second = Open(0, RemotePort);

            Assert.That(first?.LocalEndPoint.Port, Is.GreaterThanOrEqualTo(TcpConnection.DynamicPortStart));
            Assert.That(second?.LocalEndPoint.Port, Is.GreaterThanOrEqualTo(TcpConnection.DynamicPortStart));
            Assert.That(second?.LocalEndPoint.Port, Is.Not.EqualTo(first?.LocalEndPoint.Port));
        }

        [Test]
        public void WhenTheKernelRestarts_DoesNotStartAtTheSameNumber()
        {
            SequenceDrawn(null) = false;
            uint first = Open(LocalPort, RemotePort)!.TCB.ISS;
            SequenceDrawn(null) = false;
            uint second = Open(LocalPort, RemotePort + 1)!.TCB.ISS;

            // The counter alone would give the next number.
            Assert.That(second, Is.Not.EqualTo(first + 1));
        }

        [Test]
        public void WhenAListenerOpensFirst_TheNumbersAreDrawnToo()
        {
            SequenceDrawn(null) = false;

            _opened.Add(TcpConnection.TryOpenListener(Address4.Zero, LocalPort, 1)!);

            Assert.That(SequenceDrawn(null), Is.True);
        }

        [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "s_sequenceDrawn")]
        private static extern ref bool SequenceDrawn(TcpConnection? type);

        private static TcpConnection? Find()
        {
            return TcpConnection.GetConnection(LocalPort, RemotePort, s_local, s_remote);
        }

        private TcpConnection? Open(ushort localPort, ushort remotePort)
        {
            TcpConnection? connection = TcpConnection.TryOpenActive(localPort, remotePort, s_local, s_remote);
            if (connection is not null)
            {
                _opened.Add(connection);
            }

            return connection;
        }

        private TcpConnection Hold(string status)
        {
            TcpConnection connection = Open(LocalPort, RemotePort)!;
            connection.Status = Enum.Parse<Status>(status);
            return connection;
        }
    }

    [TestFixture]
    public class AdvanceDataOffset : TcpConnectionTest
    {
        [Test]
        public void WhenAdvancingByZero_NoChangesAreMade()
        {
            _target.AppendToData([0, 1]);

            _target.AdvanceDataOffset(0);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([0, 1]));
        }

        [Test]
        public void WhenAdvancingByOneAndLengthIsTwo_OnlyLastElementRemains()
        {
            _target.AppendToData([0, 1]);

            _target.AdvanceDataOffset(1);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([1]));
        }
        [Test]
        public void WhenAdvancingByTwoAndLengthIsTwo_DataLengthIsZero()
        {
            _target.AppendToData([0, 1]);

            _target.AdvanceDataOffset(2);

            Assert.That(_target.Data.Length, Is.Zero);
        }

        [Test]
        public void WhenAllDataWasRead_TheBufferIsGivenBack()
        {
            _target.AppendToData([0, 1]);

            _target.AdvanceDataOffset(2);

            Assert.That(ReceiveBuffer(_target).Length, Is.Zero);
        }
    }
}
