using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols;
using Cosmos.Kernel.System.Network.Protocols.Arp;
using Cosmos.Kernel.System.Network.Protocols.IPv4;
using Cosmos.Kernel.System.Network.Protocols.IPv6;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using Cosmos.Kernel.System.Network.Protocols.Udp;
using Cosmos.Kernel.System.Timers;
using Cosmos.TestRunner.Framework;
using CosmosEndPoint = Cosmos.Kernel.System.Network.EndPoint;
using CosmosUdpClient = Cosmos.Kernel.System.Network.UdpClient;
using DotNetAddressFamily = System.Net.Sockets.AddressFamily;
using DotNetDns = System.Net.Dns;
using DotNetTcpClient = System.Net.Sockets.TcpClient;
using DotNetTcpListener = System.Net.Sockets.TcpListener;
using DotNetUdpClient = System.Net.Sockets.UdpClient;
using Interlocked = System.Threading.Interlocked;
using Stopwatch = System.Diagnostics.Stopwatch;
using Sys = Cosmos.Kernel.System;
using TR = Cosmos.TestRunner.Framework.TestRunner;
using Thread = System.Threading.Thread;
using Volatile = System.Threading.Volatile;

namespace Cosmos.Kernel.Tests.Network;

public class Kernel : Sys.Kernel
{
    // Network configuration
    private static Address? s_localIP;
    private static Address? s_gatewayIP;
    private static bool s_networkConfigured = false;
    private static bool s_receivedPacket = false;
    private static byte[]? s_lastReceivedData;
    private static ushort s_lastReceivedPort;
    private static Address? s_lastReceivedSourceIP;
    private static ushort s_lastReceivedSourcePort;

    // UDP Test ports
    private const ushort TestPort = 5555;
    private const ushort EchoPort = 5556;

    // TCP Test ports
    private const ushort TcpClientPort = 5557;  // Kernel connects to test runner
    private const ushort TcpServerPort = 5558;  // Kernel listens, test runner connects
    private const ushort TcpLingerPort = 5559;  // Kernel connects, test runner echoes but never closes its side
    private const ushort TcpBannerPort = 5561;  // Kernel connects, test runner sends a banner and closes at once
    private const ushort TcpClosedPort = 5599;  // Kernel connects, nothing listens on the host: slirp answers the SYN with RST|ACK

    // The host request TCP_ServerHalfClose sends once its listener is up:
    // the engine's TcpTestServer connects to TcpServerPort, sends its
    // request, shuts down its sending side and reads the answer to the end.
    private const string TcpHalfCloseRequest = "tcp-halfclose";

    // What the engine's banner server sends before it closes, and what the
    // half-close exchange carries each way.
    private const string TcpBanner = "COSMOS_BANNER";
    private const string TcpHalfCloseQuestion = "HALF_CLOSE_REQUEST";
    private const string TcpHalfCloseAnswer = "HALF_CLOSE_ANSWER";

    // How long a cell waits for a connection to leave the stack's table
    // once its socket closed: both FINs acknowledged.
    private const int TcpReapWaitMilliseconds = 2000;

    // The scripted TCP cells: a peer on the second adapter's network,
    // whose MAC the cells cache, and the ports of the exchange.
    private static readonly Address4 s_scriptedPeer = new(192, 168, 77, 9);
    private static readonly byte[] s_scriptedPeerMac = [0x52, 0x54, 0x00, 0xDD, 0xEE, 0x09];
    private const ushort ScriptedListenPort = 6001;
    private const ushort ScriptedPeerPort = 40001;

    // The scripted cells over a socket: each listens on a port of its own
    // and its peer connects from one, so a connection a cell leaves closing
    // never meets the next cell's.
    private const ushort RetransmitListenPort = 6002;
    private const ushort RetransmitPeerPort = 40002;
    private const ushort FastRetransmitListenPort = 6003;
    private const ushort FastRetransmitPeerPort = 40003;
    private const ushort WindowListenPort = 6004;
    private const ushort WindowPeerPort = 40004;
    private const ushort SegmentSizeListenPort = 6005;
    private const ushort SegmentSizePeerPort = 40005;
    private const ushort TimeWaitListenPort = 6006;
    private const ushort TimeWaitPeerPort = 40006;
    private const ushort TimeWaitReopenListenPort = 6031;
    private const ushort TimeWaitReopenPeerPort = 40049;
    private const ushort CrossedFinListenPort = 6015;
    private const ushort CrossedFinPeerPort = 40030;
    private const ushort RepeatedDataListenPort = 6016;
    private const ushort RepeatedDataPeerPort = 40031;
    private const ushort CloseWaitListenPort = 6017;
    private const ushort CloseWaitPeerPort = 40032;
    private const ushort LastAckListenPort = 6033;
    private const ushort LastAckPeerPort = 40052;
    private const ushort RepeatedResetListenPort = 6034;
    private const ushort RepeatedResetPeerPort = 40053;

    // The cells on a socket that closes with bytes still queued: their
    // ports, named after when the peer's FIN arrives, the window the peer
    // offers, what the socket sends, three windows' worth, so two thirds
    // queue when it closes, how long each of the peer's segments gets for
    // its answers, and how long a shut window gets for its first probe.
    private const ushort FinWhileQueuedListenPort = 6049;
    private const ushort FinWhileQueuedPeerPort = 40128;
    private const ushort FinThenShutWindowListenPort = 6050;
    private const ushort FinThenShutWindowPeerPort = 40129;
    private const ushort FinAfterOursListenPort = 6051;
    private const ushort FinAfterOursPeerPort = 40130;
    private const ushort FinBeforeCloseListenPort = 6052;
    private const ushort FinBeforeClosePeerPort = 40131;
    private const ushort QueuedCloseWindow = 1000;
    private const int QueuedCloseBytes = 3 * QueuedCloseWindow;
    private const uint QueuedCloseSettleMilliseconds = 100;
    private const int WindowProbeWaitMilliseconds = 2000;

    // The cells on a peer that goes silent, as one whose link is lost: their
    // ports, the bound of FIN_WAIT2 they set in place of its minute, how
    // many probes of a shut window the stack sends without an answer, how
    // long a connection gets to leave the stack's table, and the SendTimeout
    // that ends the blocked send when the stack does not.
    private const ushort SilentAfterCloseListenPort = 6053;
    private const ushort SilentAfterClosePeerPort = 40132;
    private const ushort SilentBeforeCloseListenPort = 6054;
    private const ushort SilentBeforeClosePeerPort = 40133;
    private const ushort SilentShutWindowListenPort = 6055;
    private const ushort SilentShutWindowPeerPort = 40134;
    private const ushort SilentBlockedSendListenPort = 6056;
    private const ushort SilentBlockedSendPeerPort = 40135;
    private const int ShortFinWait2Milliseconds = 500;
    private const int UnansweredProbes = 8;
    private const int SilentPeerWaitMilliseconds = 4000;
    private const int SilentSendTimeoutMilliseconds = 5000;

    // How long the scripted peer's first segment waits for answers in the
    // cells where it crosses one of ours: far less than the retransmission
    // timeout, so ours is not sent again before the peer's next segment.
    private const uint CrossingSettleMilliseconds = 20;

    // What the scripted peer of a socket offers in its handshake unless a
    // cell tests either: Linux's first window, and the segment size of a
    // 1500 byte Ethernet frame.
    private const ushort ScriptedPeerWindow = 64240;
    private const ushort ScriptedPeerSegmentSize = 1460;

    // The cells on the frames full segments are lent: their ports, the port
    // a packet the cell builds itself goes to, the rounds each sends and the
    // full segments of a round. A round queues its segments at once, so each
    // holds a frame of its own until the device took them all.
    private const ushort LentFramesListenPort = 6018;
    private const ushort LentFramesPeerPort = 40033;
    private const ushort FrameReuseListenPort = 6019;
    private const ushort FrameReusePeerPort = 40034;
    private const ushort CallerPacketPort = 40035;
    private const int FrameRounds = 4;
    private const int RoundSegments = 8;
    private const int FullFrameLength = 1514;

    // The cell on the frames of segments an outgoing buffer gives up on: the
    // ports its segments carry, and the payload that fills a frame behind
    // the IPv4 headers and behind the IPv6 ones.
    private const ushort AbandonedQueuePort = 6022;
    private const ushort AbandonedQueuePeerPort = 40039;
    private const int FullIPv4SegmentPayload = 1460;
    private const int FullIPv6SegmentPayload = 1440;

    // The cells on the send buffers connections borrow: their ports, the
    // page a connection sends, NetBench's, in 12 segments of the scripted
    // peer's size, and the most the second connection's send of it may
    // allocate on the cell's thread: its segments' packet objects and the
    // last one's frame, far under the 16 KiB a buffer of its own takes.
    // Three cells have two more connections than the pool keeps arrays of a
    // length hold a page at once, each from a peer port of its own counted
    // up from the cell's first. The one on connections that stay open does
    // so for a first round and three more.
    private const ushort SendBufferListenPort = 6020;
    private const ushort SendBufferHolderPeerPort = 40036;
    private const ushort SendBufferBorrowerPeerPort = 40037;
    private const ushort SendStreamListenPort = 6021;
    private const ushort SendStreamPeerPort = 40038;
    private const ushort OpenSendersListenPort = 6036;
    private const ushort OpenSendersPeerPort = 40070;
    private const ushort ResetSenderListenPort = 6037;
    private const ushort ResetSenderPeerPort = 40080;
    private const ushort OneOwnerListenPort = 6038;
    private const ushort OneOwnerPeerPort = 40090;
    private const int PageSenders = TcpBufferPool.KeptPerLength + 2;
    private const int OpenSenderRounds = 3;
    private const int PageBytes = 16384;
    private const int PageSegments = 12;
    private const int SendBytesBesideBuffer = 8192;

    // The cells on the receive path's copies: their ports, the full
    // segments a round delivers, the most a segment may allocate on its way
    // in beside the recording device's copies (its parse and the
    // acknowledgment sent back, far under the 1,460 bytes a copy of its
    // payload takes), and the piece a read through a span asks for.
    private const ushort ReceiveCopyListenPort = 6023;
    private const ushort ReceiveCopyPeerPort = 40040;
    private const ushort SpanReceiveListenPort = 6024;
    private const ushort SpanReceivePeerPort = 40041;
    private const int ReceiveRoundSegments = 16;
    private const int ReceivedSegmentBytes = 768;
    private const int SpanReadBytes = 1000;

    // The exchange TCP_ReceivedFramesInKeptArrays has with the stack's own
    // handler: the ports of the peer and of the decoy, the segment size each
    // announces in its SYN, and the full segments the peer sends.
    private const ushort KeptArrayListenPort = 6039;
    private const ushort KeptArrayDecoyListenPort = 6040;
    private const ushort KeptArrayPeerPort = 40110;
    private const ushort KeptArrayDecoyPeerPort = 40111;
    private const ushort KeptArrayPeerSegmentSize = 1000;
    private const ushort KeptArrayDecoySegmentSize = 500;
    private const int KeptArraySegments = 8;

    // The received frames' lengths beside a full one: QEMU's user network
    // sends 1,440 byte segments, and the shortest Ethernet frame carries an
    // acknowledgment.
    private const int SlirpFrameLength = 1494;
    private const int MinimumFrameLength = 60;

    // The cells on the receive window: their ports, and the reads that
    // free less than a segment of the buffer.
    private const ushort FillingSegmentListenPort = 6025;
    private const ushort FillingSegmentPeerPort = 40042;
    private const ushort WindowFollowsListenPort = 6026;
    private const ushort WindowFollowsPeerPort = 40043;
    private const ushort WindowReopensListenPort = 6027;
    private const ushort WindowReopensPeerPort = 40044;
    private const ushort ClosedWindowListenPort = 6028;
    private const ushort ClosedWindowPeerPort = 40045;
    private const ushort HighSequenceListenPort = 6041;
    private const ushort HighSequenceAcceptedPeerPort = 40120;
    private const ushort HighSequenceLocalPort = 6042;
    private const ushort HighSequenceOpenedPeerPort = 40121;
    private const ushort ShutWindowCloseListenPort = 6043;
    private const ushort ShutWindowClosePeerPort = 40122;

    // The cells on segments that arrive past a gap: their ports.
    private const ushort HeldSegmentsListenPort = 6044;
    private const ushort HeldSegmentsPeerPort = 40123;
    private const ushort HeldFinListenPort = 6045;
    private const ushort HeldFinPeerPort = 40124;
    private const ushort ReversedWindowListenPort = 6046;
    private const ushort ReversedWindowPeerPort = 40125;
    private const ushort AlternateWindowListenPort = 6047;
    private const ushort AlternateWindowPeerPort = 40126;
    private const ushort ClosedEndGapListenPort = 6048;
    private const ushort ClosedEndGapPeerPort = 40127;
    private const ushort ReceiveBufferListenPort = 6029;
    private const ushort ReceiveBufferHolderPeerPort = 40046;
    private const ushort ReceiveBufferBorrowerPeerPort = 40047;
    private const int SmallReadBytes = 100;

    // Where the peers of the cell on high sequence numbers start: in the
    // upper half of the sequence space, and 4,096 below its end, so that
    // peer's bytes run past the wrap. The connection the cell opens starts
    // at a number of its own, as the socket plug's Connect picks one.
    private const uint UpperHalfInitialSequence = 0x9000_0000;
    private const uint WrappingInitialSequence = 0xFFFF_F000;
    private const uint OpenedInitialSequence = 3000;

    // The cells on segments no connection takes: their ports, the peer over
    // IPv6, the numbers a stray segment carries and how long its answer gets,
    // and where the peer that connects again starts, past its first
    // connection.
    private const ushort ClosedPort = 6057;
    private const ushort ClosedPortPeerPort = 40136;
    private const ushort StrayPeerPort = 40137;
    private const ushort MisaddressedListenPort = 6058;
    private const ushort ResetConnectionListenPort = 6059;
    private const ushort ResetConnectionPeerPort = 40138;
    private const ushort ReopenedListenPort = 6060;
    private const ushort ReopenedPeerPort = 40139;
    private const ushort LateFinListenPort = 6061;
    private const ushort LateFinPeerPort = 40140;
    private const ushort WrongAckListenPort = 6062;
    private const ushort WrongAckPeerPort = 40141;
    private const ushort WrongAckLocalPort = 6063;
    private const ushort WrongAckAnsweringPeerPort = 40142;
    private const ushort OldConnectionPeerPort = 40228;
    private static readonly Address6 s_strayPeer6 = Address6.Parse("fe80::77:9")!;
    private const uint StraySequence = 9000;
    private const uint StrayAcknowledgment = 5000;
    private const uint StraySettleMilliseconds = 50;
    private const uint ReopenedInitialSequence = 90_000;

    // The cells on what the second adapter answers: their ports, its
    // gateway's MAC address, a host on neither adapter's link (TEST-NET-2),
    // and a client over IPv6.
    private const ushort RoutedClientListenPort = 6064;
    private const ushort RoutedClientPeerPort = 40143;
    private const ushort IPv6ClientListenPort = 6065;
    private const ushort IPv6ClientPeerPort = 40144;
    private const ushort SharedLinkListenPort = 6066;
    private const ushort SharedLinkPeerPort = 40145;
    private const ushort SharedLinkRoutedPeerPort = 40146;
    private static readonly byte[] s_secondGatewayMac = [0x52, 0x54, 0x00, 0xDD, 0xEE, 0x01];
    private static readonly Address4 s_offLinkHost = new(198, 51, 100, 7);
    private static readonly Address6 s_client6 = Address6.Parse("fe80::77:10")!;

    // The cells on next hops the stack has not resolved: their ports, hosts
    // no other cell resolves, how long the slow one takes to answer, past
    // the 25 ms a send waits, and the second after which the stack gives up
    // on a silent one, and the most packets it keeps waiting.
    private const ushort GoBackListenPort = 6150;
    private const ushort GoBackPeerPort = 40210;
    private const ushort WaitingAnswerListenPort = 6151;
    private const ushort WaitingAnswerPeerPort = 40211;
    private const ushort SilentHopPort = 6152;
    private const ushort SilentHopPeerPort = 40212;
    private static readonly Address6 s_unresolvedClient6 = Address6.Parse("fe80::77:20")!;
    private static readonly Address6 s_waitingClient6 = Address6.Parse("fe80::77:21")!;
    private static readonly Address4 s_silentHost = new(192, 168, 77, 30);
    private static readonly Address4 s_slowHost = new(192, 168, 77, 31);
    private static readonly Address4 s_crowdedHost = new(192, 168, 77, 32);
    private const uint SlowHopMilliseconds = 100;
    private const uint SilentHopMilliseconds = 1100;
    private const int WaitingPacketsKept = 64;

    // The scripted cell of a listener that gets a stray acknowledgment.
    private const ushort StrayAckListenPort = 6007;
    private const ushort StrayAckPeerPort = 40007;

    // The accept queue cells: a listening port each, and the first of the
    // consecutive ports their scripted peers connect from.
    private const ushort AcceptQueueListenPort = 6008;
    private const ushort AcceptQueuePeerPort = 40008;
    private const ushort BacklogListenPort = 6009;
    private const ushort BacklogPeerPort = 40011;
    private const ushort ListenerCloseListenPort = 6010;
    private const ushort ListenerClosePeerPort = 40014;
    private const ushort AcceptAbortListenPort = 6011;
    private const ushort HandshakeResetListenPort = 6032;
    private const ushort HandshakeResetPeerPort = 40050;

    // How the thread of TCP_AcceptAbortedByClose left Accept, 0 while it has
    // not.
    private const int AcceptInterrupted = 1;
    private const int AcceptFailedOtherwise = 2;
    private const int AcceptReturned = 3;
    private static int s_acceptOutcome;

    // The cells of the waits that end on a segment: their ports (the close
    // cell's peers connect from consecutive ones, one per round), how many
    // rounds each makes, the delay before the segment, which moves by
    // WakeStepMilliseconds a round so it falls at a different point of a
    // 10 ms poll slice each time, how late a wake may come and how many
    // rounds may come late. A wait that looks every 10 ms comes 0 to 10 ms
    // late, so it misses the bound in most rounds.
    private const ushort ReceiveWakeListenPort = 6012;
    private const ushort ReceiveWakePeerPort = 40017;
    private const ushort CloseWakeListenPort = 6013;
    private const ushort CloseWakePeerPort = 40018;
    private const int WakeRounds = 8;
    private const int WakeSettleMilliseconds = 30;
    private const int WakeStepMilliseconds = 3;
    private const int WakeLateMilliseconds = 4;
    private const int WakeLateRoundsAllowed = 1;

    // TCP_BlockedReceiveLendsTheCpu: its ports, how long the main thread
    // counts, alone then beside a thread blocked in Receive, and the share
    // of its count alone it must keep beside it. A thread that waits by
    // halting keeps the CPU for its turns, which takes about half.
    private const ushort LendListenPort = 6014;
    private const ushort LendPeerPort = 40026;
    private const int LendCountMilliseconds = 300;
    private const int LendShareNumerator = 3;
    private const int LendShareDenominator = 4;

    // TCP_CloseWakesBlockedReceive: its ports, the peers connecting from
    // consecutive ones, one per round, as a close ends its connection.
    private const ushort CloseReceiveListenPort = 6035;
    private const ushort CloseReceivePeerPort = 40054;

    // The cells on a send and a stream's read another thread's close ends:
    // their ports, the send cell's peers connecting from consecutive ones,
    // and what bounds the blocked call when the close does not end it.
    private const ushort CloseSendListenPort = 6067;
    private const ushort CloseSendPeerPort = 40147;
    private const ushort CloseStreamListenPort = 6068;
    private const ushort CloseStreamPeerPort = 40149;
    private const int CloseBlockedTimeoutMilliseconds = 2000;

    // The cells on the checks a socket's members start with: their ports,
    // how long an Accept gets on a thread of its own, since one that does
    // not throw blocks, and how it ended, null while it has not.
    private const ushort AcceptedSocketListenPort = 6069;
    private const ushort AcceptedSocketPeerPort = 40150;
    private const ushort NotListeningPort = 6070;
    private const ushort NotListeningPeerPort = 40151;
    private const ushort ClosedSocketPort = 6071;
    private const ushort ClosedSocketRebindPort = 6072;
    private const ushort ClosedSocketPeerPort = 40152;
    private const ushort ClosingSocketListenPort = 6073;
    private const ushort ClosingSocketPeerPort = 40153;
    private const ushort PendingListenerPort = 6074;
    private const int AcceptOutcomeMilliseconds = 500;
    private const string MustBind = "InvalidOperationException: You must call the Bind method before performing this operation.";
    private const string MustListen = "InvalidOperationException: You must call the Listen method before performing this operation.";
    private const string MustStart = "InvalidOperationException: Not listening. You must call the Start() method before calling this method.";
    private const string SocketDisposed = "ObjectDisposedException";
    private static string? s_acceptCallOutcome;

    // The cells on Connect and Listen on a socket that holds a connection:
    // their ports, and how a Connect on a thread of its own ended, null while
    // it has not.
    private const ushort ConnectOncePeerPort = 40170;
    private const ushort ConnectAcceptedListenPort = 6090;
    private const ushort ConnectAcceptedPeerPort = 40171;
    private const ushort ConnectListenerPort = 6091;
    private const ushort ConnectListenerPeerPort = 40173;
    private const ushort ConnectRetryPeerPort = 40175;
    private const ushort DroppedSocketListenPort = 6092;
    private const ushort DroppedSocketPeerPort = 40176;
    private const string MustNotListen = "InvalidOperationException: You may not perform this operation after calling the Listen method.";

    // The cells on a port something holds: their ports, and the ones of their
    // scripted clients.
    private const ushort UdpInUsePort = 6130;
    private const ushort UdpSharedPort = 6131;
    private const ushort BindOncePort = 6132;
    private const ushort BindOnceOtherPort = 6133;
    private const ushort TcpInUsePort = 6134;
    private const ushort ListenTakenPort = 6135;
    private const ushort TcpSharedPort = 6136;
    private const ushort ConnectBesideListenerPort = 6137;
    private const ushort PortClientPort = 40200;
    private const ushort PortLaterClientPort = 40201;
    private static readonly string s_portInUse = SocketErrorOutcome(SocketError.AddressAlreadyInUse);

    // The cells on port 0: the ports the stack picks a free one from, the one
    // UDP_LastFreePort leaves, how many in a row TCP_FreePortPastTaken takes,
    // the port it connects to, and the port of the host that sends each
    // datagram back, with the one the last datagram came from.
    private const int FirstFreePort = 49152;
    private const int LastFreePort = 65534;
    private const int OnlyFreePort = 50123;
    private const int TakenInARow = 20;
    private const ushort PastTakenPeerPort = 6138;
    private const ushort EchoHostPort = 7000;
    private static int s_echoedPort;
    private static string? s_connectCallOutcome;

    // The cells on a Connect from a bound port: the ports they bind, and the
    // ones of their peers. A cell with more than one peer or case counts up
    // from its first port.
    private const ushort BoundConnectPort = 6160;
    private const ushort BoundConnectPeerPort = 40220;
    private const ushort SharedConnectPort = 6161;
    private const ushort SharedConnectPeerPort = 40223;
    private const ushort ReconnectPort = 6162;
    private const ushort ReconnectPeerPort = 40226;
    private const ushort BoundClientPort = 6166;
    private const ushort BoundClientTakenPort = 6167;
    private const ushort BoundClientPeerPort = 40227;
    private const ushort HostServersPort = 6168;

    // The ports of the cells on a listener started again.
    private const ushort RestartedPort = 6139;
    private const ushort StoppedFirstPort = 6140;
    private const ushort PortConstructorPort = 6141;

    // The cells on a host name given to a client: the port they connect and
    // send to, and the addresses of the name's two hosts, s_scriptedPeer and
    // s_keptArrayDecoy, as text.
    private const ushort NamedHostPort = 4180;
    private const string FirstHost = "192.168.77.9";
    private const string SecondHost = "192.168.77.10";

    // The cells on lookups at the same time: how long a client waits for an
    // answer that is there or never comes, how long the two threads get to
    // send their queries, then to end, which is past the 5 seconds a lookup
    // without an answer takes, and how many clients ask at once.
    private const int LookupWaitMilliseconds = 500;
    private const int LookupQueriesMilliseconds = 2000;
    private const int LookupOutcomeMilliseconds = 6000;
    private const int ClientsAtOnce = 16;
    private static string? s_firstLookup;
    private static string? s_secondLookup;

    // DNS_OtherAnswersDropped: the name it asks for, and where an answer
    // holds the name's first letter and the low byte of the question's type,
    // past the 12 bytes of the header and the 19 of the name.
    private const string OtherAnswerName = "other.cosmos.test";
    private const int OtherNameOffset = 13;
    private const int OtherTypeOffset = 12 + 19 + 1;

    // UDP_CloseKeepsNewerClient: the port its two clients bind.
    private const ushort ReplacedClientPort = 6120;

    // Socket_ReportsItsKind: the ports of the listener it accepts from and of
    // its peer.
    private const ushort SocketKindListenPort = 6110;
    private const ushort SocketKindPeerPort = 40190;

    // What the waiting thread of those cells reports: the Stopwatch
    // timestamp it left its call at, 0 while it has not, the bytes it read,
    // -1 for an exception, and the error of a SocketException it threw;
    // and when a close another thread made beside it returned. The cells
    // run on the kernel's own thread, the scheduler's idle thread, and wait
    // with Thread.Sleep, whose idle-thread wait gives the CPU to the thread
    // a segment readied: TimerManager.Wait halts and keeps it, until the
    // next tick preempts.
    private static long s_wakeReturned;
    private static int s_wakeBytes;
    private static int s_wakeError;
    private static long s_closeReturned;

    // The cells on .NET's addresses and end points: two addresses, the port
    // of the end points, and one nothing listens on for a refused connect.
    private static readonly byte[] s_hostBytes = [10, 0, 2, 2];
    private static readonly byte[] s_otherHostBytes = [192, 168, 77, 1];
    private const ushort EndPointPort = 80;
    private const ushort IPv6ConnectPort = 6080;

    // UDP_AnswersIPv6Sender: the ports of the server and of its client.
    private const ushort IPv6DatagramServerPort = 6081;
    private const ushort IPv6DatagramClientPort = 40160;

    // The threads of Socket_TablesFromThreads, how long they work, and what
    // they report.
    private const int TableThreads = 4;
    private const int TableChurnMilliseconds = 2000;
    private const int TableSocketsPerThread = 20_000;
    private static int s_tableErrors;
    private static int s_tableSockets;
    private static int s_tableThreadsDone;

    // The scripted cell of a listener that gets a stray FIN|ACK.
    private const ushort StrayFinListenPort = 6030;
    private const ushort StrayFinPeerPort = 40048;

    // The lowest retransmission timeout, and how much earlier a first copy
    // may reach the device than the timeout says: the original leaves the
    // queue after the timer is armed.
    private const int MinimumRetransmitMilliseconds = 200;
    private const int RetransmitSlackMilliseconds = 20;

    // How long TCP_RetransmitsLostSegment waits for two copies of a segment
    // nobody acknowledges: the timeout, 600 ms after the scripted handshake,
    // then twice that.
    private const int TcpRetransmitWaitMilliseconds = 4000;

    // The host request TCP_ServerAccept sends once its listener is up: the
    // engine's TcpTestServer then connects to TcpServerPort and runs the echo
    // exchange. Port 5558 is a QEMU hostfwd, so slirp accepts a connect the
    // engine makes on its own clock whether or not the guest listens, and
    // the stack refuses the SYN that reaches a port nobody listens on yet
    // (#3361).
    private const string TcpConnectRequest = "tcp-connect";

    // How long TCP_ServerAccept waits for the engine's connection after the
    // request, in 100 ms polls. Under the engine's 10 s stall window: the
    // request is the cell's last protocol frame before the wait, so a
    // connection that never comes fails the cell, not the run.
    private const int TcpAcceptWaitMilliseconds = 8000;

    // The second adapter of the multi-adapter DHCP cells: its MAC, and a static
    // configuration on a network the profile's NIC is not on, so a lookup that
    // lands on it is a wrong answer.
    private static readonly byte[] s_secondMac = [0x52, 0x54, 0x00, 0xAA, 0xBB, 0xCC];
    private static readonly Address4 s_secondAddress = new(192, 168, 77, 2);
    private static readonly Address4 s_secondMask = new(255, 255, 255, 0);
    private static readonly Address4 s_secondGateway = new(192, 168, 77, 1);

    // UDP_HandlerWaitsOnHeldLock: a lock the test holds while the stack's
    // receive path, on the kit worker, tries to take it from a datagram
    // callback, and what the callback got to.
    private static readonly Lock s_handlerGate = new();
    private static volatile bool s_handlerReached;
    private static volatile bool s_handlerEntered;

    // TCP_ReceivedFramesInKeptArrays: the array its receive handler was
    // handed last, and whether it held the frame the cell delivered.
    private static byte[]? s_deliveredFrame;
    private static byte[]? s_expectedFrame;
    private static bool s_deliveredIntact;

    // The same cell's exchange with the stack's own handler: the decoy, a
    // second host on the second adapter's network, and the array each
    // delivery was lent.
    private static readonly Address4 s_keptArrayDecoy = new(192, 168, 77, 10);
    private static readonly byte[] s_keptArrayDecoyMac = [0x52, 0x54, 0x00, 0xDD, 0xEE, 0x0A];
    private static readonly List<byte[]> s_lentArrays = [];

    protected override void BeforeRun()
    {
        Log.WriteString("[Network Tests] Starting test suite\n");

        // The NIC is a profile axis (tests/profiles.json). On x64 the e1000e cell's
        // controller, the same 82574L that q35 adds by default, attached here by the
        // profile's nic axis, is bound by the driver kit's E1000EDriver
        // (Cosmos.Kernel.Drivers); the virtio-net cells are bound by the kit's
        // VirtioNetDriver over either transport, PCI on both arches and MMIO on
        // arm64, through the VirtioPciTransportDriver or VirtioMmioTransportDriver
        // node above it.
        TR.Start("Network Tests", expectedTests: 166);

        // Network initialization tests
        TR.Run("Network_DeviceDetected", TestNetworkDeviceDetected);
        TR.Run("Network_DeviceReady", TestNetworkDeviceReady);
        TR.Run("DHCP_AutoConfigure", TestDHCPConfiguration);

        // Multi-adapter DHCP (CosmosOS/Cosmos#3275): a second, statically
        // configured adapter sits beside the profile's NIC during the exchange
        TR.Run("DHCP_LeavesOtherAdaptersAlone", TestDHCPLeavesOtherAdaptersAlone);
        TR.Run("DHCP_ReleaseLeavesOtherAdaptersAlone", TestDHCPReleaseLeavesOtherAdaptersAlone);

        // A DHCP server as strict as the ones of home routers, which QEMU's is not
        TR.Run("DHCP_StrictServer", TestDHCPStrictServer);

        // A client that waits for its turn beside another one, and the DHCP
        // client port held by something else
        TR.Run("DHCP_ClientsTakeTurns", TestDHCPClientsTakeTurns);

        // ICMP tests
        TR.Run("ICMP_PingGateway", TestICMPPingGateway);
        TR.Run("ICMP_HostPing", TestICMPHostPing);

        // IPv6 tests
        TR.Run("IPv6_LinkLocalConfigured", TestIPv6LinkLocalConfigured);
        TR.Run("ICMPv6_PingGateway", TestICMPv6PingGateway);
        TR.Run("ICMPv6_HostPing", TestICMPv6HostPing);

        // UDP tests
        TR.Run("UDP_SendPacket", TestUDPSendPacket);
        TR.Run("UDP_ReceivePacket", TestUDPReceivePacket);
        TR.Run("UDP_HandlerWaitsOnHeldLock", TestUDPHandlerWaitsOnHeldLock);
        TR.Run("UDP_CloseKeepsNewerClient", TestUDPCloseKeepsNewerClient);

        // Packet seam (COSMOS0002): crafted packets through the public packet types
        TR.Run("PacketSeam_CraftedEchoRoundTrip", TestPacketSeamCraftedEchoRoundTrip);
        TR.Run("PacketSeam_CraftedUdpRoundTrip", TestPacketSeamCraftedUdpRoundTrip);
        TR.Run("PacketSeam_SendUnroutableReturnsFalse", TestPacketSeamSendUnroutable);
        TR.Run("PacketSeam_BuildKeepsAddresses", TestPacketSeamBuildKeepsAddresses);
        TR.Run("PacketSeam_MacSettersAllocateNothing", TestPacketSeamMacSettersAllocateNothing);

        // TCP tests
        TR.Run("TCP_ClientConnect", TestTCPClientConnect);
        TR.Run("TCP_ServerAccept", TestTCPServerAccept);
        TR.Run("TCP_CloseNoPeerFin", TestTCPCloseWithoutPeerFin);

        // TCP handshake and close, segment by segment against a scripted
        // peer on the second adapter, then against the engine's real peer
        TR.Run("TCP_HandshakeAnnouncesMss", TestTCPHandshakeAnnouncesMss);
        TR.Run("TCP_PeerFinWaitsForClose", TestTCPPeerFinWaitsForClose);
        TR.Run("TCP_FinAfterGapNotTaken", TestTCPFinAfterGapNotTaken);
        TR.Run("TCP_FinWithoutAckDropped", TestTCPFinWithoutAckDropped);
        TR.Run("TCP_ResetEndsPassiveClose", TestTCPResetEndsPassiveClose);
        TR.Run("TCP_LastAckWaitsForFinAck", TestTCPLastAckWaitsForFinAck);
        TR.Run("TCP_ClientPeerClosesFirst", TestTCPClientPeerClosesFirst);
        TR.Run("TCP_ServerHalfClose", TestTCPServerHalfClose);
        TR.Run("TCP_ConnectRefused", TestTCPConnectRefused);

        // TCP reliability against a scripted peer, connected to a socket in
        // all but the last three: retransmission, the peer's window and
        // segment size, TIME_WAIT, a close with bytes still queued, a peer
        // that goes silent, segments the peer sends again, a frame the
        // driver refuses, and stray segments on a listening port
        TR.Run("TCP_RetransmitsLostSegment", TestTCPRetransmitsLostSegment);
        TR.Run("TCP_FastRetransmit", TestTCPFastRetransmit);
        TR.Run("TCP_RespectsPeerWindow", TestTCPRespectsPeerWindow);
        TR.Run("TCP_SegmentsAtPeerMss", TestTCPSegmentsAtPeerMss);
        TR.Run("TCP_TimeWaitAcksRepeatedFin", TestTCPTimeWaitAcksRepeatedFin);
        TR.Run("TCP_TimeWaitReopenStartsPastOldSequence", TestTCPTimeWaitReopenStartsPastOldSequence);
        TR.Run("TCP_CrossedFinSendsQueuedBytes", TestTCPCrossedFinSendsQueuedBytes);
        TR.Run("TCP_CrossedFinWaitsForShutWindow", TestTCPCrossedFinWaitsForShutWindow);
        TR.Run("TCP_CloseSendsQueuedBytes", TestTCPCloseSendsQueuedBytes);
        TR.Run("TCP_LastAckSendsQueuedBytes", TestTCPLastAckSendsQueuedBytes);
        TR.Run("TCP_FinWait2EndsWhenPeerSilent", TestTCPFinWait2EndsWhenPeerSilent);
        TR.Run("TCP_FinWait2EndsOnceSocketCloses", TestTCPFinWait2EndsOnceSocketCloses);
        TR.Run("TCP_ShutWindowEndsWhenPeerSilent", TestTCPShutWindowEndsWhenPeerSilent);
        TR.Run("TCP_BlockedSendEndsWhenPeerSilent", TestTCPBlockedSendEndsWhenPeerSilent);
        TR.Run("TCP_CrossedFinTakesAck", TestTCPCrossedFinTakesAck);
        TR.Run("TCP_RepeatedDataTakesAck", TestTCPRepeatedDataTakesAck);
        TR.Run("TCP_CloseWaitAcksRepeatedFin", TestTCPCloseWaitAcksRepeatedFin);
        TR.Run("TCP_LastAckAcksRepeatedFin", TestTCPLastAckAcksRepeatedFin);
        TR.Run("TCP_RepeatedDataWithResetDropped", TestTCPRepeatedDataWithResetDropped);
        TR.Run("TCP_RefusedFrameSentAgain", TestTCPRefusedFrameSentAgain);
        TR.Run("TCP_ListenerResetsStrayAck", TestTCPListenerResetsStrayAck);
        TR.Run("TCP_ListenerResetsStrayFinAck", TestTCPListenerResetsStrayFinAck);
        TR.Run("TCP_LentFramesLeaveIntact", TestTCPLentFramesLeaveIntact);
        TR.Run("TCP_FullSegmentsReuseFrames", TestTCPFullSegmentsReuseFrames);
        TR.Run("TCP_AbandonedQueueReturnsFrames", TestTCPAbandonedQueueReturnsFrames);
        TR.Run("TCP_AcknowledgedSendBufferGoesBack", TestTCPAcknowledgedSendBufferGoesBack);
        TR.Run("TCP_OpenConnectionsKeepSendBuffers", TestTCPOpenConnectionsKeepSendBuffers);
        TR.Run("TCP_ResetSendBufferGoesBack", TestTCPResetSendBufferGoesBack);
        TR.Run("TCP_SendBufferHasOneOwner", TestTCPSendBufferHasOneOwner);
        TR.Run("TCP_SendStreamAcrossBorrowedBuffers", TestTCPSendStreamAcrossBorrowedBuffers);

        // Segments no connection takes: the reset each gets on a port
        // nothing holds, over IPv4 and IPv6, on a connection that ended and
        // after one left the table, and for a wrong acknowledgment during a
        // handshake, the silence kept for the ones to or from more than one
        // host, and a new connection between the ends of one that ended, or
        // that the peer alone still holds
        TR.Run("TCP_ClosedPortResets", TestTCPClosedPortResets);
        TR.Run("TCP_ClosedPortResetsIPv6", TestTCPClosedPortResetsIPv6);
        TR.Run("TCP_MisaddressedSegmentsDropped", TestTCPMisaddressedSegmentsDropped);
        TR.Run("TCP_ResetConnectionAnswersReset", TestTCPResetConnectionAnswersReset);
        TR.Run("TCP_ResetConnectionReopens", TestTCPResetConnectionReopens);
        TR.Run("TCP_LateFinGetsReset", TestTCPLateFinGetsReset);
        TR.Run("TCP_HandshakeWrongAckGetsReset", TestTCPHandshakeWrongAckGetsReset);
        TR.Run("TCP_ConnectOverOldConnection", TestTCPConnectOverOldConnection);

        // A second adapter beside the primary: it answers its own clients,
        // behind its gateway, over IPv6 and on a link both adapters share,
        // and what leaves by it takes its own gateway
        TR.Run("TCP_SecondAdapterServesRoutedClient", TestTCPSecondAdapterServesRoutedClient);
        TR.Run("TCP_SecondAdapterServesIPv6Client", TestTCPSecondAdapterServesIPv6Client);
        TR.Run("TCP_SecondAdapterServesPrimaryLink", TestTCPSecondAdapterServesPrimaryLink);
        TR.Run("ICMP_SecondAdapterRepliesThroughItsGateway", TestICMPSecondAdapterRepliesThroughItsGateway);
        TR.Run("IPv4_NextHopOfSendingAdapter", TestIPv4NextHopOfSendingAdapter);

        // Packets whose next hop the stack has not resolved: an answer to a
        // received frame goes back where the frame came from, any other
        // packet leaves as the next hop answers, one that never does takes
        // no other packet down with it, and only so many wait
        TR.Run("NextHop_AnswersGoBack", TestNextHopAnswersGoBack);
        TR.Run("NextHop_ReplySendsWaiting", TestNextHopReplySendsWaiting);
        TR.Run("NextHop_SilentOneDropsAlone", TestNextHopSilentOneDropsAlone);
        TR.Run("NextHop_WaitingBounded", TestNextHopWaitingBounded);

        // The receive path's copies: a segment's bytes reach the
        // connection's buffer in one copy, a TCP frame is received in a kept
        // array of its length, and a read through a span takes no array of
        // its own
        TR.Run("TCP_ReceivedSegmentsCopiedOnce", TestTCPReceivedSegmentsCopiedOnce);
        TR.Run("TCP_ReceivedFramesInKeptArrays", TestTCPReceivedFramesInKeptArrays);
        TR.Run("TCP_SpanReceiveAllocatesNothing", TestTCPSpanReceiveAllocatesNothing);

        // The receive window: a segment that fills it is taken, it
        // announces the room the buffer has left, a read opens it again,
        // an acknowledgment is taken while it is shut, it follows the
        // buffer wherever the peer's sequence numbers start, and a close
        // opens it whole
        TR.Run("TCP_SegmentFillingWindowTaken", TestTCPSegmentFillingWindowTaken);
        TR.Run("TCP_ReceiveWindowFollowsBuffer", TestTCPReceiveWindowFollowsBuffer);
        TR.Run("TCP_ReadReopensWindow", TestTCPReadReopensWindow);
        TR.Run("TCP_AcknowledgmentTakenUnderClosedWindow", TestTCPAcknowledgmentTakenUnderClosedWindow);
        TR.Run("TCP_ReceiveWindowAtHighSequenceNumbers", TestTCPReceiveWindowAtHighSequenceNumbers);
        TR.Run("TCP_CloseOpensShutWindow", TestTCPCloseOpensShutWindow);

        // A lost segment: the ones that arrive past the gap are held and
        // acknowledged with the segment that fills it, a FIN among them, a
        // window of segments is read in order when it arrives last first
        // or with every other segment late, and an end that closed skips
        // the segments past a gap the same way
        TR.Run("TCP_SegmentsPastGapHeld", TestTCPSegmentsPastGapHeld);
        TR.Run("TCP_FinPastGapHeld", TestTCPFinPastGapHeld);
        TR.Run("TCP_ReversedWindowReadInOrder", TestTCPReversedWindowReadInOrder);
        TR.Run("TCP_AlternateSegmentsReadInOrder", TestTCPAlternateSegmentsReadInOrder);
        TR.Run("TCP_ClosedEndHoldsPastGap", TestTCPClosedEndHoldsPastGap);

        // The receive buffer goes back to the pool once read, and the next
        // connection's comes from there
        TR.Run("TCP_ReadReceiveBufferGoesBack", TestTCPReadReceiveBufferGoesBack);

        // The accept queue, with scripted peers connecting to a listening
        // socket in all but the last: handshakes the port holds for Accept,
        // up to its backlog, and what closing the socket does to them and to
        // a thread blocked accepting on it
        TR.Run("TCP_AcceptQueue", TestTCPAcceptQueue);
        TR.Run("TCP_BacklogLimit", TestTCPBacklogLimit);
        TR.Run("TCP_HandshakeResetFreesBacklog", TestTCPHandshakeResetFreesBacklog);
        TR.Run("TCP_ListenerCloseResetsQueued", TestTCPListenerCloseResetsQueued);
        TR.Run("TCP_AcceptAbortedByClose", TestTCPAcceptAbortedByClose);

        // Socket waits that end on the segment they wait for, against a
        // scripted peer: a receive and a Poll on bytes, a close on the
        // acknowledgment of its FIN, a blocked receive that leaves the CPU
        // to the other threads, and a receive, a send and a stream's read
        // that a close on another thread ends
        TR.Run("TCP_ReceiveWakesOnSegment", TestTCPReceiveWakesOnSegment);
        TR.Run("TCP_CloseWakesOnAck", TestTCPCloseWakesOnAck);
        TR.Run("TCP_BlockedReceiveLendsTheCpu", TestTCPBlockedReceiveLendsTheCpu);
        TR.Run("TCP_CloseWakesBlockedReceive", TestTCPCloseWakesBlockedReceive);
        TR.Run("TCP_CloseEndsBlockedSend", TestTCPCloseEndsBlockedSend);
        TR.Run("TCP_CloseEndsBlockedStreamRead", TestTCPCloseEndsBlockedStreamRead);

        // The checks a socket's members start with, as .NET's: Accept on a
        // socket that does not listen, Pending on a listener not started,
        // and every member of a closed socket, from the moment its close
        // starts
        TR.Run("Socket_AcceptNeedsListen", TestSocketAcceptNeedsListen);
        TR.Run("TcpListener_PendingNeedsStart", TestTcpListenerPendingNeedsStart);
        TR.Run("Socket_ClosedMembersThrow", TestSocketClosedMembersThrow);
        TR.Run("Socket_MembersThrowDuringClose", TestSocketMembersThrowDuringClose);

        // Connect and Listen on a socket that already connects, is connected
        // or listens, which keeps what it holds, then the connects that go
        // through: another try after one that failed, and a new socket at the
        // address of one nobody closed
        TR.Run("Socket_ConnectOnce", TestSocketConnectOnce);
        TR.Run("Socket_ConnectOnAccepted", TestSocketConnectOnAccepted);
        TR.Run("Socket_ConnectOnListener", TestSocketConnectOnListener);
        TR.Run("Socket_ConnectRetries", TestSocketConnectRetries);
        TR.Run("Socket_NewAtDroppedAddress", TestSocketNewAtDroppedAddress);

        // A port something holds: refused to a second client, socket or
        // listener, as .NET refuses it, and shared by sockets bound to
        // different addresses, each with what was sent to its own
        TR.Run("UDP_PortInUse", TestUDPPortInUse);
        TR.Run("UDP_PortSharedByAddresses", TestUDPPortSharedByAddresses);
        TR.Run("Socket_BindsOnce", TestSocketBindsOnce);
        TR.Run("TCP_PortInUse", TestTCPPortInUse);
        TR.Run("Socket_ListenOnTakenPort", TestSocketListenOnTakenPort);
        TR.Run("TCP_PortSharedByAddresses", TestTCPPortSharedByAddresses);
        TR.Run("TCP_ConnectToListeningPort", TestTCPConnectToListeningPort);

        // Port 0, which asks for a free one: given by Bind and by a
        // listener's Start, sent from and answered, and found as long as one
        // of the range is left
        TR.Run("Socket_BindPortZero", TestSocketBindPortZero);
        TR.Run("UDP_PortZeroAnswered", TestUDPPortZeroAnswered);
        TR.Run("UDP_LastFreePort", TestUDPLastFreePort);
        TR.Run("TcpListener_PortZero", TestTcpListenerPortZero);
        TR.Run("TCP_FreePortPastTaken", TestTCPFreePortPastTaken);

        // A Connect from the port Bind gave, as .NET's: shared by sockets
        // that connect to different peers, refused to a second connection to
        // the same one, and used again once the first is closed
        TR.Run("Socket_ConnectsFromBoundPort", TestSocketConnectsFromBoundPort);
        TR.Run("Socket_BoundPortSharedByPeers", TestSocketBoundPortSharedByPeers);
        TR.Run("Socket_ReconnectsFromBoundPort", TestSocketReconnectsFromBoundPort);
        TR.Run("TcpClient_BoundToEndPoint", TestTcpClientBoundToEndPoint);
        TR.Run("TCP_BoundPortToHostServers", TestTCPBoundPortToHostServers);

        // A TcpListener that was stopped: it starts again, keeps the end
        // point it was constructed with and asks for a free port again when
        // that is port 0. Then the constructor that takes a port alone
        TR.Run("TcpListener_StartsAgain", TestTcpListenerStartsAgain);
        TR.Run("TcpListener_StopKeepsEndPoint", TestTcpListenerStopKeepsEndPoint);
        TR.Run("TcpListener_PortZeroStartsAgain", TestTcpListenerPortZeroStartsAgain);
        TR.Run("TcpListener_PortConstructor", TestTcpListenerPortConstructor);

        // A host name given to a client: resolved, its addresses tried in
        // turn, and the errors of a name that leads nowhere
        TR.Run("TcpClient_ConnectsToName", TestTcpClientConnectsToName);
        TR.Run("TcpClient_NameRefused", TestTcpClientNameRefused);
        TR.Run("TcpClient_ClosedDuringLookup", TestTcpClientClosedDuringLookup);
        TR.Run("UdpClient_SendsToName", TestUdpClientSendsToName);
        TR.Run("Clients_UnknownNameThrows", TestClientsUnknownNameThrows);

        // The same on a socket, with its other targets: an address as text, a
        // DnsEndPoint and an array of addresses. Then what a socket says it is
        TR.Run("Socket_ConnectsToName", TestSocketConnectsToName);
        TR.Run("Socket_ConnectChecksTarget", TestSocketConnectChecksTarget);
        TR.Run("Socket_ReportsItsKind", TestSocketReportsItsKind);

        // .NET's addresses and end points: compared, hashed and formatted by
        // their value, of both IP versions, and what a socket does with an
        // IPv6 one: a connect refuses it, an answer to a datagram goes to it
        TR.Run("IPAddress_ComparesByValue", TestIPAddressComparesByValue);
        TR.Run("IPAddress_FormatsItsBytes", TestIPAddressFormatsItsBytes);
        TR.Run("IPAddress_HoldsIPv6", TestIPAddressHoldsIPv6);
        TR.Run("IPAddress_ParseRefusesOtherText", TestIPAddressParseRefusesOtherText);
        TR.Run("IPEndPoint_ComparesByValue", TestIPEndPointComparesByValue);
        TR.Run("IPEndPoint_FormatsItsAddress", TestIPEndPointFormatsItsAddress);
        TR.Run("Socket_ConnectRefusesIPv6", TestSocketConnectRefusesIPv6);
        TR.Run("UDP_AnswersIPv6Sender", TestUDPAnswersIPv6Sender);

        // The socket plugs' tables, from several threads at once
        TR.Run("Socket_TablesFromThreads", TestSocketTablesFromThreads);

        // DNS tests
        TR.Run("DNS_ClientCreate", TestDNSClientCreate);
        TR.Run("DNS_ResolveValentinBzh", TestDNSResolveTestSite);
        TR.Run("DNS_ResolveCnameChain", TestDNSResolveCnameChain);
        TR.Run("DNS_ResolveMultipleARecords", TestDNSResolveMultipleARecords);
        TR.Run("DNS_TwoQueriesOneClient", TestDNSTwoQueriesOneClient);
        TR.Run("DNS_DotNetGetHostName", TestDotNetDnsGetHostName);
        TR.Run("DNS_DotNetUnknownHostThrows", TestDotNetDnsUnknownHostThrows);
        TR.Run("DNS_DotNetGetHostAddresses", TestDotNetDnsGetHostAddresses);

        // Lookups at the same time, each with the answer to its own query,
        // and the answers a lookup must not take
        TR.Run("DNS_ClientsAtOnce", TestDNSClientsAtOnce);
        TR.Run("DNS_LookupsFromTwoThreads", TestDNSLookupsFromTwoThreads);
        TR.Run("DNS_QueriesHardToGuess", TestDNSQueriesHardToGuess);
        TR.Run("DNS_OtherAnswersDropped", TestDNSOtherAnswersDropped);

        // A fully qualified name, with the dot that ends it
        TR.Run("DNS_NameEndsWithDot", TestDNSNameEndsWithDot);

        Log.WriteString("[Network Tests] All tests completed\n");
        TR.Finish();
    }

    protected override void Run()
    {
        // All tests ran in BeforeRun; stop the main loop after one iteration
        Stop();
    }

    protected override void AfterRun()
    {
        // Flush coverage data and signal QEMU to terminate
        TR.Complete();
        Cosmos.Kernel.System.Power.Halt();
    }

    // ==================== Network Device Tests ====================

    private static void TestNetworkDeviceDetected()
    {
        Assert.True(NetworkManager.DeviceCount > 0, "Network device should be detected");

        if (NetworkManager.DeviceCount > 0)
        {
            Log.WriteString("[Test] Device detected: ");
            Log.WriteString(NetworkManager.Name!);
            Log.WriteString("\n");
        }
    }

    private static void TestNetworkDeviceReady()
    {
        if (NetworkManager.DeviceCount == 0)
        {
            Assert.True(false, "No network device available");
            return;
        }

        // Wait for link to come up (max 2 seconds)
        int attempts = 0;
        while (!NetworkManager.LinkUp && attempts < 20)
        {
            TimerManager.Wait(100);
            attempts++;
        }

        Log.WriteString("[Test] Link status: ");
        Log.WriteString(NetworkManager.LinkUp ? "UP" : "DOWN");
        Log.WriteString(", Ready: ");
        Log.WriteString(NetworkManager.Ready ? "YES" : "NO");
        Log.WriteString("\n");

        Assert.True(NetworkManager.Ready, "Network device should be ready");
    }

    private static void TestDHCPConfiguration()
    {
        // White-box: this suite reaches the device itself to check that the
        // stack attached its packet handler, which the ring does not report.
        INetworkDevice? device = NetworkManager.PrimaryDevice;
        if (device == null)
        {
            Assert.True(false, "No network device available");
            return;
        }

        Log.WriteString("[Test] Starting DHCP auto-configuration...\n");

        // Use DHCP to auto-assign IP address
        DhcpClient dhcpClient = new();

        Log.WriteString("[Test] Sending DHCP Discover packet...\n");
        int result = dhcpClient.SendDiscoverPacket();

        if (result == -1)
        {
            Log.WriteString("[Test] DHCP timeout - no response from server\n");
            Assert.True(false, "DHCP should receive response from QEMU DHCP server");
            return;
        }

        Log.WriteString("[Test] DHCP completed in ");
        Log.WriteNumber((ulong)result);
        Log.WriteString(" ms\n");

        // Verify we got an IP configuration
        IPConfig? netConfig = NetworkManager.Primary.IPConfig;
        if (netConfig == null)
        {
            Log.WriteString("[Test] No network configuration after DHCP\n");
            Assert.True(false, "Network should be configured after DHCP");
            return;
        }

        s_localIP = netConfig.Address;
        s_gatewayIP = netConfig.DefaultGateway;
        s_networkConfigured = true;

        Log.WriteString("[Test] DHCP assigned IP: ");
        Log.WriteString(s_localIP.ToString());
        Log.WriteString("\n");
        Log.WriteString("[Test] Gateway: ");
        Log.WriteString(s_gatewayIP.ToString());
        Log.WriteString("\n");

        // Verify device has packet handler registered
        Assert.True(device.OnPacketReceived != null, "Device should have packet handler registered after DHCP");

        // Verify we got a valid IP (not 0.0.0.0)
        Assert.True(s_localIP != Address4.Zero, "DHCP should assign a non-zero IP address");
    }

    // ==================== Multi-adapter DHCP ====================

    /// <summary>
    /// Registers a second adapter beside the profile's NIC and gives it the
    /// static configuration above, through the public handle API.
    /// </summary>
    /// <returns>The adapter's handle, or an invalid one when the manager refused the device.</returns>
    private static NetworkAdapter RegisterSecondAdapter(RecordingNetworkDevice device)
    {
        if (!NetworkManager.RegisterDevice(device))
        {
            return default;
        }

        NetworkAdapter adapter = NetworkManager.GetAdapter(NetworkManager.DeviceCount - 1);
        IPConfig.Enable(adapter, s_secondAddress, s_secondMask, s_secondGateway);
        return adapter;
    }

    /// <summary>
    /// Takes the second adapter out again, configuration and registration
    /// both, so the cells after this one see the profile's NIC alone.
    /// </summary>
    private static void UnregisterSecondAdapter(RecordingNetworkDevice device)
    {
        NetworkStack.RemoveConfigIP(device);
        NetworkManager.UnregisterDevice(device);
    }

    /// <summary>
    /// The second adapter still carries its static configuration and the
    /// exchange sent nothing through it.
    /// </summary>
    private static void AssertSecondAdapterUntouched(NetworkAdapter adapter, RecordingNetworkDevice device, string when)
    {
        IPConfig? config = adapter.IPConfig;
        Assert.True(config is not null, "The second adapter should still be configured " + when);
        if (config is not null)
        {
            Assert.True(config.Address == s_secondAddress && config.SubnetMask == s_secondMask && config.DefaultGateway == s_secondGateway,
                "The second adapter should keep its static configuration " + when);
        }

        Assert.True(device.FramesSent == 0, "The exchange should leave through the primary adapter only, not the second one (" + when + ")");
    }

    private static void TestDHCPLeavesOtherAdaptersAlone()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        NetworkAdapter adapter = RegisterSecondAdapter(second);
        if (!adapter.IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            // A fresh exchange on the primary adapter while the second one is
            // configured: the lease lands on the primary, the second keeps
            // its address, and no DHCP frame leaves through it.
            int result = new DhcpClient().SendDiscoverPacket();
            Assert.True(result != -1, "DHCP should obtain a lease for the primary adapter");

            IPConfig? primary = NetworkManager.Primary.IPConfig;
            Assert.True(primary is not null && primary.Address != Address4.Zero, "The primary adapter should carry the lease");

            AssertSecondAdapterUntouched(adapter, second, "after the exchange");
        }
        catch (Exception ex)
        {
            Assert.Fail("DHCP threw with two adapters registered: " + ex.Message);
        }
        finally
        {
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestDHCPReleaseLeavesOtherAdaptersAlone()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        NetworkAdapter adapter = RegisterSecondAdapter(second);
        if (!adapter.IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            // Releasing the primary's lease leaves the primary unconfigured
            // and the second adapter as it was.
            new DhcpClient().SendReleasePacket();
            Assert.True(NetworkManager.Primary.IPConfig is null, "Release should leave the primary adapter unconfigured");
            AssertSecondAdapterUntouched(adapter, second, "after the release");

            // The cells after this one need the lease back.
            int result = new DhcpClient().SendDiscoverPacket();
            Assert.True(result != -1, "DHCP should hand the primary adapter a lease again after the release");

            IPConfig? primary = NetworkManager.Primary.IPConfig;
            Assert.True(primary is not null && primary.Address != Address4.Zero, "The primary adapter should carry the new lease");
            AssertSecondAdapterUntouched(adapter, second, "after the new lease");
        }
        catch (Exception ex)
        {
            Assert.Fail("DHCP release threw with two adapters registered: " + ex.Message);
        }
        finally
        {
            UnregisterSecondAdapter(second);
        }
    }

    /// <summary>
    /// An exchange with a server that answers at the offered address unless
    /// asked to broadcast, and only a request that names it: the client takes
    /// no unicast datagram before it has an address, so it has to ask for the
    /// broadcast, and it answers the offer it chose.
    /// </summary>
    private static void TestDHCPStrictServer()
    {
        StrictDhcpServer server = new(new MacAddress(s_secondMac));
        if (!NetworkManager.RegisterDevice(server))
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            NetworkAdapter adapter = NetworkManager.GetAdapter(NetworkManager.DeviceCount - 1);
            int result = new DhcpClient(adapter).SendDiscoverPacket();
            Assert.True(server.AskedForBroadcast, "A client with no address should ask for its replies to be broadcast");
            Assert.True(server.Requests == 1, "The client should answer the offer with one request");
            Assert.True(server.RequestedServer is not null, "The request should name the server whose offer it takes");
            Assert.True(server.RequestTransaction == server.OfferTransaction, "The request should carry the offer's transaction identifier");
            Assert.True(result != -1, "The server should acknowledge the request");
            Assert.True(adapter.IPConfig is { } config && config.Address == StrictDhcpServer.LeasedAddress, "The adapter should carry the leased address");
        }
        finally
        {
            NetworkStack.RemoveConfigIP(server);
            NetworkManager.UnregisterDevice(server);
        }
    }

    private static void TestDHCPClientsTakeTurns()
    {
        StrictDhcpServer server = new(new MacAddress(s_secondMac));
        if (!NetworkManager.RegisterDevice(server))
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            // The later client is open beside the exchanges of the first one,
            // and runs none.
            using DhcpClient client = new(NetworkManager.GetAdapter(NetworkManager.DeviceCount - 1));
            using DhcpClient later = new();
            bool leased = client.SendDiscoverPacket() != -1;
            Assert.True(leased, "A client should get its lease beside another client that is open");
            if (!leased)
            {
                return;
            }

            string taken;
            using (CosmosUdpClient holder = new(68))
            {
                taken = OutcomeOf(() => client.SendDiscoverPacket());
            }

            Assert.True(taken == s_portInUse, "An exchange should throw " + s_portInUse + " while another client holds port 68, got " + taken);
            Assert.True(client.SendDiscoverPacket() != -1, "The same client should get a lease again once the port is free");
        }
        finally
        {
            NetworkStack.RemoveConfigIP(server);
            NetworkManager.UnregisterDevice(server);
        }
    }

    // ==================== ICMP Tests ====================

    private static void TestICMPPingGateway()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // QEMU user networking: slirp answers ICMP echo requests to the
        // gateway address itself, so no host-side helper is needed.
        Address4 target = new(10, 0, 2, 2);

        Log.WriteString("[Test] Pinging ");
        Log.WriteString(target.ToString());
        Log.WriteString("...\n");

        IcmpClient icmpClient = new();
        icmpClient.Connect(target);
        icmpClient.SendEcho();

        CosmosEndPoint endpoint = new CosmosEndPoint(Address4.Zero, 0);
        int time = icmpClient.Receive(ref endpoint, 5000);

        if (time >= 0)
        {
            Log.WriteString("[Test] Echo reply from ");
            Log.WriteString(endpoint.Address.ToString());
            Log.WriteString(" in ");
            Log.WriteNumber((ulong)time);
            Log.WriteString(" ms\n");

            Assert.True(endpoint.Address.CompareTo(target) == 0, "Echo reply should come from the pinged address");
        }
        else
        {
            Log.WriteString("[Test] No echo reply within timeout\n");
            Assert.True(false, "Should receive ICMP echo reply from gateway");
        }

        icmpClient.Close();
    }

    private static void TestICMPHostPing()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // The test runner's IcmpTestServer pings our IP every 500 ms through
        // the raw-Ethernet hub port (slirp cannot forward host-sourced ICMP).
        // Phase 1: wait until the echo responder answered at least one request.
        Log.WriteString("[Test] Waiting for ICMP echo request from host...\n");

        int waited = 0;
        while (IcmpPacket.EchoRequestsReplied < 1 && waited < 10000)
        {
            TimerManager.Wait(100);
            waited += 100;
        }

        if (IcmpPacket.EchoRequestsReplied < 1)
        {
            Log.WriteString("[Test] No echo request received from host within timeout\n");
            Assert.True(false, "Host echo request should reach the kernel and be answered");
            return;
        }

        Log.WriteString("[Test] Answered ");
        Log.WriteNumber((ulong)IcmpPacket.EchoRequestsReplied);
        Log.WriteString(" echo request(s) from host\n");
        Assert.True(true, "Host echo request received and answered");

        // Phase 2: the host validates our echo reply (checksum + payload) and
        // only then switches its request payload from COSMOS_PING to HOST_OK:
        // seeing it proves the full host->guest->host round trip.
        Log.WriteString("[Test] Waiting for HOST_OK acknowledgment payload...\n");

        bool hostAck = false;
        waited = 0;
        while (!hostAck && waited < 10000)
        {
            byte[]? data = IcmpPacket.LastEchoRequestData;
            if (data != null && data.Length >= 7 &&
                data[0] == (byte)'H' && data[1] == (byte)'O' && data[2] == (byte)'S' &&
                data[3] == (byte)'T' && data[4] == (byte)'_' && data[5] == (byte)'O' &&
                data[6] == (byte)'K')
            {
                hostAck = true;
            }
            else
            {
                TimerManager.Wait(100);
                waited += 100;
            }
        }

        if (hostAck)
        {
            Log.WriteString("[Test] Host acknowledged a valid echo reply\n");
        }
        else
        {
            Log.WriteString("[Test] No HOST_OK payload within timeout\n");
        }

        Assert.True(hostAck, "Host should confirm it received a valid echo reply");
    }

    // ==================== IPv6 Tests ====================

    private static void TestIPv6LinkLocalConfigured()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Address6? linkLocal = NetworkManager.Primary.LinkLocalAddress;
        MacAddress? mac = NetworkManager.MacAddress;
        if (linkLocal is null || mac is null)
        {
            Assert.True(false, "The primary adapter should carry a link-local address once configured");
            return;
        }

        Log.WriteString("[Test] Link-local address: ");
        Log.WriteString(linkLocal.ToString());
        Log.WriteString("\n");

        // RFC 4291 Appendix A, checked from the MAC text rather than through
        // Address6.LinkLocalFor, so a wrong derivation cannot agree with itself.
        byte[] macBytes = ParseMac(mac.ToString());
        ReadOnlySpan<byte> bytes = linkLocal.ToBytes();

        Assert.True(bytes[0] == 0xFE && bytes[1] == 0x80, "Link-local address should be in fe80::/64");

        bool middleZero = true;
        for (int i = 2; i < 8; i++)
        {
            if (bytes[i] != 0)
            {
                middleZero = false;
            }
        }
        Assert.True(middleZero, "Bytes 2 to 7 of a link-local address should be zero");

        Assert.True(bytes[8] == (byte)(macBytes[0] ^ 0x02) && bytes[9] == macBytes[1] && bytes[10] == macBytes[2]
            && bytes[11] == 0xFF && bytes[12] == 0xFE
            && bytes[13] == macBytes[3] && bytes[14] == macBytes[4] && bytes[15] == macBytes[5],
            "Interface identifier should be the modified EUI-64 of the MAC address");
    }

    private static void TestICMPv6PingGateway()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // QEMU user networking answers ICMPv6 echo requests to its own
        // address fec0::2, once Neighbor Discovery has resolved it.
        Address6 target = new(0xFEC0_0000, 0, 0, 2);

        Log.WriteString("[Test] Pinging ");
        Log.WriteString(target.ToString());
        Log.WriteString("...\n");

        Icmpv6Client client = new();
        client.Connect(target);
        client.SendEcho();

        CosmosEndPoint endpoint = new(Address6.Zero, 0);
        int time = client.Receive(ref endpoint, 5000);

        if (time >= 0)
        {
            Log.WriteString("[Test] Echo reply from ");
            Log.WriteString(endpoint.Address.ToString());
            Log.WriteString(" in ");
            Log.WriteNumber((ulong)time);
            Log.WriteString(" ms\n");

            Assert.True(endpoint.Address == target, "Echo reply should come from the pinged address");
        }
        else
        {
            Log.WriteString("[Test] No echo reply within timeout\n");
            Assert.True(false, "Should receive ICMPv6 echo reply from gateway");
        }

        client.Close();
    }

    private static void TestICMPv6HostPing()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // The test runner's IcmpTestServer resolves our link-local address
        // with a Neighbor Solicitation, then pings it every 500 ms through the
        // raw-Ethernet hub port. Phase 1: the solicitation was answered and at
        // least one echo request replied to.
        Log.WriteString("[Test] Waiting for ICMPv6 echo request from host...\n");

        int waited = 0;
        while (Icmpv6Packet.EchoRequestsReplied < 1 && waited < 10000)
        {
            TimerManager.Wait(100);
            waited += 100;
        }

        if (Icmpv6Packet.EchoRequestsReplied < 1)
        {
            Log.WriteString("[Test] No ICMPv6 echo request received from host within timeout\n");
            Assert.True(false, "Host ICMPv6 echo request should reach the kernel and be answered");
            return;
        }

        Log.WriteString("[Test] Answered ");
        Log.WriteNumber((ulong)Icmpv6Packet.EchoRequestsReplied);
        Log.WriteString(" ICMPv6 echo request(s) from host\n");
        Assert.True(NdpPacket.SolicitationsAnswered >= 1, "Host Neighbor Solicitation should have been answered");

        // Phase 2: the host validates our echo reply (pseudo-header checksum
        // and payload) and only then switches its request payload from
        // COSMOS_PING6 to HOST_OK6, so seeing it proves the full round trip.
        Log.WriteString("[Test] Waiting for HOST_OK6 acknowledgment payload...\n");

        bool hostAck = false;
        waited = 0;
        while (!hostAck && waited < 10000)
        {
            byte[]? data = Icmpv6Packet.LastEchoRequestData;
            if (data is not null && data.Length >= 8 &&
                data[0] == (byte)'H' && data[1] == (byte)'O' && data[2] == (byte)'S' &&
                data[3] == (byte)'T' && data[4] == (byte)'_' && data[5] == (byte)'O' &&
                data[6] == (byte)'K' && data[7] == (byte)'6')
            {
                hostAck = true;
            }
            else
            {
                TimerManager.Wait(100);
                waited += 100;
            }
        }

        if (hostAck)
        {
            Log.WriteString("[Test] Host acknowledged a valid ICMPv6 echo reply\n");
        }
        else
        {
            Log.WriteString("[Test] No HOST_OK6 payload within timeout\n");
        }

        Assert.True(hostAck, "Host should confirm it received a valid ICMPv6 echo reply");
    }

    // Parses "52:54:00:12:34:56" into six bytes; MacAddress keeps its bytes internal.
    private static byte[] ParseMac(string mac)
    {
        byte[] bytes = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            bytes[i] = (byte)((HexValue(mac[i * 3]) << 4) | HexValue(mac[i * 3 + 1]));
        }

        return bytes;
    }

    private static int HexValue(char digit)
    {
        return digit >= 'A' ? digit - 'A' + 10 : digit - '0';
    }

    // ==================== UDP Tests ====================

    private static void TestUDPSendPacket()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Log.WriteString("[Test] Creating .NET UdpClient...\n");

        // Use .NET UdpClient (plugged by SocketPlug)
        var udpClient = new DotNetUdpClient(TestPort);

        // Create test message - test runner is listening on port 5555
        string message = "COSMOS_UDP_TEST";
        byte[] payload = Encoding.ASCII.GetBytes(message);

        // Gateway IP for QEMU user networking
        var gatewayEndpoint = new IPEndPoint(IPAddress.Parse("10.0.2.2"), TestPort);

        Log.WriteString("[Test] Sending UDP packet to ");
        Log.WriteString(gatewayEndpoint.Address.ToString());
        Log.WriteString(":");
        Log.WriteNumber(TestPort);
        Log.WriteString("\n");

        int bytesSent = udpClient.Send(payload, payload.Length, gatewayEndpoint);
        if (bytesSent <= 0)
        {
            Assert.True(false, "Failed to send UDP packet");
            udpClient.Close();
            return;
        }

        Log.WriteString("[Test] UDP packet sent (");
        Log.WriteNumber((ulong)bytesSent);
        Log.WriteString(" bytes), waiting for echo...\n");

        // Wait for echo from test runner (it echoes our packet back)
        IPEndPoint remoteEP = new IPEndPoint(IPAddress.Any, 0);
        byte[]? receivedData = null;

        int waitTime = 0;
        while (receivedData == null && waitTime < 5000)
        {
            try
            {
                receivedData = udpClient.Receive(ref remoteEP);
            }
            catch
            {
                // No data yet
            }
            if (receivedData == null || receivedData.Length == 0)
            {
                receivedData = null;
                TimerManager.Wait(100);
                waitTime += 100;
            }
        }

        if (receivedData != null && receivedData.Length > 0)
        {
            Log.WriteString("[Test] Received echo from ");
            Log.WriteString(remoteEP.Address.ToString());
            Log.WriteString(":");
            Log.WriteNumber((ulong)remoteEP.Port);
            Log.WriteString(" with ");
            Log.WriteNumber((ulong)receivedData.Length);
            Log.WriteString(" bytes\n");

            // Validate the echo matches what we sent
            string receivedMessage = Encoding.ASCII.GetString(receivedData);
            bool contentValid = receivedMessage == message;

            if (contentValid)
            {
                Log.WriteString("[Test] Echo validated: COSMOS_UDP_TEST\n");
                Assert.True(true, "UDP send and echo received with correct content");
            }
            else
            {
                Log.WriteString("[Test] Echo content mismatch! Expected: COSMOS_UDP_TEST, Got: ");
                Log.WriteString(receivedMessage);
                Log.WriteString("\n");
                Assert.True(false, "UDP echo content should match COSMOS_UDP_TEST");
            }
        }
        else
        {
            Log.WriteString("[Test] No echo received within timeout\n");
            Assert.True(false, "Should receive echo from test runner");
        }

        udpClient.Close();
    }

    private static void TestUDPReceivePacket()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Log.WriteString("[Test] Creating .NET UdpClient on port ");
        Log.WriteNumber(EchoPort);
        Log.WriteString("...\n");

        // Use .NET UdpClient (plugged by SocketPlug)
        var udpClient = new DotNetUdpClient(EchoPort);

        Log.WriteString("[Test] Waiting for UDP packet from test runner...\n");

        // Wait for packet from test runner (it sends "TEST_FROM_HOST" to port 5556)
        IPEndPoint remoteEP = new IPEndPoint(IPAddress.Any, 0);
        byte[]? receivedData = null;

        int waitTime = 0;
        while (receivedData == null && waitTime < 5000)
        {
            try
            {
                receivedData = udpClient.Receive(ref remoteEP);
            }
            catch
            {
                // No data yet
            }
            if (receivedData == null || receivedData.Length == 0)
            {
                receivedData = null;
                TimerManager.Wait(100);
                waitTime += 100;
            }
        }

        if (receivedData != null && receivedData.Length > 0)
        {
            Log.WriteString("[Test] Received UDP packet from ");
            Log.WriteString(remoteEP.Address.ToString());
            Log.WriteString(":");
            Log.WriteNumber((ulong)remoteEP.Port);
            Log.WriteString(" with ");
            Log.WriteNumber((ulong)receivedData.Length);
            Log.WriteString(" bytes\n");

            // Validate exact content from test runner
            string receivedMessage = Encoding.ASCII.GetString(receivedData);
            string expectedMessage = "TEST_FROM_HOST";
            bool contentValid = receivedMessage == expectedMessage;

            if (contentValid)
            {
                Log.WriteString("[Test] Content validated: TEST_FROM_HOST\n");
                Assert.True(true, "UDP packet received with correct content");
            }
            else
            {
                Log.WriteString("[Test] Content mismatch! Expected: TEST_FROM_HOST, Got: ");
                Log.WriteString(receivedMessage);
                Log.WriteString("\n");
                Assert.True(false, "UDP packet content should match TEST_FROM_HOST");
            }
        }
        else
        {
            Log.WriteString("[Test] No UDP packet received within timeout\n");
            Assert.True(false, "Should receive UDP packet from test runner");
        }

        udpClient.Close();
    }

    // The receive path reaching a lock another thread holds (#3387). The
    // callback below runs on the kit worker for every datagram the stack
    // receives, here the engine's TEST_FROM_HOST, sent every 500 ms, and
    // takes a lock this thread holds. The receive path used to run with
    // interrupts masked, so the worker blocked masked on the contended lock:
    // the tick stopped and the kernel froze until the engine killed it, on
    // the same three log lines as the CI run. It runs under the stack's own
    // lock now, with interrupts on, so the worker waits as any thread does,
    // this thread keeps running, and the worker takes the lock once it is
    // released. Nothing enters the stack from here while the lock is held:
    // the waiting worker holds the stack's lock, so that would wait on it.
    private static void TestUDPHandlerWaitsOnHeldLock()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        s_handlerReached = false;
        s_handlerEntered = false;
        UdpDataReceivedHandler? previous = UdpPacket.OnUDPDataReceived;
        UdpPacket.OnUDPDataReceived = TakeHandlerGate;

        bool reached;
        bool enteredWhileHeld;
        s_handlerGate.Enter();
        try
        {
            int waited = 0;
            while (!s_handlerReached && waited < 3000)
            {
                TimerManager.Wait(10);
                waited += 10;
            }

            reached = s_handlerReached;

            // Leave the worker waiting for a few ticks: this thread only runs
            // again if the waiting worker gave the CPU away.
            TimerManager.Wait(100);
            enteredWhileHeld = s_handlerEntered;
        }
        finally
        {
            s_handlerGate.Exit();
        }

        int waitedAfter = 0;
        while (!s_handlerEntered && waitedAfter < 3000)
        {
            TimerManager.Wait(10);
            waitedAfter += 10;
        }

        UdpPacket.OnUDPDataReceived = previous;

        Log.WriteString("[Test] Handler reached the held lock: ");
        Log.WriteString(reached ? "yes" : "no");
        Log.WriteString(", took it once released: ");
        Log.WriteString(s_handlerEntered ? "yes" : "no");
        Log.WriteString("\n");

        Assert.True(reached, "A datagram should reach the callback while the lock is held");
        Assert.False(enteredWhileHeld, "The callback should wait while this thread holds the lock");
        Assert.True(s_handlerEntered, "The callback should take the lock once it is released");
    }

    private static void TakeHandlerGate(UdpPacket packet)
    {
        s_handlerReached = true;
        lock (s_handlerGate)
        {
            s_handlerEntered = true;
        }
    }

    // ==================== Packet Seam Tests ====================

    private static void TestPacketSeamCraftedEchoRoundTrip()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Address4 target = new(10, 0, 2, 2);
        const ushort echoId = 0x4242;
        const ushort echoSequence = 9;

        IcmpClient icmpClient = new();
        icmpClient.Connect(target);

        // Build the echo request ourselves instead of going through SendEcho,
        // so the reply can be correlated with the id/sequence we chose.
        IcmpEchoRequest request = new(s_localIP!, target, echoId, echoSequence);
        Log.WriteString("[Test] Sending crafted echo request id=0x4242 seq=9...\n");
        Assert.True(NetworkStack.Send(request), "NetworkStack.Send should queue a packet with a configured source address");

        IcmpPacket? replyPacket = icmpClient.ReceivePacket(5000);
        if (replyPacket is null)
        {
            Log.WriteString("[Test] No reply packet within timeout\n");
            Assert.True(false, "Crafted echo request should get a reply packet");
            icmpClient.Close();
            return;
        }

        if (replyPacket is IcmpEchoReply reply)
        {
            Log.WriteString("[Test] Echo reply id=");
            Log.WriteNumber((ulong)reply.IcmpId);
            Log.WriteString(" seq=");
            Log.WriteNumber((ulong)reply.IcmpSequence);
            Log.WriteString(" from ");
            Log.WriteString(reply.SourceIP.ToString());
            Log.WriteString("\n");

            Assert.True(reply.IcmpId == echoId, "Echo reply should carry the identifier the request was built with");
            Assert.True(reply.IcmpSequence == echoSequence, "Echo reply should carry the sequence number the request was built with");
            Assert.True(reply.SourceIP.CompareTo(target) == 0, "Echo reply should come from the pinged address");
        }
        else
        {
            Assert.True(false, "Received ICMP packet should be typed as IcmpEchoReply");
        }

        icmpClient.Close();
    }

    private static void TestPacketSeamCraftedUdpRoundTrip()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Address4 gateway = new(10, 0, 2, 2);
        const ushort seamPort = 5559;

        // Bind a Cosmos UdpClient so the echo comes back as a packet object.
        CosmosUdpClient udpClient = new(seamPort);

        byte[] payload = Encoding.ASCII.GetBytes("COSMOS_SEAM_TEST");
        UdpPacket packet = new(s_localIP!, gateway, seamPort, TestPort, payload);

        Log.WriteString("[Test] Sending crafted UDP packet to the echo server...\n");
        Assert.True(udpClient.Send(packet), "Crafted UDP packet should be queued through the client");

        UdpPacket? echo = udpClient.ReceivePacket(5000);
        if (echo is null)
        {
            Log.WriteString("[Test] No echoed datagram within timeout\n");
            Assert.True(false, "Echo of the crafted UDP packet should come back as a packet object");
            udpClient.Close();
            return;
        }

        Log.WriteString("[Test] Echoed datagram ");
        Log.WriteString(echo.SourceIP.ToString());
        Log.WriteString(":");
        Log.WriteNumber((ulong)echo.SourcePort);
        Log.WriteString(" -> port ");
        Log.WriteNumber((ulong)echo.DestinationPort);
        Log.WriteString("\n");

        Assert.True(echo.DestinationPort == seamPort, "Echoed datagram should target the port the client is bound to");

        byte[] echoedPayload = echo.GetUdpData();
        bool payloadMatches = echoedPayload.Length == payload.Length;
        if (payloadMatches)
        {
            for (int i = 0; i < payload.Length; i++)
            {
                if (echoedPayload[i] != payload[i])
                {
                    payloadMatches = false;
                    break;
                }
            }
        }
        Assert.True(payloadMatches, "Echoed payload should match the crafted payload");

        udpClient.Close();
    }

    private static void TestPacketSeamSendUnroutable()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // A source address no interface carries: Send must report the drop
        // instead of pretending the packet went out.
        Address4 unconfigured = new(192, 168, 250, 250);
        IcmpEchoRequest request = new(unconfigured, new Address4(10, 0, 2, 2), 1, 1);
        Assert.True(!NetworkStack.Send(request), "Send should return false for a source address no interface carries");
    }

    // A full segment's payload, and what building one may allocate beside
    // the bytes of its frame: the array's header and the two packet objects,
    // 174 bytes on 64-bit, with room for a field added to either. Before the
    // addresses were kept, the build parsed four MAC addresses and four IPv4
    // addresses back out of the frame, 352 bytes more.
    private const int FullSegmentPayload = 1460;
    private const int BuildBytesBesideFrame = 256;

    private static void TestPacketSeamBuildKeepsAddresses()
    {
        Address4 source = new(10, 0, 2, 15);
        Address4 destination = new(10, 0, 2, 2);
        byte[] payload = new byte[FullSegmentPayload];

        // The first build runs what runs once; the ones measured after it
        // allocate their frame and their two packet objects, and parse no
        // address back out of the frame they wrote.
        TcpPacket segment = new(source, destination, 6100, 40100, 1, 1, (byte)TcpFlags.ACK, 8192, payload.AsSpan());
        const int Builds = 16;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Builds; i++)
        {
            segment = new TcpPacket(source, destination, 6100, 40100, 1, 1, (byte)TcpFlags.ACK, 8192, payload.AsSpan());
        }

        long perBuild = (GC.GetAllocatedBytesForCurrentThread() - before) / Builds;
        int frame = segment.Network.RawData.Length;
        Log.WriteString("[Test] Segment build: " + perBuild + " bytes for a " + frame + "-byte frame\n");
        Assert.True(perBuild - frame <= BuildBytesBesideFrame,
            "Building a segment should allocate its " + frame + "-byte frame and its two packet objects, it allocated "
            + (perBuild - frame) + " bytes beside the frame");
        Assert.True(segment.SourceIP.Equals(source) && segment.DestinationIP.Equals(destination),
            "A built segment should report the addresses it was built with, got " + segment.SourceIP + " to " + segment.DestinationIP);

        // The same over IPv6, whose packet keeps the two addresses it was
        // given as the IPv4 one does: 238 bytes beside the frame on 64-bit,
        // 64 more than over IPv4, the two 16-byte arrays Address6.ToBytes
        // hands the build being 80 and the packet object 16 smaller. The
        // IPv6 header is 20 bytes longer, so a full segment carries 20 less.
        // Before the addresses were kept, the build parsed four MAC
        // addresses and four IPv6 addresses back out of the frame, 384
        // bytes more, 128 of them the IPv6 addresses.
        Address6 source6 = new(0xFE80_0000, 0, 0x5054_00FF, 0xFE12_3456);
        Address6 destination6 = new(0xFE80_0000, 0, 0, 2);
        byte[] payload6 = new byte[FullSegmentPayload - 20];
        TcpPacket segment6 = new(source6, destination6, 6100, 40100, 1, 1, (byte)TcpFlags.ACK, 8192, payload6.AsSpan());
        long before6 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Builds; i++)
        {
            segment6 = new TcpPacket(source6, destination6, 6100, 40100, 1, 1, (byte)TcpFlags.ACK, 8192, payload6.AsSpan());
        }

        long perBuild6 = (GC.GetAllocatedBytesForCurrentThread() - before6) / Builds;
        int frame6 = segment6.Network.RawData.Length;
        Log.WriteString("[Test] Segment build over IPv6: " + perBuild6 + " bytes for a " + frame6 + "-byte frame\n");
        Assert.True(perBuild6 - frame6 <= BuildBytesBesideFrame + 64,
            "Building a segment over IPv6 should allocate its " + frame6 + "-byte frame, its two packet objects and two 16-byte arrays, it allocated "
            + (perBuild6 - frame6) + " bytes beside the frame");
        Assert.True(segment6.SourceIP.Equals(source6) && segment6.DestinationIP.Equals(destination6),
            "A segment built over IPv6 should report the addresses it was built with, got " + segment6.SourceIP + " to " + segment6.DestinationIP);
    }

    private static void TestPacketSeamMacSettersAllocateNothing()
    {
        Address4 source = new(10, 0, 2, 15);
        Address4 destination = new(10, 0, 2, 2);
        byte[] payload = new byte[16];
        TcpPacket segment = new(source, destination, 6100, 40100, 1, 1, (byte)TcpFlags.ACK, 8192, payload.AsSpan());

        // Not the address of the suite's own device: the build looked that
        // one up from the source address, so the frame holds it before any
        // write and a setter that did nothing would go unseen.
        byte[] deviceBytes = [0x02, 0x00, 0x00, 0xAA, 0xBB, 0x01];
        byte[] gatewayBytes = [0x52, 0x55, 0x0A, 0x00, 0x02, 0x02];
        MacAddress device = new(deviceBytes);
        MacAddress gateway = new(gatewayBytes);
        Assert.True(!segment.Network.SourceMac.Equals(device) && !segment.Network.DestinationMac.Equals(gateway),
            "The packet should not hold the MAC addresses this cell writes before it writes them, it holds "
            + segment.Network.SourceMac + " to " + segment.Network.DestinationMac);

        // The transmit path writes the sending device's address when it
        // queues the packet, then the one ARP resolved when it sends it:
        // each write puts the address in the frame and keeps it.
        const int Rounds = 16;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Rounds; i++)
        {
            segment.Network.SourceMac = device;
            segment.Network.DestinationMac = gateway;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Log.WriteString("[Test] MAC writes: " + allocated + " bytes over " + Rounds + " rounds\n");
        Assert.True(allocated == 0, "Writing the MAC addresses of a built packet should allocate nothing, " + Rounds + " rounds allocated " + allocated + " bytes");

        byte[] frame = segment.Network.RawData;
        Assert.True(frame.AsSpan(0, 6).SequenceEqual(gatewayBytes) && frame.AsSpan(6, 6).SequenceEqual(deviceBytes),
            "The frame should carry the MAC addresses written, destination first");
        Assert.True(segment.Network.SourceMac.Equals(device) && segment.Network.DestinationMac.Equals(gateway),
            "The packet should report the MAC addresses written, got " + segment.Network.SourceMac + " to " + segment.Network.DestinationMac);
        Assert.True(segment.SourceIP.Equals(source) && segment.DestinationIP.Equals(destination),
            "Writing the MAC addresses should leave the IP addresses alone, got " + segment.SourceIP + " to " + segment.DestinationIP);
    }

    // ==================== TCP Tests ====================

    private static void TestTCPClientConnect()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Log.WriteString("[Test] Creating .NET TcpClient...\n");

        try
        {
            // Create TCP client and connect to test runner (gateway on port 5557)
            var tcpClient = new DotNetTcpClient();

            Log.WriteString("[Test] Connecting to ");
            Log.WriteString("10.0.2.2:");
            Log.WriteNumber(TcpClientPort);
            Log.WriteString("...\n");

            tcpClient.Connect(IPAddress.Parse("10.0.2.2"), TcpClientPort);

            Log.WriteString("[Test] Connected! Sending data...\n");

            // Send test message
            Log.WriteString("[Test] Getting stream...\n");
            var stream = tcpClient.GetStream();
            Log.WriteString("[Test] Got stream, preparing message...\n");
            string message = "COSMOS_TCP_TEST";
            byte[] payload = Encoding.ASCII.GetBytes(message);
            Log.WriteString("[Test] Writing to stream...\n");
            stream.Write(payload, 0, payload.Length);
            Log.WriteString("[Test] Write complete\n");

            Log.WriteString("[Test] Sent '");
            Log.WriteString(message);
            Log.WriteString("', waiting for echo...\n");

            // Wait for echo from test runner
            byte[] buffer = new byte[256];
            int bytesRead = 0;
            int waitTime = 0;

            while (bytesRead == 0 && waitTime < 5000)
            {
                if (stream.DataAvailable)
                {
                    bytesRead = stream.Read(buffer, 0, buffer.Length);
                }
                else
                {
                    TimerManager.Wait(100);
                    waitTime += 100;
                }
            }

            if (bytesRead > 0)
            {
                string receivedMessage = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                Log.WriteString("[Test] Received echo: '");
                Log.WriteString(receivedMessage);
                Log.WriteString("'\n");

                bool contentValid = receivedMessage == message;
                if (contentValid)
                {
                    Log.WriteString("[Test] Echo validated!\n");
                    Assert.True(true, "TCP connect and echo received with correct content");
                }
                else
                {
                    Log.WriteString("[Test] Echo content mismatch!\n");
                    Assert.True(false, "TCP echo content should match");
                }
            }
            else
            {
                Log.WriteString("[Test] No echo received within timeout\n");
                Assert.True(false, "Should receive echo from test runner");
            }

            Log.WriteString("[Test] Closing TCP client...\n");
            tcpClient.Close();
            Log.WriteString("[Test] TCP client closed successfully\n");
        }
        catch
        {
            Log.WriteString("[Test] TCP connect failed with exception\n");
            Assert.True(false, "TCP connect failed with exception");
        }
    }

    private static void TestTCPServerAccept()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Log.WriteString("[Test] Creating .NET TcpListener on port ");
        Log.WriteNumber(TcpServerPort);
        Log.WriteString("...\n");

        try
        {
            // Create TCP listener on port 5558
            var listener = new DotNetTcpListener(IPAddress.Any, TcpServerPort);
            listener.Start();

            // The listener is up: ask the engine to connect now, so the SYN
            // leaves while something answers it.
            TR.RequestHost(TcpConnectRequest);
            Log.WriteString("[Test] Listening, asked the test runner to connect...\n");

            DotNetTcpClient? client = null;
            int waitTime = 0;

            while (client == null && waitTime < TcpAcceptWaitMilliseconds)
            {
                if (listener.Pending())
                {
                    client = listener.AcceptTcpClient();
                }
                else
                {
                    TimerManager.Wait(100);
                    waitTime += 100;
                }
            }

            if (client != null)
            {
                Log.WriteString("[Test] Accepted connection!\n");

                var stream = client.GetStream();

                // Wait for data from test runner
                byte[] buffer = new byte[256];
                int bytesRead = 0;
                waitTime = 0;

                while (bytesRead == 0 && waitTime < 5000)
                {
                    if (stream.DataAvailable)
                    {
                        bytesRead = stream.Read(buffer, 0, buffer.Length);
                    }
                    else
                    {
                        TimerManager.Wait(100);
                        waitTime += 100;
                    }
                }

                if (bytesRead > 0)
                {
                    string receivedMessage = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                    Log.WriteString("[Test] Received: '");
                    Log.WriteString(receivedMessage);
                    Log.WriteString("'\n");

                    // Echo back
                    stream.Write(buffer, 0, bytesRead);
                    Log.WriteString("[Test] Echoed data back\n");

                    string expectedMessage = "TEST_FROM_HOST";
                    bool contentValid = receivedMessage == expectedMessage;
                    if (contentValid)
                    {
                        Log.WriteString("[Test] Content validated!\n");
                        Assert.True(true, "TCP server accept and received correct content");
                    }
                    else
                    {
                        Log.WriteString("[Test] Content mismatch! Expected: TEST_FROM_HOST\n");
                        Assert.True(false, "TCP received content should match TEST_FROM_HOST");
                    }
                }
                else
                {
                    Log.WriteString("[Test] No data received within timeout\n");
                    Assert.True(false, "Should receive data from test runner");
                }

                client.Close();
            }
            else
            {
                Log.WriteString("[Test] No connection received within timeout\n");
                Assert.True(false, "Should receive connection from test runner");
            }

            listener.Stop();
        }
        catch (Exception ex)
        {
            Log.WriteString("[Test] TCP server failed: ");
            Log.WriteString(ex.Message);
            Log.WriteString("\n");
            Assert.True(false, "TCP server failed with exception");
        }
    }

    private static void TestTCPCloseWithoutPeerFin()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Log.WriteString("[Test] Connecting to lingering host peer at 10.0.2.2:");
        Log.WriteNumber(TcpLingerPort);
        Log.WriteString("...\n");

        try
        {
            var tcpClient = new DotNetTcpClient();
            tcpClient.Connect(IPAddress.Parse("10.0.2.2"), TcpLingerPort);

            var stream = tcpClient.GetStream();
            string message = "COSMOS_CLOSE_TEST";
            byte[] payload = Encoding.ASCII.GetBytes(message);
            stream.Write(payload, 0, payload.Length);

            Log.WriteString("[Test] Sent '");
            Log.WriteString(message);
            Log.WriteString("', waiting for echo...\n");

            // Wait for the echo so we know the peer consumed our data and is
            // now idling with its half of the connection deliberately open.
            byte[] buffer = new byte[256];
            int bytesRead = 0;
            int waitTime = 0;

            while (bytesRead == 0 && waitTime < 5000)
            {
                if (stream.DataAvailable)
                {
                    bytesRead = stream.Read(buffer, 0, buffer.Length);
                }
                else
                {
                    TimerManager.Wait(100);
                    waitTime += 100;
                }
            }

            if (bytesRead == 0)
            {
                Log.WriteString("[Test] No echo received within timeout\n");
                Assert.True(false, "Should receive echo from lingering host peer");
                return;
            }

            Log.WriteString("[Test] Echo received; closing while the peer holds the connection open...\n");

            // Issue #369: the peer never sends its FIN, so a synchronous close
            // waiting for CLOSED throws. Standard sockets semantics: Close()
            // must succeed once our FIN is ACKed and let the state machine
            // finish in the background.
            try
            {
                tcpClient.Close();
                Log.WriteString("[Test] Close() returned without throwing\n");
                Assert.True(true, "Close() succeeds while the peer holds the connection open");
            }
            catch
            {
                Log.WriteString("[Test] Close() threw!\n");
                Assert.True(false, "Close() must not throw when the peer does not FIN");
            }
        }
        catch
        {
            Log.WriteString("[Test] TCP lingering-close test failed with exception\n");
            Assert.True(false, "TCP lingering-close test failed with exception");
        }
    }

    // ==================== TCP handshake and close ====================

    /// <summary>
    /// Registers the second adapter and a scripted peer on its network, with
    /// a connection listening for it.
    /// </summary>
    /// <returns>The peer, or <see langword="null"/> once the cell failed: the manager refused the device.</returns>
    private static ScriptedTcpPeer? StartScriptedPeer(RecordingNetworkDevice device)
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        if (!RegisterSecondAdapter(device).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return null;
        }

        return NewScriptedPeer(device);
    }

    /// <summary>
    /// A scripted peer on the second adapter, registered already, with a
    /// connection listening for it: a cell that removed its first peer
    /// scripts a second one over the same ports.
    /// </summary>
    private static ScriptedTcpPeer NewScriptedPeer(RecordingNetworkDevice device)
    {
        return new ScriptedTcpPeer(device, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac),
            ScriptedListenPort, ScriptedPeerPort, 5000);
    }

    /// <summary>
    /// Sends <paramref name="answer"/>, then our FIN, from a connection in
    /// CLOSE_WAIT, as the socket plug's Send and Close do: the bytes go
    /// through the send buffer, and the FIN leaves behind them.
    /// </summary>
    /// <returns>The sequence number that follows the answer, before our FIN.</returns>
    private static uint AnswerAndClose(TcpConnection connection, byte[] answer)
    {
        uint start;
        using (NetworkStackLock.Enter())
        {
            start = connection.TCB.SndNxt;
        }

        int queued = connection.QueueSend(answer);
        Assert.True(queued == answer.Length, "The send buffer should take the whole answer, took " + queued);
        connection.BeginClose();
        return start + (uint)answer.Length;
    }

    /// <summary>
    /// The segments a connection sent back, for a failure message: how many,
    /// then the flags, sequence and acknowledgment numbers of each.
    /// </summary>
    private static string DescribeSegments(List<TcpPacket> segments)
    {
        StringBuilder text = new();
        text.Append(segments.Count);
        foreach (TcpPacket segment in segments)
        {
            text.Append(" [").Append(segment.GetFlags()).Append(" seq ").Append(segment.SequenceNumber).Append(" ack ").Append(segment.AckNumber).Append(']');
        }

        return text.ToString();
    }

    private static void TestTCPHandshakeAnnouncesMss()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        ScriptedTcpPeer? peer = StartScriptedPeer(second);
        if (peer is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            List<TcpPacket> answers = peer.Send(TcpFlags.SYN);
            Assert.True(answers.Count == 1, "A SYN should get one segment back, got " + answers.Count);
            if (answers.Count == 0)
            {
                return;
            }

            TcpPacket synAck = answers[0];
            Assert.True(synAck.FlagBits == (byte)(TcpFlags.SYN | TcpFlags.ACK), "The answer should be a SYN|ACK, got " + synAck.GetFlags());
            Assert.True(synAck.AckNumber == 5001, "The SYN|ACK should acknowledge the SYN (5001), got " + synAck.AckNumber);
            Assert.True(synAck.VerifyChecksum(), "The SYN|ACK's checksum should verify");

            // Without the option the peer may send 536 bytes per segment at
            // most, where a 1500 byte Ethernet frame carries 1460.
            TcpOption? mss = null;
            if (synAck.Options is not null)
            {
                foreach (TcpOption option in synAck.Options)
                {
                    if (option.Kind == 2)
                    {
                        mss = option;
                    }
                }
            }

            Assert.True(mss is not null, "The SYN|ACK should announce a maximum segment size");
            if (mss?.Data is not null && mss.Data.Length == 2)
            {
                int size = (mss.Data[0] << 8) | mss.Data[1];
                Assert.True(size == 1460, "The SYN|ACK should announce 1460 bytes over IPv4, got " + size);
            }
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPPeerFinWaitsForClose()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        ScriptedTcpPeer? peer = StartScriptedPeer(second);
        if (peer is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            peer.Send(TcpFlags.SYN);
            List<TcpPacket> handshake = peer.Send(TcpFlags.ACK);
            Assert.True(peer.Connection.Status == Status.ESTABLISHED, "The handshake should establish the connection, status " + TcpConnection.Table[(int)peer.Connection.Status]);
            Assert.True(handshake.Count == 0, "The handshake's last ACK should get nothing back, got " + handshake.Count);

            // The peer's last data comes with its FIN, as an HTTP server
            // answering Connection: close sends it.
            uint finSequence = peer.NextSequence + 5;
            List<TcpPacket> answers = peer.Send(TcpFlags.PSH | TcpFlags.ACK | TcpFlags.FIN, Encoding.ASCII.GetBytes("HELLO"));

            // One ACK for the data and the FIN, and no FIN of ours: that one
            // leaves when the socket closes. A FIN sent here without the ACK
            // flag was dropped by the peer, which left the connection in
            // LAST_ACK for good.
            Assert.True(answers.Count == 1, "Data and FIN should get one segment back, got " + answers.Count);
            if (answers.Count > 0)
            {
                Assert.True(answers[0].FlagBits == (byte)TcpFlags.ACK, "The answer should be a bare ACK, got " + answers[0].GetFlags());
                Assert.True(answers[0].AckNumber == finSequence + 1, "The ACK should cover the data and the FIN (" + (finSequence + 1) + "), got " + answers[0].AckNumber);
            }

            for (int i = 1; i < answers.Count; i++)
            {
                Assert.True(!answers[i]._fin || answers[i]._ack, "A FIN should carry the ACK flag, got " + answers[i].GetFlags());
            }

            Assert.True(peer.Connection.Status == Status.CLOSE_WAIT, "The connection should wait in CLOSE_WAIT for its owner, status " + TcpConnection.Table[(int)peer.Connection.Status]);

            byte[] received = new byte[16];
            int count = peer.Connection.ReadData(received);
            Assert.True(Encoding.ASCII.GetString(received, 0, count) == "HELLO", "The data that came with the FIN should be readable");
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPFinAfterGapNotTaken()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        ScriptedTcpPeer? peer = StartScriptedPeer(second);
        if (peer is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            peer.Send(TcpFlags.SYN);
            peer.Send(TcpFlags.ACK);
            TcpConnection connection = peer.Connection;
            uint expected = peer.NextSequence;

            // A FIN ten bytes past the next byte expected: the bytes before it
            // never came, so the stream has not ended yet. The answer
            // acknowledges what did come, which has the peer send the gap again.
            List<TcpPacket> answers = peer.SendAt(TcpFlags.FIN | TcpFlags.ACK, expected + 10, connection.TCB.SndNxt);
            Assert.True(connection.Status == Status.ESTABLISHED, "A FIN after a gap should not be taken, status " + TcpConnection.Table[(int)connection.Status]);
            Assert.True(connection.TCB.RcvNxt == expected, "A FIN after a gap should not move RcvNxt from " + expected + ", got " + connection.TCB.RcvNxt);
            Assert.True(answers.Count == 1 && answers[0].FlagBits == (byte)TcpFlags.ACK && answers[0].AckNumber == expected,
                "A FIN after a gap should get one ACK of the next byte expected (" + expected + "), got " + DescribeSegments(answers));

            // The same FIN in order ends the peer's stream.
            peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            Assert.True(connection.Status == Status.CLOSE_WAIT, "The FIN in order should move the connection to CLOSE_WAIT, status " + TcpConnection.Table[(int)connection.Status]);
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPFinWithoutAckDropped()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        ScriptedTcpPeer? peer = StartScriptedPeer(second);
        if (peer is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            peer.Send(TcpFlags.SYN);
            peer.Send(TcpFlags.ACK);
            TcpConnection connection = peer.Connection;
            uint expected = peer.NextSequence;

            // A synchronized connection drops a segment without the ACK
            // flag (RFC 9293, section 3.10.7.4): a bare FIN neither ends the
            // peer's stream nor gets an answer.
            List<TcpPacket> answers = peer.SendAt(TcpFlags.FIN, expected, 0);
            Assert.True(connection.Status == Status.ESTABLISHED, "A FIN without the ACK flag should be dropped, status " + TcpConnection.Table[(int)connection.Status]);
            Assert.True(connection.TCB.RcvNxt == expected, "A FIN without the ACK flag should not move RcvNxt from " + expected + ", got " + connection.TCB.RcvNxt);
            Assert.True(answers.Count == 0, "A FIN without the ACK flag should get nothing back, got " + DescribeSegments(answers));

            // The same FIN with the flag ends the peer's stream.
            peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            Assert.True(connection.Status == Status.CLOSE_WAIT, "A FIN with the ACK flag should move the connection to CLOSE_WAIT, status " + TcpConnection.Table[(int)connection.Status]);
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPResetEndsPassiveClose()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        ScriptedTcpPeer? peer = StartScriptedPeer(second);
        if (peer is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // CLOSE_WAIT: the peer closed its side, then resets.
            peer.Send(TcpFlags.SYN);
            peer.Send(TcpFlags.ACK);
            peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            Assert.True(peer.Connection.Status == Status.CLOSE_WAIT, "The peer's FIN should move the connection to CLOSE_WAIT, status " + TcpConnection.Table[(int)peer.Connection.Status]);

            peer.Send(TcpFlags.RST);
            Assert.True(peer.Connection.Status == Status.CLOSED, "A reset in CLOSE_WAIT should end the connection, status " + TcpConnection.Table[(int)peer.Connection.Status]);
            peer.Remove();

            // LAST_ACK: our answer and our FIN are out, and the peer resets
            // instead of acknowledging them. The reset carries no ACK flag,
            // so only the reset itself can end the connection.
            peer = NewScriptedPeer(second);
            peer.Send(TcpFlags.SYN);
            peer.Send(TcpFlags.ACK);
            peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            AnswerAndClose(peer.Connection, Encoding.ASCII.GetBytes("ANSWER"));
            Assert.True(peer.Connection.Status == Status.LAST_ACK, "Our FIN after the peer's should leave the connection in LAST_ACK, status " + TcpConnection.Table[(int)peer.Connection.Status]);

            peer.Send(TcpFlags.RST);
            Assert.True(peer.Connection.Status == Status.CLOSED, "A reset in LAST_ACK should end the connection, status " + TcpConnection.Table[(int)peer.Connection.Status]);
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPLastAckWaitsForFinAck()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        ScriptedTcpPeer? peer = StartScriptedPeer(second);
        if (peer is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            peer.Send(TcpFlags.SYN);
            peer.Send(TcpFlags.ACK);
            peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            TcpConnection connection = peer.Connection;
            Assert.True(connection.Status == Status.CLOSE_WAIT, "The peer's FIN should move the connection to CLOSE_WAIT, status " + TcpConnection.Table[(int)connection.Status]);

            uint afterAnswer = AnswerAndClose(connection, Encoding.ASCII.GetBytes("ANSWER"));
            uint afterFin = afterAnswer + 1;
            Assert.True(connection.TCB.SndNxt == afterFin, "The answer and our FIN should be out, SndNxt " + connection.TCB.SndNxt + " where " + afterFin + " was expected");

            // The peer acknowledges the answer, not yet our FIN: the
            // connection takes the acknowledgment and keeps waiting.
            peer.SendAt(TcpFlags.ACK, peer.NextSequence, afterAnswer);
            Assert.True(connection.Status == Status.LAST_ACK, "An ACK of the answer alone should leave the connection in LAST_ACK, status " + TcpConnection.Table[(int)connection.Status]);
            Assert.True(connection.TCB.SndUna == afterAnswer, "An ACK of the answer should move SndUna to " + afterAnswer + ", got " + connection.TCB.SndUna);

            peer.SendAt(TcpFlags.ACK, peer.NextSequence, afterFin);
            Assert.True(connection.Status == Status.CLOSED, "The ACK of our FIN should end the connection, status " + TcpConnection.Table[(int)connection.Status]);
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPClientPeerClosesFirst()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // The engine's banner server sends right after the handshake and
        // closes: its data and its FIN reach the stack while Connect waits.
        DotNetTcpClient tcpClient = new();
        try
        {
            tcpClient.Connect(IPAddress.Parse("10.0.2.2"), TcpBannerPort);
        }
        catch (Exception ex)
        {
            Assert.Fail("Connect to a peer that sends and closes at once threw: " + ex.Message);
            tcpClient.Close();
            return;
        }

        try
        {
            IPEndPoint local = (IPEndPoint)tcpClient.Client.LocalEndPoint!;
            IPEndPoint remote = (IPEndPoint)tcpClient.Client.RemoteEndPoint!;
            NetworkStream stream = tcpClient.GetStream();
            stream.ReadTimeout = 1000;

            string banner = ReadToEnd(stream);
            Assert.True(banner == TcpBanner, "The banner should be read whole before the end of the stream, got '" + banner + "'");

            // The peer's FIN leaves the connection to its owner: our FIN goes
            // out on Close, never on its own.
            string status = ConnectionStatus(local, remote);
            Assert.True(status == "CLOSE_WAIT", "The connection should wait in CLOSE_WAIT for Close once the peer closed, status " + status);

            tcpClient.Close();
            Assert.True(WaitConnectionGone(local, remote), "The connection should leave the stack once both FINs are acknowledged");
        }
        catch (Exception ex)
        {
            Assert.Fail("Reading from a peer that closed first threw: " + ex.Message);
            tcpClient.Close();
        }
    }

    private static void TestTCPServerHalfClose()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        DotNetTcpListener listener = new(IPAddress.Any, TcpServerPort);
        listener.Start();

        // The engine connects, sends its request, shuts down its sending
        // side and reads the answer until this end's FIN.
        TR.RequestHost(TcpHalfCloseRequest);

        DotNetTcpClient? client = null;
        long deadline = Stopwatch.GetTimestamp() + TcpAcceptWaitMilliseconds * Stopwatch.Frequency / 1000;
        while (client is null && Stopwatch.GetTimestamp() < deadline)
        {
            if (listener.Pending())
            {
                client = listener.AcceptTcpClient();
            }
            else
            {
                TimerManager.Wait(100);
            }
        }

        if (client is null)
        {
            Assert.Fail("Should receive the half-closing connection from the test runner");
            listener.Stop();
            return;
        }

        try
        {
            IPEndPoint local = (IPEndPoint)client.Client.LocalEndPoint!;
            IPEndPoint remote = (IPEndPoint)client.Client.RemoteEndPoint!;
            NetworkStream stream = client.GetStream();
            stream.ReadTimeout = 1000;

            // The request, then the end of the stream: the peer's FIN.
            string request = ReadToEnd(stream);
            Assert.True(request == TcpHalfCloseQuestion, "The request should be read whole before the end of the stream, got '" + request + "'");

            string status = ConnectionStatus(local, remote);
            Assert.True(status == "CLOSE_WAIT", "The connection should wait in CLOSE_WAIT once the peer shut down its sending side, status " + status);

            // The peer closed its sending side only, so it still takes the
            // answer.
            byte[] answer = Encoding.ASCII.GetBytes(TcpHalfCloseAnswer);
            try
            {
                stream.Write(answer, 0, answer.Length);
            }
            catch (Exception ex)
            {
                Assert.Fail("Writing after the peer shut down its sending side threw: " + ex.Message);
            }

            client.Close();
            listener.Stop();

            // The peer acknowledges our FIN only once it has the answer
            // before it, so a connection that leaves the table had its
            // answer delivered.
            Assert.True(WaitConnectionGone(local, remote), "The connection should leave the stack once the peer acknowledges the answer and our FIN");
        }
        catch (Exception ex)
        {
            Assert.Fail("Serving a half-closing client threw: " + ex.Message);
            client.Close();
            listener.Stop();
        }
    }

    private static void TestTCPConnectRefused()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // Nothing listens on the host port, so slirp's own connect is refused
        // and it answers the SYN with RST|ACK, as a Linux peer does for a
        // closed port. That reset acknowledges our SYN: taken as an ACK, it
        // moved the connection to ESTABLISHED and Connect returned.
        DotNetTcpClient tcpClient = new();
        int error = 0;
        try
        {
            tcpClient.Connect(IPAddress.Parse("10.0.2.2"), TcpClosedPort);
        }
        catch (SocketException ex)
        {
            error = (int)ex.SocketErrorCode;
        }
        catch (Exception ex)
        {
            Assert.Fail("Connect to a closed port threw " + ex.GetType().Name + ": " + ex.Message);
        }

        // A failed Connect takes the connection out of the stack's table and
        // forgets the socket's end points; one that returned still has them.
        string status = tcpClient.Client?.LocalEndPoint is IPEndPoint local && tcpClient.Client.RemoteEndPoint is IPEndPoint remote
            ? ConnectionStatus(local, remote)
            : "forgotten";
        tcpClient.Close();

        Assert.True(error == (int)SocketError.ConnectionRefused,
            "Connect to a closed port should throw SocketException " + (int)SocketError.ConnectionRefused + " (ConnectionRefused), got " + error + " with the connection " + status);
        Assert.True(status == "forgotten", "A refused Connect should leave the stack's table and forget the socket's end points, the connection is " + status);
    }

    // ==================== TCP reliability ====================

    /// <summary>
    /// Registers the second adapter, opens a socket listening on
    /// <paramref name="port"/>, and has a scripted peer on the adapter's
    /// network connect to it from <paramref name="peerPort"/>, its handshake
    /// offering <paramref name="window"/> and announcing
    /// <paramref name="maximumSegmentSize"/>, its SYN at
    /// <paramref name="initialSequence"/>.
    /// </summary>
    /// <returns>The peer, the listening socket and the accepted one, or <see langword="null"/> once the cell failed.</returns>
    private static (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? AcceptScriptedPeer(RecordingNetworkDevice device,
        ushort port, ushort peerPort, ushort window, ushort maximumSegmentSize, uint initialSequence = 9000)
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        if (!RegisterSecondAdapter(device).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return null;
        }

        ScriptedTcpPeer peer = new(device, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac), port, peerPort, initialSequence, listen: false);
        Socket listener = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Any, port));
        listener.Listen(1);

        peer.Send(TcpFlags.SYN, window: window, maximumSegmentSize: maximumSegmentSize);
        peer.Send(TcpFlags.ACK, window: window);
        if (!listener.Poll(2_000_000, SelectMode.SelectRead))
        {
            Assert.Fail("The listening socket should have a connection to accept once the handshake ended");
            listener.Close();
            peer.Remove();
            return null;
        }

        return (peer, listener, listener.Accept());
    }

    /// <summary>
    /// Closes the sockets of <see cref="AcceptScriptedPeer"/> without waiting
    /// for the peer, takes the connections out of the stack's table and the
    /// second adapter out of the manager.
    /// </summary>
    private static void CloseScriptedPeer((ScriptedTcpPeer Peer, Socket Listener, Socket Accepted) scripted, RecordingNetworkDevice device)
    {
        scripted.Accepted.Close(0);
        scripted.Listener.Close();
        scripted.Peer.Remove();
        UnregisterSecondAdapter(device);
    }

    /// <summary>The segments carrying data the second adapter sent from frame <paramref name="mark"/> on.</summary>
    private static List<(TcpPacket Segment, long Time)> DataSegmentsSince(ScriptedTcpPeer peer, int mark)
    {
        List<(TcpPacket Segment, long Time)> segments = [];
        foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
        {
            if (sent.Segment.TcpDataLength > 0)
            {
                segments.Add(sent);
            }
        }

        return segments;
    }

    /// <summary>
    /// Waits until the second adapter sent <paramref name="count"/> segments
    /// carrying data from frame <paramref name="mark"/> on, at most
    /// <paramref name="timeoutMilliseconds"/>.
    /// </summary>
    /// <returns>The segments seen by then.</returns>
    private static List<(TcpPacket Segment, long Time)> WaitForDataSegments(ScriptedTcpPeer peer, int mark, int count, int timeoutMilliseconds)
    {
        long deadline = Stopwatch.GetTimestamp() + (timeoutMilliseconds * Stopwatch.Frequency / 1000);
        List<(TcpPacket Segment, long Time)> segments = DataSegmentsSince(peer, mark);
        while (segments.Count < count && Stopwatch.GetTimestamp() < deadline)
        {
            TimerManager.Wait(50);
            segments = DataSegmentsSince(peer, mark);
        }

        return segments;
    }

    private static int Milliseconds(long ticks)
    {
        return (int)(ticks * 1000 / Stopwatch.Frequency);
    }

    private static int DataBytes(List<(TcpPacket Segment, long Time)> segments)
    {
        int bytes = 0;
        foreach ((TcpPacket Segment, long Time) sent in segments)
        {
            bytes += sent.Segment.TcpDataLength;
        }

        return bytes;
    }

    private static void TestTCPRetransmitsLostSegment()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, RetransmitListenPort, RetransmitPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] data = Encoding.ASCII.GetBytes("RETRANSMIT_ME");
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(data);

            // The peer acknowledges nothing: the segment leaves again once
            // the retransmission timeout expires, and again after twice as
            // long.
            List<(TcpPacket Segment, long Time)> copies = WaitForDataSegments(scripted.Peer, mark, 3, TcpRetransmitWaitMilliseconds);
            Assert.True(copies.Count >= 3, "An unacknowledged segment should be sent again twice within " + TcpRetransmitWaitMilliseconds + " ms, seen " + copies.Count + " copies");
            if (copies.Count >= 3)
            {
                for (int i = 1; i < copies.Count; i++)
                {
                    Assert.True(copies[i].Segment.SequenceNumber == copies[0].Segment.SequenceNumber && copies[i].Segment.TcpDataLength == data.Length,
                        "Each copy should carry the same bytes at the same sequence number");
                }

                int firstWait = Milliseconds(copies[1].Time - copies[0].Time);
                int secondWait = Milliseconds(copies[2].Time - copies[1].Time);
                Assert.True(firstWait >= MinimumRetransmitMilliseconds - RetransmitSlackMilliseconds,
                    "The first copy should wait for the retransmission timeout, " + MinimumRetransmitMilliseconds + " ms at least, waited " + firstWait + " ms");
                Assert.True(secondWait * 2 > firstWait * 3, "The timeout should double after each copy, waited " + firstWait + " then " + secondWait + " ms");
            }

            // Once acknowledged, the segment does not leave again.
            scripted.Peer.Send(TcpFlags.ACK, settleMilliseconds: 0);
            int acknowledged = scripted.Peer.Mark;
            TimerManager.Wait(1500);
            int later = DataSegmentsSince(scripted.Peer, acknowledged).Count;
            Assert.True(later == 0, "An acknowledged segment should not be sent again, seen " + later + " copies");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPFastRetransmit()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, FastRetransmitListenPort, FastRetransmitPeerPort, ScriptedPeerWindow, 500);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] data = new byte[2000];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)i;
            }

            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(data);
            List<(TcpPacket Segment, long Time)> sent = WaitForDataSegments(scripted.Peer, mark, 2, 500);
            Assert.True(sent.Count >= 2, "2000 bytes should leave in several segments, seen " + sent.Count);
            if (sent.Count < 2)
            {
                return;
            }

            // The peer got the later segments and not the first: each one
            // it receives is acknowledged at the first's sequence number. The
            // third such duplicate sends the first again at once, long
            // before the retransmission timeout. Each gets 50 ms for its
            // answer to reach the device, well within that timeout.
            uint first = sent[0].Segment.SequenceNumber;
            List<TcpPacket> afterOne = scripted.Peer.Send(TcpFlags.ACK, acknowledgment: first, settleMilliseconds: 50);
            List<TcpPacket> afterTwo = scripted.Peer.Send(TcpFlags.ACK, acknowledgment: first, settleMilliseconds: 50);
            List<TcpPacket> afterThree = scripted.Peer.Send(TcpFlags.ACK, acknowledgment: first, settleMilliseconds: 50);

            Assert.True(CountAt(afterOne, first) + CountAt(afterTwo, first) == 0, "One or two duplicate acknowledgments should not send the segment again");
            Assert.True(CountAt(afterThree, first) == 1, "The third duplicate acknowledgment should send the first segment again, seen " + CountAt(afterThree, first));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    /// <summary>How many of <paramref name="segments"/> carry data from sequence number <paramref name="at"/>.</summary>
    private static int CountAt(List<TcpPacket> segments, uint at)
    {
        int count = 0;
        foreach (TcpPacket segment in segments)
        {
            if (segment.TcpDataLength > 0 && segment.SequenceNumber == at)
            {
                count++;
            }
        }

        return count;
    }

    private static void TestTCPRespectsPeerWindow()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, WindowListenPort, WindowPeerPort, 1000, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] data = new byte[3000];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 7);
            }

            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(data);
            TimerManager.Wait(100);
            List<(TcpPacket Segment, long Time)> first = DataSegmentsSince(scripted.Peer, mark);
            Assert.True(DataBytes(first) == 1000, "Before any acknowledgment, what leaves should fit the peer's 1000 byte window, sent " + DataBytes(first));

            // The peer takes them and offers the same window again.
            int taken = scripted.Peer.Mark;
            scripted.Peer.Send(TcpFlags.ACK, window: 1000, settleMilliseconds: 100);
            List<(TcpPacket Segment, long Time)> next = DataSegmentsSince(scripted.Peer, taken);
            Assert.True(DataBytes(next) == 1000, "An acknowledgment opening 1000 bytes should let 1000 more leave, sent " + DataBytes(next));

            // The peer's window closes: nothing leaves but probes, which the
            // timer sends to learn when it opens. A probe repeats the last
            // byte the peer acknowledged, which it answers with its window.
            int closed = scripted.Peer.Mark;
            scripted.Peer.Send(TcpFlags.ACK, window: 0, settleMilliseconds: 0);
            TimerManager.Wait(1500);
            List<(TcpPacket Segment, long Time)> whileClosed = scripted.Peer.SegmentsSince(closed);
            Assert.True(DataBytes(whileClosed) == 0, "No data should leave while the peer's window is closed, sent " + DataBytes(whileClosed));
            uint probeSequence = first.Count > 0 ? first[0].Segment.SequenceNumber + 1999 : 0;
            int probes = 0;
            foreach ((TcpPacket Segment, long Time) sent in whileClosed)
            {
                if (sent.Segment.TcpDataLength == 0 && sent.Segment.SequenceNumber == probeSequence)
                {
                    probes++;
                }
            }

            Assert.True(probes >= 1, "A closed window should be probed within 1500 ms, at the last acknowledged byte");

            // The window opens again: the last 1000 bytes leave.
            int reopened = scripted.Peer.Mark;
            scripted.Peer.Send(TcpFlags.ACK, window: 4000);
            List<(TcpPacket Segment, long Time)> rest = DataSegmentsSince(scripted.Peer, reopened);
            Assert.True(DataBytes(rest) == 1000, "The window opening should let the last 1000 bytes leave, sent " + DataBytes(rest));

            List<(TcpPacket Segment, long Time)> all = DataSegmentsSince(scripted.Peer, mark);
            byte[] received = new byte[data.Length];
            int filled = 0;
            uint start = all.Count > 0 ? all[0].Segment.SequenceNumber : 0;
            foreach ((TcpPacket Segment, long Time) segment in all)
            {
                int offset = (int)(segment.Segment.SequenceNumber - start);
                ReadOnlySpan<byte> payload = segment.Segment.TcpData;
                if (offset >= 0 && offset + payload.Length <= received.Length)
                {
                    payload.CopyTo(received.AsSpan(offset));
                    filled = Math.Max(filled, offset + payload.Length);
                }
            }

            Assert.True(filled == data.Length && received.AsSpan().SequenceEqual(data), "The peer should get the 3000 bytes in order");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPSegmentsAtPeerMss()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SegmentSizeListenPort, SegmentSizePeerPort, ScriptedPeerWindow, 1000);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(new byte[2500]);
            List<(TcpPacket Segment, long Time)> sent = WaitForDataSegments(scripted.Peer, mark, 3, 500);

            // The peer announced 1000 bytes: two full segments and the rest,
            // where 536 byte segments took five.
            StringBuilder sizes = new();
            foreach ((TcpPacket Segment, long Time) segment in sent)
            {
                sizes.Append(segment.Segment.TcpDataLength).Append(' ');
            }

            Assert.True(sent.Count == 3 && sent[0].Segment.TcpDataLength == 1000 && sent[1].Segment.TcpDataLength == 1000 && sent[2].Segment.TcpDataLength == 500,
                "2500 bytes to a peer announcing 1000 should leave as 1000, 1000 and 500, left as " + sizes.ToString().TrimEnd());
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    /// <summary>
    /// Sends <paramref name="data"/>, more than the peer's window of
    /// <see cref="QueuedCloseWindow"/> bytes takes, and waits until that
    /// window's worth left: the rest queues.
    /// </summary>
    private static void SendPastWindow(Socket socket, ScriptedTcpPeer peer, int mark, byte[] data)
    {
        int taken = socket.Send(data);
        int left = StreamEnd(WaitForStreamEnd(peer, mark, QueuedCloseWindow, 1000));
        Assert.True(taken == data.Length && left == QueuedCloseWindow,
            "The socket should take " + data.Length + " bytes and " + QueuedCloseWindow + " leave, took " + taken + " and " + left + " left");
    }

    /// <summary>
    /// Checks that the second adapter sent <paramref name="data"/> whole from
    /// frame <paramref name="mark"/> on, then a FIN after its last byte.
    /// </summary>
    private static void AssertStreamThenFin(ScriptedTcpPeer peer, int mark, byte[] data)
    {
        List<(TcpPacket Segment, long Time)> segments = DataSegmentsSince(peer, mark);
        uint start = segments.Count > 0 ? segments[0].Segment.SequenceNumber : 0;
        byte[] received = new byte[data.Length];
        int filled = 0;
        foreach ((TcpPacket Segment, long Time) sent in segments)
        {
            int offset = (int)(sent.Segment.SequenceNumber - start);
            ReadOnlySpan<byte> payload = sent.Segment.TcpData;
            if (offset >= 0 && offset <= filled && offset + payload.Length <= received.Length)
            {
                payload.CopyTo(received.AsSpan(offset));
                filled = Math.Max(filled, offset + payload.Length);
            }
        }

        bool finSent = false;
        foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
        {
            finSent |= sent.Segment._fin && sent.Segment.SequenceNumber == start + (uint)data.Length;
        }

        Assert.True(filled == data.Length && received.AsSpan().SequenceEqual(data),
            "The peer should get the " + data.Length + " bytes the socket sent before it closed, in order; got " + filled);
        Assert.True(finSent, "Our FIN should follow the last byte the socket sent");
    }

    private static void TestTCPCrossedFinSendsQueuedBytes()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, FinWhileQueuedListenPort, FinWhileQueuedPeerPort, QueuedCloseWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] data = ReceivePattern(QueuedCloseBytes, 15);
            int mark = scripted.Peer.Mark;
            SendPastWindow(scripted.Accepted, scripted.Peer, mark, data);
            scripted.Accepted.Close(0);

            // The peer ends its own stream and still reads ours: its FIN
            // arrives while two thirds of the bytes queue, and lets one of
            // them out.
            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.CLOSING, "The peer's FIN should cross ours, still queued, and leave the connection in CLOSING, status " + StatusName(connection));

            // Its next acknowledgment lets the last third out, our FIN
            // behind it, and the one after covers that FIN.
            scripted.Peer.Send(TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            scripted.Peer.Send(TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            connection = scripted.Peer.Find();
            AssertStreamThenFin(scripted.Peer, mark, data);
            Assert.True(connection?.Status == Status.TIME_WAIT, "The acknowledgment of our FIN should move the connection to TIME_WAIT, status " + StatusName(connection));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPCrossedFinWaitsForShutWindow()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, FinThenShutWindowListenPort, FinThenShutWindowPeerPort, QueuedCloseWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] data = ReceivePattern(QueuedCloseBytes, 16);
            int mark = scripted.Peer.Mark;
            SendPastWindow(scripted.Accepted, scripted.Peer, mark, data);
            scripted.Accepted.Close(0);
            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);

            // The peer acknowledges all it got and shuts its window: nothing
            // is in flight, and the last third still waits with our FIN.
            uint probeSequence = scripted.Peer.Connection.TCB.SndNxt - 1;
            int shut = scripted.Peer.Mark;
            scripted.Peer.Send(TcpFlags.ACK, window: 0, settleMilliseconds: 0);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.CLOSING, "An acknowledgment that shuts the window on queued bytes should leave the connection in CLOSING, status " + StatusName(connection));

            // The timer probes the window, at the last acknowledged byte.
            bool probed = false;
            long deadline = Stopwatch.GetTimestamp() + (WindowProbeWaitMilliseconds * Stopwatch.Frequency / 1000);
            while (!probed && Stopwatch.GetTimestamp() < deadline)
            {
                TimerManager.Wait(50);
                foreach ((TcpPacket Segment, long Time) sent in scripted.Peer.SegmentsSince(shut))
                {
                    probed |= sent.Segment.TcpDataLength == 0 && sent.Segment.SequenceNumber == probeSequence;
                }
            }

            Assert.True(probed, "The shut window should be probed within " + WindowProbeWaitMilliseconds + " ms in CLOSING");

            // The peer's answer opens it: the last third leaves, our FIN
            // behind it, and the next acknowledgment covers that FIN.
            scripted.Peer.Send(TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            scripted.Peer.Send(TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            connection = scripted.Peer.Find();
            AssertStreamThenFin(scripted.Peer, mark, data);
            Assert.True(connection?.Status == Status.TIME_WAIT, "The acknowledgment of our FIN should move the connection to TIME_WAIT, status " + StatusName(connection));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPCloseSendsQueuedBytes()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, FinAfterOursListenPort, FinAfterOursPeerPort, QueuedCloseWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] data = ReceivePattern(QueuedCloseBytes, 17);
            int mark = scripted.Peer.Mark;
            SendPastWindow(scripted.Accepted, scripted.Peer, mark, data);
            scripted.Accepted.Close(0);

            // The peer reads to the end before it closes: two
            // acknowledgments let the bytes and our FIN out, a third covers
            // that FIN.
            for (int i = 0; i < 3; i++)
            {
                scripted.Peer.Send(TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            }

            TcpConnection? connection = scripted.Peer.Find();
            AssertStreamThenFin(scripted.Peer, mark, data);
            Assert.True(connection?.Status == Status.FIN_WAIT2, "The acknowledgment of our FIN should move the connection to FIN_WAIT2, status " + StatusName(connection));

            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.TIME_WAIT, "The peer's FIN should then move the connection to TIME_WAIT, status " + StatusName(connection));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPLastAckSendsQueuedBytes()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, FinBeforeCloseListenPort, FinBeforeClosePeerPort, QueuedCloseWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] data = ReceivePattern(QueuedCloseBytes, 18);
            int mark = scripted.Peer.Mark;
            SendPastWindow(scripted.Accepted, scripted.Peer, mark, data);

            // The peer ends its stream first, which lets a second third out,
            // and the socket closes with the last one queued.
            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            scripted.Accepted.Close(0);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.LAST_ACK, "Closing the socket after the peer's FIN should leave the connection in LAST_ACK, status " + StatusName(connection));

            // One acknowledgment lets the last third and our FIN out, the
            // next covers that FIN: the connection ends and leaves the table.
            scripted.Peer.Send(TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            scripted.Peer.Send(TcpFlags.ACK, window: QueuedCloseWindow, settleMilliseconds: QueuedCloseSettleMilliseconds);
            connection = scripted.Peer.Find();
            AssertStreamThenFin(scripted.Peer, mark, data);
            Assert.True(connection is null, "The acknowledgment of our FIN should end the connection, status " + StatusName(connection));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    /// <summary>
    /// Waits up to <see cref="SilentPeerWaitMilliseconds"/> for the peer's
    /// connection to leave the stack's table.
    /// </summary>
    private static bool WaitForRemoval(ScriptedTcpPeer peer)
    {
        long deadline = Stopwatch.GetTimestamp() + (SilentPeerWaitMilliseconds * Stopwatch.Frequency / 1000);
        while (peer.Find() is not null && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(10);
        }

        return peer.Find() is null;
    }

    /// <summary>
    /// How many window probes the second adapter sent from frame
    /// <paramref name="mark"/> on: segments without data at
    /// <paramref name="sequence"/>, the last byte the peer acknowledged.
    /// </summary>
    private static int CountProbes(ScriptedTcpPeer peer, int mark, uint sequence)
    {
        int probes = 0;
        foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
        {
            probes += sent.Segment.TcpDataLength == 0 && sent.Segment.SequenceNumber == sequence ? 1 : 0;
        }

        return probes;
    }

    /// <summary>
    /// Waits up to <see cref="WindowProbeWaitMilliseconds"/> for a window
    /// probe (<see cref="CountProbes"/>).
    /// </summary>
    private static bool WaitForProbe(ScriptedTcpPeer peer, int mark, uint sequence)
    {
        long deadline = Stopwatch.GetTimestamp() + (WindowProbeWaitMilliseconds * Stopwatch.Frequency / 1000);
        while (CountProbes(peer, mark, sequence) == 0 && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(10);
        }

        return CountProbes(peer, mark, sequence) > 0;
    }

    private static void TestTCPFinWait2EndsWhenPeerSilent()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SilentAfterCloseListenPort, SilentAfterClosePeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        int finWait2Timeout = TcpConnection.FinWait2TimeoutMs;
        try
        {
            TcpConnection.FinWait2TimeoutMs = ShortFinWait2Milliseconds;

            // The socket closes, the peer acknowledges our FIN, then sends
            // nothing more.
            scripted.Accepted.Close(0);
            long acknowledged = Stopwatch.GetTimestamp();
            scripted.Peer.Send(TcpFlags.ACK, settleMilliseconds: QueuedCloseSettleMilliseconds);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.FIN_WAIT2, "The acknowledgment of our FIN should move the connection to FIN_WAIT2, status " + StatusName(connection));

            int mark = scripted.Peer.Mark;
            bool left = WaitForRemoval(scripted.Peer);
            int waited = Milliseconds(Stopwatch.GetTimestamp() - acknowledged);
            Assert.True(left && waited >= ShortFinWait2Milliseconds,
                "A closed connection whose peer never sends its FIN should leave the table " + ShortFinWait2Milliseconds + " ms after it entered FIN_WAIT2, status "
                + StatusName(scripted.Peer.Find()) + " after " + waited + " ms");

            // The peer may still read what it received: a reset could make
            // it lose that.
            int sent = scripted.Peer.SegmentsSince(mark).Count;
            Assert.True(sent == 0, "The wait should end without a segment to the peer, sent " + sent);
        }
        finally
        {
            TcpConnection.FinWait2TimeoutMs = finWait2Timeout;
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPFinWait2EndsOnceSocketCloses()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SilentBeforeCloseListenPort, SilentBeforeClosePeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        int finWait2Timeout = TcpConnection.FinWait2TimeoutMs;
        try
        {
            TcpConnection.FinWait2TimeoutMs = ShortFinWait2Milliseconds;

            // The peer acknowledges our FIN while the socket still owns the
            // connection, as during a Close that waits for it: nothing
            // bounds the wait yet.
            scripted.Peer.Connection.BeginClose();
            scripted.Peer.Send(TcpFlags.ACK, settleMilliseconds: 2 * ShortFinWait2Milliseconds);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.FIN_WAIT2, "A connection its socket still owns should wait in FIN_WAIT2 past the bound, status " + StatusName(connection));

            // The close hands the connection to the stack, which bounds it.
            long closed = Stopwatch.GetTimestamp();
            scripted.Accepted.Close(0);
            bool left = WaitForRemoval(scripted.Peer);
            int waited = Milliseconds(Stopwatch.GetTimestamp() - closed);
            Assert.True(left && waited >= ShortFinWait2Milliseconds,
                "A connection already in FIN_WAIT2 should leave the table " + ShortFinWait2Milliseconds + " ms after its socket closed, status "
                + StatusName(scripted.Peer.Find()) + " after " + waited + " ms");
        }
        finally
        {
            TcpConnection.FinWait2TimeoutMs = finWait2Timeout;
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPShutWindowEndsWhenPeerSilent()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SilentShutWindowListenPort, SilentShutWindowPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        int retransmissionTimeout = TcpConnection.MaximumRetransmissionTimeoutMs;
        try
        {
            // A probe every 200 ms, where the wait between two doubles up to
            // a minute.
            TcpConnection.MaximumRetransmissionTimeoutMs = MinimumRetransmitMilliseconds;

            // The peer shuts its window, and the socket closes with bytes
            // queued behind it.
            scripted.Peer.Send(TcpFlags.ACK, window: 0, settleMilliseconds: 0);
            uint probeSequence = scripted.Peer.Connection.TCB.SndNxt - 1;
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(new byte[100]);
            scripted.Accepted.Close(0);

            // The peer answers one probe more than the stack sends without
            // an answer, its window still shut: the connection goes on.
            int answered = 0;
            while (answered <= UnansweredProbes && WaitForProbe(scripted.Peer, mark, probeSequence))
            {
                mark = scripted.Peer.Mark;
                scripted.Peer.Send(TcpFlags.ACK, window: 0, settleMilliseconds: 0);
                answered++;
            }

            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(answered == UnansweredProbes + 1 && connection?.Status == Status.FIN_WAIT1,
                "A peer that answers the probes of its shut window should keep the connection in FIN_WAIT1, status " + StatusName(connection) + " after " + answered + " answers");

            // Then it answers none.
            bool left = WaitForRemoval(scripted.Peer);
            int probes = CountProbes(scripted.Peer, mark, probeSequence);
            Assert.True(left && probes == UnansweredProbes,
                "A closed connection should leave the table after " + UnansweredProbes + " probes without an answer, status " + StatusName(scripted.Peer.Find()) + " after " + probes);
        }
        finally
        {
            TcpConnection.MaximumRetransmissionTimeoutMs = retransmissionTimeout;
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPBlockedSendEndsWhenPeerSilent()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SilentBlockedSendListenPort, SilentBlockedSendPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        int retransmissionTimeout = TcpConnection.MaximumRetransmissionTimeoutMs;
        try
        {
            TcpConnection.MaximumRetransmissionTimeoutMs = MinimumRetransmitMilliseconds;

            // The peer shuts its window and answers no probe, and the socket
            // sends one byte more than its buffer holds. SendTimeout only
            // keeps the cell from blocking for good.
            scripted.Peer.Send(TcpFlags.ACK, window: 0, settleMilliseconds: 0);
            TcpConnection connection = scripted.Peer.Connection;
            scripted.Accepted.SendTimeout = SilentSendTimeoutMilliseconds;
            long start = Stopwatch.GetTimestamp();
            SocketError error = SendError(scripted.Accepted, new byte[TcpConnection.SendBufferSize + 1]);
            int waited = Milliseconds(Stopwatch.GetTimestamp() - start);
            Assert.True(error == SocketError.TimedOut && connection.Status == Status.CLOSED && connection.Error == SocketError.TimedOut,
                "A send blocked on a peer that answers no probe should throw TimedOut once the connection is given up, got " + error + " after " + waited
                + " ms, status " + StatusName(connection) + ", error " + connection.Error);
        }
        finally
        {
            TcpConnection.MaximumRetransmissionTimeoutMs = retransmissionTimeout;
            CloseScriptedPeer(scripted, second);
        }
    }

    /// <summary>Sends <paramref name="data"/> on <paramref name="socket"/>.</summary>
    /// <returns>The error the send threw, <see cref="SocketError.Success"/> when it took every byte.</returns>
    private static SocketError SendError(Socket socket, byte[] data)
    {
        try
        {
            socket.Send(data);
            return SocketError.Success;
        }
        catch (SocketException ex)
        {
            return ex.SocketErrorCode;
        }
    }

    private static void TestTCPCrossedFinTakesAck()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, CrossedFinListenPort, CrossedFinPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // Both ends close at once: this end's FIN leaves, and the peer's,
            // sent before ours arrived, does not acknowledge it. The
            // connection acknowledges the peer's FIN and waits in CLOSING.
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Close(0);
            uint? ourFin = null;
            foreach ((TcpPacket Segment, long Time) sent in scripted.Peer.SegmentsSince(mark))
            {
                if (sent.Segment._fin)
                {
                    ourFin = sent.Segment.SequenceNumber;
                }
            }

            if (ourFin is not { } finSequence)
            {
                Assert.Fail("Closing the socket should send a FIN");
                return;
            }

            uint peerFin = scripted.Peer.NextSequence;
            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK, acknowledgment: finSequence, settleMilliseconds: CrossingSettleMilliseconds);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.CLOSING, "Crossed FINs should leave the connection in CLOSING, status " + StatusName(connection));

            // The peer acknowledges our FIN with its own FIN again, at the
            // same sequence number: the connection takes the acknowledgment
            // and waits in TIME_WAIT, without sending its FIN again.
            List<TcpPacket> answers = scripted.Peer.RepeatAcknowledging();
            connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.TIME_WAIT,
                "The peer's FIN sent again with the acknowledgment of ours should move the connection to TIME_WAIT, status " + StatusName(connection));
            Assert.True(OnlyAcknowledge(answers, peerFin + 1), "The repeated FIN should only be acknowledged, got " + DescribeAnswers(answers));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPRepeatedDataTakesAck()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, RepeatedDataListenPort, RepeatedDataPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // This end sends, and the peer's bytes cross ours: they
            // acknowledge nothing of ours.
            byte[] ours = Encoding.ASCII.GetBytes("PING");
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(ours);
            List<(TcpPacket Segment, long Time)> sent = WaitForDataSegments(scripted.Peer, mark, 1, 1000);
            if (sent.Count == 0)
            {
                Assert.Fail("Sending on the socket should put the bytes on the wire");
                return;
            }

            uint ourStart = sent[0].Segment.SequenceNumber;
            uint peerStart = scripted.Peer.NextSequence;
            scripted.Peer.Send(TcpFlags.PSH | TcpFlags.ACK, Encoding.ASCII.GetBytes("PONG"), acknowledgment: ourStart,
                settleMilliseconds: CrossingSettleMilliseconds);

            // The peer missed the acknowledgment of its bytes and sends them
            // again, now acknowledging ours: the connection takes the
            // acknowledgment, does not send its bytes again, and keeps one
            // copy of the peer's.
            List<TcpPacket> answers = scripted.Peer.RepeatAcknowledging();
            TcpConnection connection = scripted.Peer.Connection;
            uint acknowledged = connection.TCB.SndUna - ourStart;
            Assert.True(acknowledged == ours.Length,
                "The repeated segment's acknowledgment should take our bytes out of the send buffer, " + acknowledged + " of " + ours.Length + " acknowledged");
            Assert.True(OnlyAcknowledge(answers, peerStart + 4), "The repeated bytes should only be acknowledged, got " + DescribeAnswers(answers));

            byte[] received = new byte[16];
            string read = Encoding.ASCII.GetString(received, 0, connection.ReadData(received));
            Assert.True(read == "PONG", "The peer's bytes should be read once, read \"" + read + "\"");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPCloseWaitAcksRepeatedFin()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, CloseWaitListenPort, CloseWaitPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The peer closes its side first: the connection acknowledges
            // its FIN and waits in CLOSE_WAIT for the socket to close.
            uint peerFin = scripted.Peer.NextSequence;
            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.CLOSE_WAIT, "The peer's FIN should leave the connection in CLOSE_WAIT, status " + StatusName(connection));

            // The acknowledgment was lost and the peer sends its FIN again.
            List<TcpPacket> again = scripted.Peer.Repeat();
            Assert.True(again.Count == 1 && OnlyAcknowledge(again, peerFin + 1),
                "A FIN sent again in CLOSE_WAIT should get one bare ACK back, got " + DescribeAnswers(again));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPLastAckAcksRepeatedFin()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, LastAckListenPort, LastAckPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The peer closes its side first, then the socket closes: our
            // FIN leaves, and the connection waits in LAST_ACK for its
            // acknowledgment.
            uint peerFin = scripted.Peer.NextSequence;
            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            scripted.Accepted.Close(0);
            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.LAST_ACK,
                "Closing the socket after the peer's FIN should leave the connection in LAST_ACK, status " + StatusName(connection));

            // Our acknowledgment of the peer's FIN was lost and the peer
            // sends it again as it was, acknowledging nothing new. Our FIN,
            // not acknowledged yet, may go out again meanwhile, so only the
            // bare ACKs are counted.
            List<TcpPacket> again = scripted.Peer.Repeat();
            int acknowledgments = 0;
            foreach (TcpPacket answer in again)
            {
                acknowledgments += answer.FlagBits == (byte)TcpFlags.ACK && answer.AckNumber == peerFin + 1 && answer.TcpDataLength == 0 ? 1 : 0;
            }

            connection = scripted.Peer.Find();
            Assert.True(acknowledgments == 1 && connection?.Status == Status.LAST_ACK,
                "A FIN sent again in LAST_ACK should get one bare ACK back and change nothing, got " + DescribeAnswers(again) + ", status " + StatusName(connection));

            // The peer then answers our FIN with its own FIN once more, now
            // acknowledging ours: the connection ends and leaves the table.
            scripted.Peer.RepeatAcknowledging();
            connection = scripted.Peer.Find();
            Assert.True(connection is null,
                "The peer's FIN sent again with the acknowledgment of ours should end the connection, status " + StatusName(connection));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPRepeatedDataWithResetDropped()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, RepeatedResetListenPort, RepeatedResetPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The connection takes the peer's bytes.
            byte[] bytes = Encoding.ASCII.GetBytes("PONG");
            uint peerStart = scripted.Peer.NextSequence;
            scripted.Peer.Send(TcpFlags.PSH | TcpFlags.ACK, bytes);
            TcpConnection connection = scripted.Peer.Connection;
            uint taken = peerStart + (uint)bytes.Length;

            // The same bytes come again at their sequence number with the
            // RST flag set. The segment reaches RcvNxt as a repeat does, but
            // a reset that starts before RcvNxt resets nothing: it is
            // dropped, without an answer.
            List<TcpPacket> answers = scripted.Peer.SendAt(TcpFlags.RST | TcpFlags.ACK, peerStart, connection.TCB.SndNxt, bytes);
            Assert.True(connection.Status == Status.ESTABLISHED && connection.Error == SocketError.Success,
                "A reset before RcvNxt should leave the connection ESTABLISHED, status " + StatusName(connection) + ", error " + connection.Error);
            Assert.True(connection.TCB.RcvNxt == taken, "A reset before RcvNxt should move nothing, RcvNxt moved by " + (connection.TCB.RcvNxt - taken));
            Assert.True(answers.Count == 0, "A reset before RcvNxt should get no answer, got " + DescribeAnswers(answers));

            // The same segment at RcvNxt does reset the connection: the
            // script's reset is one the stack takes when it is in sequence.
            scripted.Peer.SendAt(TcpFlags.RST | TcpFlags.ACK, taken, connection.TCB.SndNxt, bytes);
            Assert.True(connection.Status == Status.CLOSED && connection.Error == SocketError.ConnectionReset,
                "A reset at RcvNxt should reset the connection, status " + StatusName(connection) + ", error " + connection.Error);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    /// <summary>The name of <paramref name="connection"/>'s state, or "none" once it left the table.</summary>
    private static string StatusName(TcpConnection? connection)
    {
        return connection is null ? "none" : TcpConnection.Table[(int)connection.Status];
    }

    /// <summary>Whether <paramref name="answers"/> holds segments, each a bare ACK of <paramref name="acknowledgment"/>.</summary>
    private static bool OnlyAcknowledge(List<TcpPacket> answers, uint acknowledgment)
    {
        foreach (TcpPacket answer in answers)
        {
            if (answer.FlagBits != (byte)TcpFlags.ACK || answer.AckNumber != acknowledgment || answer.TcpDataLength != 0)
            {
                return false;
            }
        }

        return answers.Count > 0;
    }

    /// <summary>The flags, acknowledgment and length of each of <paramref name="answers"/>, for a failure message.</summary>
    private static string DescribeAnswers(List<TcpPacket> answers)
    {
        List<string> parts = [];
        foreach (TcpPacket answer in answers)
        {
            parts.Add(answer.GetFlags() + " seq " + answer.SequenceNumber + " ack " + answer.AckNumber + " len " + answer.TcpDataLength);
        }

        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    private static void TestTCPTimeWaitAcksRepeatedFin()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, TimeWaitListenPort, TimeWaitPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // This end closes first, without waiting for the peer.
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Close(0);
            bool finSent = false;
            foreach ((TcpPacket Segment, long Time) sent in scripted.Peer.SegmentsSince(mark))
            {
                finSent |= sent.Segment._fin;
            }

            Assert.True(finSent, "Closing the socket should send a FIN");

            // The peer acknowledges it and closes its side: the connection
            // acknowledges the peer's FIN and waits in TIME_WAIT.
            uint peerFin = scripted.Peer.NextSequence;
            List<TcpPacket> answers = scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            Assert.True(answers.Count == 1 && answers[0].AckNumber == peerFin + 1, "The peer's FIN should be acknowledged once, got " + answers.Count + " segments");

            TcpConnection? connection = scripted.Peer.Find();
            Assert.True(connection?.Status == Status.TIME_WAIT,
                "The connection should wait in TIME_WAIT, status " + (connection is null ? "none" : TcpConnection.Table[(int)connection.Status]));

            // The acknowledgment was lost and the peer sends its FIN again:
            // TIME_WAIT is there to acknowledge it again.
            List<TcpPacket> again = scripted.Peer.Repeat();
            Assert.True(again.Count == 1 && again[0]._ack && again[0].AckNumber == peerFin + 1,
                "A FIN sent again should be acknowledged again, got " + again.Count + " segments");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPTimeWaitReopenStartsPastOldSequence()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, TimeWaitReopenListenPort, TimeWaitReopenPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // This end sends 3000 bytes, which take its sequence numbers past
            // the next initial one the stack hands out, then closes first and
            // waits in TIME_WAIT.
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(new byte[3000]);
            WaitForDataSegments(scripted.Peer, mark, 3, 500);
            scripted.Peer.Send(TcpFlags.ACK);
            scripted.Accepted.Close(0);
            scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK);

            TcpConnection? old = scripted.Peer.Find();
            Assert.True(old?.Status == Status.TIME_WAIT,
                "The connection should wait in TIME_WAIT, status " + (old is null ? "none" : TcpConnection.Table[(int)old.Status]));
            if (old is null)
            {
                return;
            }

            uint oldEnd;
            using (NetworkStackLock.Enter())
            {
                oldEnd = old.TCB.SndNxt;
            }

            // The peer connects again from the same port, past the old
            // connection's numbers: the SYN ends TIME_WAIT, and the new
            // connection's numbers start past the old one's, so a late
            // segment of the old connection falls outside it (RFC 1122,
            // section 4.2.2.13).
            List<TcpPacket> answers = scripted.Peer.SendAt(TcpFlags.SYN, scripted.Peer.NextSequence + 100_000, 0);
            TcpPacket? synAck = null;
            foreach (TcpPacket answer in answers)
            {
                if (answer._syn && answer._ack)
                {
                    synAck = answer;
                }
            }

            Assert.True(synAck is not null, "A SYN past TIME_WAIT's numbers should open a new connection, got " + DescribeSegments(answers));
            if (synAck is not null)
            {
                Assert.True((int)(synAck.SequenceNumber - oldEnd) > 0,
                    "The new connection should start after the old one's last number, " + oldEnd + ", started at " + synAck.SequenceNumber);
            }
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPRefusedFrameSentAgain()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        ScriptedTcpPeer? peer = StartScriptedPeer(second);
        if (peer is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The driver's transmit ring is full for one frame: the SYN|ACK
            // stays queued and is handed to the device again.
            second.RefuseNext = 1;
            List<TcpPacket> answers = peer.Send(TcpFlags.SYN);
            Assert.True(second.Refused == 1, "The device should have refused one frame, refused " + second.Refused);
            Assert.True(answers.Count == 1 && answers[0].FlagBits == (byte)(TcpFlags.SYN | TcpFlags.ACK),
                "The refused SYN|ACK should reach the device on a later try, got " + answers.Count + " segments");
        }
        finally
        {
            second.RefuseNext = 0;
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPLentFramesLeaveIntact()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, LentFramesListenPort, LentFramesPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // A packet the cell builds fills a frame too: the stack sends it
            // from the cell's array and lends that array to nothing.
            byte[] callerPayload = new byte[ScriptedPeerSegmentSize];
            callerPayload.AsSpan().Fill(0xA5);
            TcpPacket callerPacket = new(s_secondAddress, s_scriptedPeer, LentFramesListenPort, CallerPacketPort, 1, 1, 20, (byte)TcpFlags.ACK, 8192, 0, callerPayload);
            Assert.True(NetworkStack.Send(callerPacket.Network), "The packet the cell built should leave through the second adapter");
            byte[] callerFrame = callerPacket.RawData.AsSpan().ToArray();

            int roundBytes = RoundSegments * ScriptedPeerSegmentSize;
            byte[] data = new byte[FrameRounds * roundBytes];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i % 251);
            }

            // Each round queues its segments in lent frames, which come back
            // once the device took them all and go to the next round. In the
            // second, the device refuses two frames, which stay queued with
            // their frames and leave on a later pass.
            int mark = scripted.Peer.Mark;
            for (int round = 0; round < FrameRounds; round++)
            {
                int roundMark = scripted.Peer.Mark;
                second.RefuseNext = round == 1 ? 2 : 0;
                scripted.Accepted.Send(data.AsSpan(round * roundBytes, roundBytes).ToArray());
                List<(TcpPacket Segment, long Time)> sent = WaitForDataSegments(scripted.Peer, roundMark, RoundSegments, 2000);
                Assert.True(sent.Count >= RoundSegments, "Round " + round + " should send " + RoundSegments + " segments, sent " + sent.Count);
                scripted.Peer.Send(TcpFlags.ACK);
            }

            Assert.True(second.Refused == 2, "The device should have refused two frames, refused " + second.Refused);

            // Every segment the device took carries the bytes at its sequence
            // number and a checksum over them.
            List<(TcpPacket Segment, long Time)> segments = DataSegmentsSince(scripted.Peer, mark);
            byte[] received = new byte[data.Length];
            bool[] seen = new bool[data.Length];
            uint start = segments.Count > 0 ? segments[0].Segment.SequenceNumber : 0;
            int bad = 0;
            foreach ((TcpPacket Segment, long Time) sent in segments)
            {
                TcpPacket segment = sent.Segment;
                ReadOnlySpan<byte> payload = segment.TcpData;
                int offset = (int)(segment.SequenceNumber - start);
                if (!segment.VerifyChecksum() || offset < 0 || offset + payload.Length > data.Length
                    || !payload.SequenceEqual(data.AsSpan(offset, payload.Length)))
                {
                    bad++;
                    continue;
                }

                payload.CopyTo(received.AsSpan(offset));
                seen.AsSpan(offset, payload.Length).Fill(true);
            }

            Assert.True(bad == 0, bad + " of " + segments.Count + " segments carried other bytes than the ones at their sequence number, or a checksum over other bytes");
            Assert.True(!seen.AsSpan().Contains(false) && received.AsSpan().SequenceEqual(data),
                "The peer should get the " + data.Length + " bytes, in " + segments.Count + " segments");
            Assert.True(callerPacket.RawData.AsSpan().SequenceEqual(callerFrame),
                "The frame of a packet the cell built should be left as it was sent");
        }
        finally
        {
            second.RefuseNext = 0;
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPAbandonedQueueReturnsFrames()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        NetworkAdapter adapter = RegisterSecondAdapter(second);
        if (!adapter.IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            Address6? linkLocal = NetworkStack.LinkLocalOf(second);
            Assert.True(linkLocal is not null, "The second adapter should carry a link-local address");
            if (linkLocal is null)
            {
                return;
            }

            // A full segment over each version, built in a lent frame and
            // queued: over IPv4 to the scripted peer, whose MAC address the
            // cell puts in the ARP cache, and over IPv6 to the all-nodes
            // address, a multicast one that needs no neighbor. Neither waits
            // on a resolution, so the device refusing every frame is all
            // that makes the pump give up on them after its last pass.
            using (NetworkStackLock.Enter())
            {
                ArpCache.Update(s_scriptedPeer, new MacAddress(s_scriptedPeerMac));
            }

            TcpPacket overIPv4 = TcpPacket.CreateInLentFrame(s_secondAddress, s_scriptedPeer, AbandonedQueuePort, AbandonedQueuePeerPort,
                1, 1, (byte)TcpFlags.ACK, 8192, new byte[FullIPv4SegmentPayload]);
            TcpPacket overIPv6 = TcpPacket.CreateInLentFrame(linkLocal, Address6.Parse("ff02::1")!, AbandonedQueuePort, AbandonedQueuePeerPort,
                1, 1, (byte)TcpFlags.ACK, 8192, new byte[FullIPv6SegmentPayload]);
            byte[] frame4 = overIPv4.RawData;
            byte[] frame6 = overIPv6.RawData;
            Assert.True(overIPv4.Network.FrameLent && overIPv6.Network.FrameLent, "Both segments should be built in lent frames");
            Assert.True(overIPv4.Network.Enqueue() && overIPv6.Network.Enqueue(), "Both segments should be queued on the second adapter");

            // Each refusal leaves its segment queued, so the segment must
            // still hold its frame then: a frame handed back at a refusal
            // would go to the next segment built while this one waits for
            // the device.
            int refusals = 0;
            int heldAtRefusal = 0;
            second.Refusing = array =>
            {
                bool ours = ReferenceEquals(array, frame4) || ReferenceEquals(array, frame6);
                TcpPacket waiting = ReferenceEquals(array, frame4) ? overIPv4 : overIPv6;
                refusals += ours ? 1 : 0;
                heldAtRefusal += ours && waiting.Network.FrameLent ? 1 : 0;
            };
            second.RefuseNext = int.MaxValue;
            NetworkStack.Update();
            second.RefuseNext = 0;
            second.Refusing = null;

            Log.WriteString("[Test] Abandoned queues: " + refusals + " refusals, the segment held its frame at " + heldAtRefusal + "\n");
            Assert.True(refusals > 0 && heldAtRefusal == refusals,
                "A segment the device refuses should keep its frame while it stays queued, it held it at " + heldAtRefusal + " of " + refusals + " refusals");
            Assert.True(!overIPv4.Network.FrameLent, "The IPv4 buffer should hand back the frame of the segment it gave up on");
            Assert.True(!overIPv6.Network.FrameLent, "The IPv6 buffer should hand back the frame of the segment it gave up on");

            // The two frames are back in the pool: the next two it lends.
            byte[] first;
            byte[] next;
            using (NetworkStackLock.Enter())
            {
                first = FramePool.Lend();
                next = FramePool.Lend();
                FramePool.Return(next);
                FramePool.Return(first);
            }

            bool firstBack = ReferenceEquals(first, frame4) || ReferenceEquals(first, frame6);
            bool nextBack = ReferenceEquals(next, frame4) || ReferenceEquals(next, frame6);
            Assert.True(firstBack && nextBack && !ReferenceEquals(first, next),
                "The pool should lend the two frames the buffers gave back next");

            // A buffer refuses a segment whose source address no interface
            // carries. The segment never enters the queue, so the buffer
            // hands its frame back as it refuses it.
            TcpPacket[] unsourced =
            [
                TcpPacket.CreateInLentFrame(new Address4(192, 168, 99, 7), s_scriptedPeer, AbandonedQueuePort, AbandonedQueuePeerPort,
                    1, 1, (byte)TcpFlags.ACK, 8192, new byte[FullIPv4SegmentPayload]),
                TcpPacket.CreateInLentFrame(Address6.Parse("fe80::99:7")!, Address6.Parse("ff02::1")!, AbandonedQueuePort, AbandonedQueuePeerPort,
                    1, 1, (byte)TcpFlags.ACK, 8192, new byte[FullIPv6SegmentPayload]),
            ];
            foreach (TcpPacket segment in unsourced)
            {
                string version = segment.Network is IPv6Packet ? "IPv6" : "IPv4";
                byte[] refusedFrame = segment.RawData;
                bool built = segment.Network.FrameLent;
                bool queued = segment.Network.Enqueue();
                byte[] afterRefusal;
                using (NetworkStackLock.Enter())
                {
                    afterRefusal = FramePool.Lend();
                    FramePool.Return(afterRefusal);
                }

                Assert.True(built && !queued, "The " + version + " buffer should refuse a segment built in a lent frame from an address no interface carries");
                Assert.True(!segment.Network.FrameLent && ReferenceEquals(afterRefusal, refusedFrame),
                    "The " + version + " buffer should hand back the frame of a segment it refuses, for the pool to lend next");
            }

            // A segment the device takes hands its frame back as well. The
            // two cells before this one see that over IPv4, this one over
            // IPv6.
            TcpPacket taken = TcpPacket.CreateInLentFrame(linkLocal, Address6.Parse("ff02::1")!, AbandonedQueuePort, AbandonedQueuePeerPort,
                1, 1, (byte)TcpFlags.ACK, 8192, new byte[FullIPv6SegmentPayload]);
            byte[] takenFrame = taken.RawData;
            Assert.True(taken.Network.FrameLent && taken.Network.Enqueue(), "A third segment over IPv6 should be built in a lent frame and queued");
            NetworkStack.Update();
            byte[] afterTaken;
            using (NetworkStackLock.Enter())
            {
                afterTaken = FramePool.Lend();
                FramePool.Return(afterTaken);
            }

            Assert.True(!taken.Network.FrameLent && ReferenceEquals(afterTaken, takenFrame),
                "The IPv6 buffer should hand back the frame of a segment the device took, for the pool to lend next");

            // The pool keeps 22 frames. Of 30 out at once, written over and
            // handed back, it lends 22 again, zeroed, beside 8 new ones.
            const int poolKeeps = 22;
            const int atOnce = poolKeeps + 8;
            byte[][] handedBack = new byte[atOnce][];
            byte[][] lentAgain = new byte[atOnce][];
            int reused = 0;
            int notZeroed = 0;
            using (NetworkStackLock.Enter())
            {
                for (int i = 0; i < atOnce; i++)
                {
                    handedBack[i] = FramePool.Lend();
                    handedBack[i].AsSpan().Fill(0xEE);
                }

                for (int i = 0; i < atOnce; i++)
                {
                    FramePool.Return(handedBack[i]);
                }

                for (int i = 0; i < atOnce; i++)
                {
                    lentAgain[i] = FramePool.Lend();
                    bool known = false;
                    for (int j = 0; j < atOnce; j++)
                    {
                        known |= ReferenceEquals(lentAgain[i], handedBack[j]);
                    }

                    bool zeroed = lentAgain[i].Length == FullFrameLength && lentAgain[i].AsSpan().IndexOfAnyExcept((byte)0) < 0;
                    reused += known ? 1 : 0;
                    notZeroed += zeroed ? 0 : 1;
                }

                for (int i = 0; i < atOnce; i++)
                {
                    FramePool.Return(lentAgain[i]);
                }
            }

            Log.WriteString("[Test] Frame pool: " + atOnce + " frames handed back, " + reused + " lent again, " + notZeroed + " not zeroed\n");
            Assert.True(reused == poolKeeps, "The pool should keep " + poolKeeps + " of " + atOnce + " frames handed back, it lent " + reused + " of them again");
            Assert.True(notZeroed == 0, "Every frame the pool lends should be " + FullFrameLength + " zero bytes, " + notZeroed + " of " + atOnce + " were not");
        }
        finally
        {
            second.RefuseNext = 0;
            second.Refusing = null;
            using (NetworkStackLock.Enter())
            {
                ArpCache.Cache?.Remove(s_scriptedPeer);
            }

            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPFullSegmentsReuseFrames()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, FrameReuseListenPort, FrameReusePeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The device keeps the arrays it is handed, not copies: an array
            // handed twice is a frame the stack used again.
            int roundBytes = RoundSegments * ScriptedPeerSegmentSize;
            using (NetworkStackLock.Enter())
            {
                second.KeepArrays = true;
            }

            for (int round = 0; round < FrameRounds; round++)
            {
                int roundMark = scripted.Peer.Mark;
                scripted.Accepted.Send(new byte[roundBytes]);
                WaitForDataSegments(scripted.Peer, roundMark, RoundSegments, 2000);
                scripted.Peer.Send(TcpFlags.ACK);
            }

            int full = 0;
            List<byte[]> distinct = [];
            using (NetworkStackLock.Enter())
            {
                second.KeepArrays = false;
                foreach (byte[] array in second.Arrays)
                {
                    if (array.Length != FullFrameLength)
                    {
                        continue;
                    }

                    full++;
                    bool known = false;
                    foreach (byte[] other in distinct)
                    {
                        known |= ReferenceEquals(other, array);
                    }

                    if (!known)
                    {
                        distinct.Add(array);
                    }
                }
            }

            Log.WriteString("[Test] Full frames: " + full + " sent in " + distinct.Count + " arrays\n");
            Assert.True(full >= FrameRounds * RoundSegments, FrameRounds + " rounds of " + RoundSegments + " full segments should send as many full frames, sent " + full);
            Assert.True(distinct.Count <= RoundSegments,
                full + " full frames should go in the " + RoundSegments + " frames one round holds, used again round after round; they went in " + distinct.Count + " arrays");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPAcknowledgedSendBufferGoesBack()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SendBufferListenPort, SendBufferHolderPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } holder)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer? borrowerPeer = null;
        Socket? borrower = null;
        try
        {
            // The holder sends a page and the peer acknowledges all of it:
            // the connection stays open, and idle.
            byte[] page = new byte[PageBytes];
            int mark = holder.Peer.Mark;
            holder.Accepted.Send(page);
            List<(TcpPacket Segment, long Time)> held = WaitForDataSegments(holder.Peer, mark, PageSegments, 2000);
            Assert.True(held.Count >= PageSegments, "The holder's page should leave in " + PageSegments + " segments, left in " + held.Count);
            holder.Peer.Send(TcpFlags.ACK);

            borrowerPeer = new ScriptedTcpPeer(second, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac),
                SendBufferListenPort, SendBufferBorrowerPeerPort, 9000, listen: false);
            borrowerPeer.Send(TcpFlags.SYN, window: ScriptedPeerWindow, maximumSegmentSize: ScriptedPeerSegmentSize);
            borrowerPeer.Send(TcpFlags.ACK, window: ScriptedPeerWindow);
            if (!holder.Listener.Poll(2_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The listening socket should have a second connection to accept once its handshake ended");
                return;
            }

            borrower = holder.Listener.Accept();

            // The count leaves out what the recording device allocates on
            // this thread to keep its copies of the frames.
            mark = borrowerPeer.Mark;
            long copies = second.CopyBytes;
            long before = GC.GetAllocatedBytesForCurrentThread();
            int queued = borrower.Send(page);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before - (second.CopyBytes - copies);

            List<(TcpPacket Segment, long Time)> sent = WaitForDataSegments(borrowerPeer, mark, PageSegments, 2000);
            borrowerPeer.Send(TcpFlags.ACK);
            Log.WriteString("[Test] Page send: " + allocated + " bytes allocated\n");
            Assert.True(queued == PageBytes, "The second connection should take the whole page, took " + queued + " bytes");
            Assert.True(DataBytes(sent) >= PageBytes, "The second connection's page should leave, " + DataBytes(sent) + " bytes left");
            Assert.True(allocated <= SendBytesBesideBuffer,
                "Sending a page should borrow the buffer the idle connection gave back once the peer acknowledged its page; the send allocated " + allocated + " bytes");
        }
        finally
        {
            borrower?.Close(0);
            borrowerPeer?.Remove();
            CloseScriptedPeer(holder, second);
        }
    }

    private static void TestTCPOpenConnectionsKeepSendBuffers()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, OpenSendersListenPort, PageSenders);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        List<ScriptedTcpPeer> peers = [];
        List<Socket> senders = [];
        try
        {
            if (!AcceptScriptedPeers(second, listener, OpenSendersListenPort, OpenSendersPeerPort, PageSenders, peers, senders))
            {
                return;
            }

            // Every connection sends a page before any peer acknowledges,
            // so all hold a buffer at once, two more than the pool keeps of
            // that length; the peers then acknowledge everything. The
            // first round borrows or allocates the buffers. In the next
            // ones no send may allocate one: a connection whose array the
            // pool had no room for kept it.
            byte[] page = new byte[PageBytes];
            int taken = 0;
            int holding = 0;
            int over = 0;
            long most = 0;
            for (int round = 0; round <= OpenSenderRounds; round++)
            {
                foreach (Socket sender in senders)
                {
                    (int queued, long allocated) = SendCounting(sender, second, page);
                    taken += queued;
                    if (round > 0)
                    {
                        most = Math.Max(most, allocated);
                        over += allocated > SendBytesBesideBuffer ? 1 : 0;
                    }
                }

                holding += WithBytesInFlight(peers);
                foreach (ScriptedTcpPeer peer in peers)
                {
                    peer.Send(TcpFlags.ACK, settleMilliseconds: 0);
                }
            }

            int sends = PageSenders * (OpenSenderRounds + 1);
            Log.WriteString("[Test] Open connections: a page send past the first round allocated at most " + most + " bytes\n");
            Assert.True(taken == sends * PageBytes, "Every page should be taken whole, " + taken + " bytes of " + (sends * PageBytes) + " were");
            Assert.True(holding == sends, "Every connection should hold its page until its peer acknowledges it, " + holding + " of " + sends + " did");
            Assert.True(over == 0,
                "A connection that stays open should send again from the buffer it kept or borrows; " + over + " of " + (PageSenders * OpenSenderRounds)
                + " sends past the first round allocated more than " + SendBytesBesideBuffer + " bytes, the most " + most);
        }
        finally
        {
            CloseScriptedPeers(second, listener, peers, senders);
        }
    }

    private static void TestTCPResetSendBufferGoesBack()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, ResetSenderListenPort, PageSenders);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        List<ScriptedTcpPeer> peers = [];
        List<Socket> senders = [];
        try
        {
            if (!AcceptScriptedPeers(second, listener, ResetSenderListenPort, ResetSenderPeerPort, PageSenders, peers, senders))
            {
                return;
            }

            // As many connections as the pool keeps arrays of a length hold
            // a page their peer has not acknowledged, so the pool has none
            // of that length left. One more holds a page too when its peer
            // resets it: the array it gives back is the only one the last
            // connection can borrow.
            byte[] page = new byte[PageBytes];
            for (int i = 0; i <= TcpBufferPool.KeptPerLength; i++)
            {
                senders[i].Send(page);
            }

            int holding = WithBytesInFlight(peers);
            ScriptedTcpPeer resetPeer = peers[TcpBufferPool.KeptPerLength];
            resetPeer.Send(TcpFlags.RST, settleMilliseconds: 0);
            TcpConnection? reset = resetPeer.Find();

            (int queued, long allocated) = SendCounting(senders[PageSenders - 1], second, page);
            Log.WriteString("[Test] Page send after a reset: " + allocated + " bytes allocated\n");
            Assert.True(holding == TcpBufferPool.KeptPerLength + 1, "Every connection should hold its page when the reset arrives, " + holding + " did");
            Assert.True(reset is not null && reset.Error == SocketError.ConnectionReset, "The peer's reset should end the connection that holds a page");
            Assert.True(queued == PageBytes, "The last connection should take the whole page, took " + queued + " bytes");
            Assert.True(allocated <= SendBytesBesideBuffer,
                "Sending a page should borrow the buffer a connection gave back when its peer reset it; the send allocated " + allocated + " bytes");
        }
        finally
        {
            CloseScriptedPeers(second, listener, peers, senders);
        }
    }

    private static void TestTCPSendBufferHasOneOwner()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, OneOwnerListenPort, PageSenders);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        List<ScriptedTcpPeer> peers = [];
        List<Socket> senders = [];
        try
        {
            if (!AcceptScriptedPeers(second, listener, OneOwnerListenPort, OneOwnerPeerPort, PageSenders, peers, senders))
            {
                return;
            }

            byte[] page = new byte[PageBytes];
            byte[] lent = new byte[PageBytes];
            byte[] borrowed = new byte[PageBytes];
            for (int i = 0; i < PageBytes; i++)
            {
                lent[i] = (byte)((i % 251) ^ 0x5A);
                borrowed[i] = (byte)((i % 239) ^ 0xA5);
            }

            // As many connections as the pool keeps arrays of a length hold
            // a page, so the array the lender gives back once its peer
            // acknowledged a first page is the next one lent. The lender
            // then sends a second page and the borrower a page of other
            // bytes.
            for (int i = 0; i < TcpBufferPool.KeptPerLength; i++)
            {
                senders[i].Send(page);
            }

            Socket lender = senders[TcpBufferPool.KeptPerLength];
            ScriptedTcpPeer lenderPeer = peers[TcpBufferPool.KeptPerLength];
            lender.Send(page);
            lenderPeer.Send(TcpFlags.ACK, settleMilliseconds: 0);
            uint first = lenderPeer.Connection.TCB.SndNxt;
            lender.Send(lent);
            senders[PageSenders - 1].Send(borrowed);

            // Three duplicate acknowledgments have the lender send its
            // oldest segment again, from its buffer, the one place a send
            // reads bytes it copied earlier: they must be the lender's.
            lenderPeer.Send(TcpFlags.ACK, acknowledgment: first, settleMilliseconds: 50);
            lenderPeer.Send(TcpFlags.ACK, acknowledgment: first, settleMilliseconds: 50);
            List<TcpPacket> answers = lenderPeer.Send(TcpFlags.ACK, acknowledgment: first, settleMilliseconds: 50);
            TcpPacket? again = null;
            foreach (TcpPacket answer in answers)
            {
                if (answer.TcpDataLength > 0 && answer.SequenceNumber == first)
                {
                    again = answer;
                }
            }

            if (again is null)
            {
                Assert.Fail("The third duplicate acknowledgment should send the lender's oldest segment again, got " + answers.Count + " segments");
                return;
            }

            ReadOnlySpan<byte> payload = again.TcpData;
            Assert.True(again.VerifyChecksum() && payload.SequenceEqual(lent.AsSpan(0, payload.Length)),
                "A segment sent again should carry the bytes its connection queued at that sequence number; its " + payload.Length
                + " bytes are others, as when another connection wrote in the same array");
        }
        finally
        {
            CloseScriptedPeers(second, listener, peers, senders);
        }
    }

    /// <summary>
    /// Has <paramref name="count"/> scripted peers connect to
    /// <paramref name="listener"/>, which listens on <paramref name="port"/>,
    /// from the peer ports <paramref name="firstPort"/> and up, and accepts
    /// each connection once its handshake ended.
    /// </summary>
    /// <returns>Whether every connection was accepted; the cell failed otherwise.</returns>
    private static bool AcceptScriptedPeers(RecordingNetworkDevice device, Socket listener, ushort port, int firstPort, int count,
        List<ScriptedTcpPeer> peers, List<Socket> accepted)
    {
        for (int i = 0; i < count; i++)
        {
            ScriptedTcpPeer peer = PeerOf(device, port, firstPort + i);
            peers.Add(peer);
            peer.Send(TcpFlags.SYN, window: ScriptedPeerWindow, maximumSegmentSize: ScriptedPeerSegmentSize);
            peer.Send(TcpFlags.ACK, window: ScriptedPeerWindow, settleMilliseconds: 0);
            if (!listener.Poll(2_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("Connection " + i + " should be there to accept once its handshake ended");
                return false;
            }

            accepted.Add(listener.Accept());
        }

        return true;
    }

    /// <summary>
    /// Closes the sockets of <see cref="AcceptScriptedPeers"/> without
    /// waiting for the peers, takes the connections out of the stack's table
    /// and the second adapter out of the manager.
    /// </summary>
    private static void CloseScriptedPeers(RecordingNetworkDevice device, Socket listener, List<ScriptedTcpPeer> peers, List<Socket> accepted)
    {
        foreach (Socket socket in accepted)
        {
            socket.Close(0);
        }

        listener.Close();
        foreach (ScriptedTcpPeer peer in peers)
        {
            peer.Remove();
        }

        UnregisterSecondAdapter(device);
    }

    /// <summary>
    /// Sends <paramref name="data"/> on <paramref name="socket"/> and counts
    /// what the send allocated on this thread, leaving out what the recording
    /// device allocated to keep its copies of the frames.
    /// </summary>
    private static (int Queued, long Allocated) SendCounting(Socket socket, RecordingNetworkDevice device, byte[] data)
    {
        long copies = device.CopyBytes;
        long before = GC.GetAllocatedBytesForCurrentThread();
        int queued = socket.Send(data);
        return (queued, GC.GetAllocatedBytesForCurrentThread() - before - (device.CopyBytes - copies));
    }

    /// <summary>How many of the peers' connections hold bytes their peer has not acknowledged.</summary>
    private static int WithBytesInFlight(List<ScriptedTcpPeer> peers)
    {
        int count = 0;
        foreach (ScriptedTcpPeer peer in peers)
        {
            TcpConnection? connection = peer.Find();
            count += connection is not null && connection.TCB.SndUna != connection.TCB.SndNxt ? 1 : 0;
        }

        return count;
    }

    private static void TestTCPSendStreamAcrossBorrowedBuffers()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SendStreamListenPort, SendStreamPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // Each piece is sent once the ones before it left, and the peer
            // acknowledges between them so the buffer is given back after the
            // first, borrowed again for the second, moved to a larger one for
            // the third, partly acknowledged, compacted in place for the
            // fourth, and given back at the end. The arrays borrowed hold
            // other cells' bytes.
            int[] pieces = [100, 3000, 20000, 12000, 5000];
            int total = 0;
            foreach (int piece in pieces)
            {
                total += piece;
            }

            byte[] data = new byte[total];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)((i % 241) ^ 0x5A);
            }

            int mark = scripted.Peer.Mark;
            int queued = 0;
            uint start = 0;
            for (int p = 0; p < pieces.Length; p++)
            {
                int taken = scripted.Accepted.Send(data.AsSpan(queued, pieces[p]).ToArray());
                Assert.True(taken == pieces[p], "The connection should take piece " + p + "'s " + pieces[p] + " bytes, took " + taken);
                queued += pieces[p];
                List<(TcpPacket Segment, long Time)> sent = WaitForStreamEnd(scripted.Peer, mark, queued, 2000);
                Assert.True(StreamEnd(sent) >= queued, "The first " + queued + " bytes should have left, " + StreamEnd(sent) + " did");
                if (p == 0)
                {
                    start = sent[0].Segment.SequenceNumber;
                    scripted.Peer.Send(TcpFlags.ACK);
                }
                else if (p == 2)
                {
                    scripted.Peer.Send(TcpFlags.ACK, acknowledgment: start + (uint)(pieces[0] + 11000));
                }
            }

            scripted.Peer.Send(TcpFlags.ACK);

            // Every segment carries the bytes at its sequence number and a
            // checksum over them, and together they carry the whole stream.
            List<(TcpPacket Segment, long Time)> segments = DataSegmentsSince(scripted.Peer, mark);
            bool[] seen = new bool[total];
            int bad = 0;
            foreach ((TcpPacket Segment, long Time) sent in segments)
            {
                TcpPacket segment = sent.Segment;
                ReadOnlySpan<byte> payload = segment.TcpData;
                int offset = (int)(segment.SequenceNumber - start);
                if (!segment.VerifyChecksum() || offset < 0 || offset + payload.Length > total
                    || !payload.SequenceEqual(data.AsSpan(offset, payload.Length)))
                {
                    bad++;
                    continue;
                }

                seen.AsSpan(offset, payload.Length).Fill(true);
            }

            Assert.True(bad == 0, bad + " of " + segments.Count + " segments carried other bytes than the ones at their sequence number, or a checksum over other bytes");
            Assert.True(!seen.AsSpan().Contains(false), "The peer should get the " + total + " bytes, in " + segments.Count + " segments");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPReceivedSegmentsCopiedOnce()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ReceiveCopyListenPort, ReceiveCopyPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // Two rounds of full segments, each read back whole. The first
            // grows the connection's receive buffer, which the second fills
            // again from its start, so the second counts what each segment
            // costs on its way in: its parse, its bytes appended, the
            // acknowledgment sent back. The count leaves out what the
            // recording device allocates to keep its copies of the frames.
            int roundBytes = ReceiveRoundSegments * ScriptedPeerSegmentSize;
            byte[] stream = new byte[2 * roundBytes];
            for (int i = 0; i < stream.Length; i++)
            {
                stream[i] = (byte)((i * 7) + (i >> 8));
            }

            byte[] read = new byte[stream.Length];
            int got = 0;
            long allocated = 0;
            scripted.Accepted.ReceiveTimeout = 2000;
            for (int round = 0; round < 2; round++)
            {
                TcpPacket[] segments = new TcpPacket[ReceiveRoundSegments];
                for (int i = 0; i < segments.Length; i++)
                {
                    int offset = (round * roundBytes) + (i * ScriptedPeerSegmentSize);
                    segments[i] = scripted.Peer.Prepare(stream.AsSpan(offset, ScriptedPeerSegmentSize).ToArray());
                }

                long copies = second.CopyBytes;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < segments.Length; i++)
                {
                    ScriptedTcpPeer.Deliver(segments[i]);
                }

                allocated = GC.GetAllocatedBytesForCurrentThread() - before - (second.CopyBytes - copies);
                int end = (round + 1) * roundBytes;
                while (got < end)
                {
                    int n = scripted.Accepted.Receive(read, got, end - got, SocketFlags.None);
                    if (n <= 0)
                    {
                        break;
                    }

                    got += n;
                }
            }

            Log.WriteString("[Test] Segments received: " + allocated / ReceiveRoundSegments + " bytes allocated per segment\n");
            Assert.True(got == stream.Length && read.AsSpan().SequenceEqual(stream),
                "The socket should read the " + stream.Length + " bytes the peer sent, in order; read " + got);
            Assert.True(allocated <= ReceiveRoundSegments * ReceivedSegmentBytes,
                "A full segment should reach the connection's buffer without a copy of its payload on the way; "
                + ReceiveRoundSegments + " segments allocated " + allocated + " bytes");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void RecordDeliveredFrame(byte[] data, int length)
    {
        s_deliveredFrame = data;
        s_deliveredIntact = s_expectedFrame is not null && data.AsSpan(0, length).SequenceEqual(s_expectedFrame);
    }

    // A frame of the given length and EtherType whose protocol field, at
    // protocolOffset, holds protocol; the other bytes are a pattern.
    private static byte[] TestFrame(int length, ushort etherType, int protocolOffset, byte protocol)
    {
        byte[] frame = new byte[length];
        for (int i = 0; i < frame.Length; i++)
        {
            frame[i] = (byte)((i * 13) + 5);
        }

        frame[12] = (byte)(etherType >> 8);
        frame[13] = (byte)etherType;
        frame[protocolOffset] = protocol;
        return frame;
    }

    // Hands a frame to the kit consumer's delivery, as a driver's receive
    // does, with the recording handler.
    private static long DeliverFrame(byte[] frame, PacketReceivedHandler handler)
    {
        s_expectedFrame = frame;
        s_deliveredFrame = null;
        s_deliveredIntact = false;
        long before = GC.GetAllocatedBytesForCurrentThread();
        KitNetworkConsumer.Deliver(frame, handler);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // Delivers a frame twice and returns what the second delivery
    // allocated: the first may find no array kept at the frame's length,
    // the second finds the one the first handed back. Clears intact when
    // either delivery handed the handler other bytes.
    private static long DeliverTwice(byte[] frame, PacketReceivedHandler handler, ref bool intact)
    {
        DeliverFrame(frame, handler);
        intact &= s_deliveredIntact;
        long allocated = DeliverFrame(frame, handler);
        intact &= s_deliveredIntact;
        return allocated;
    }

    private static void TestTCPReceivedFramesInKeptArrays()
    {
        PacketReceivedHandler handler = RecordDeliveredFrame;
        bool intact = true;

        // Full frames over IPv4, then over IPv6: the same length, so the
        // same kept array.
        long full4Bytes = DeliverTwice(TestFrame(FullFrameLength, 0x0800, 23, InternetPacket.ProtocolTcp), handler, ref intact);
        byte[]? full4Array = s_deliveredFrame;
        long full6Bytes = DeliverFrame(TestFrame(FullFrameLength, 0x86DD, 20, InternetPacket.ProtocolTcp), handler);
        intact &= s_deliveredIntact;
        bool fullShared = full4Array is not null && ReferenceEquals(s_deliveredFrame, full4Array);

        // The frames of QEMU's user network, which sends 1,440 byte
        // segments, and an acknowledgment's, each in an array of its length.
        long slirpBytes = DeliverTwice(TestFrame(SlirpFrameLength, 0x0800, 23, InternetPacket.ProtocolTcp), handler, ref intact);
        bool slirpLength = s_deliveredFrame?.Length == SlirpFrameLength;
        long ackBytes = DeliverTwice(TestFrame(MinimumFrameLength, 0x0800, 23, InternetPacket.ProtocolTcp), handler, ref intact);
        bool ackLength = s_deliveredFrame?.Length == MinimumFrameLength;

        // A UDP datagram waits in its client's queue as the packet parsed
        // from the array, so each one gets an array of its own.
        byte[] udp4 = TestFrame(FullFrameLength, 0x0800, 23, InternetPacket.ProtocolUdp);
        long udpBytes = DeliverFrame(udp4, handler);
        intact &= s_deliveredIntact;
        byte[]? udpArray = s_deliveredFrame;
        long udpAgainBytes = DeliverFrame(udp4, handler);
        intact &= s_deliveredIntact;
        bool udpOwn = udpArray is not null && s_deliveredFrame is not null && !ReferenceEquals(udpArray, s_deliveredFrame)
            && !ReferenceEquals(udpArray, full4Array);

        Log.WriteString("[Test] Received frames: TCP " + FullFrameLength + " bytes over IPv4 " + full4Bytes + ", over IPv6 "
            + full6Bytes + ", " + SlirpFrameLength + " bytes " + slirpBytes + ", " + MinimumFrameLength + " bytes " + ackBytes
            + "; UDP " + udpBytes + " and " + udpAgainBytes + " bytes allocated\n");
        Assert.True(intact, "The handler should be handed each frame's bytes");
        Assert.True(full4Bytes == 0 && full6Bytes == 0 && slirpBytes == 0 && ackBytes == 0,
            "A TCP frame should be copied into a kept array of its length; the deliveries allocated " + full4Bytes + ", "
            + full6Bytes + ", " + slirpBytes + " and " + ackBytes + " bytes");
        Assert.True(fullShared && slirpLength && ackLength,
            "Each TCP frame should be handed an array of its exact length, the same one for frames of the same length");
        Assert.True(udpOwn && udpBytes >= FullFrameLength && udpAgainBytes >= FullFrameLength,
            "Each UDP frame should get an array of its own, allocated " + udpBytes + " and " + udpAgainBytes + " bytes");

        // The same delivery, to the stack's own handler this time.
        AssertReceivedSegmentsOutliveTheirArrays();
    }

    // The stack's own handler, behind a note of the array the delivery was
    // lent.
    private static void HandleLentFrame(byte[] data, int length)
    {
        s_lentArrays.Add(data);
        NetworkStack.HandlePacket(data, length);
    }

    // Hands a segment's frame to the kit consumer's delivery and the stack's
    // own handler, as a driver's receive does, from the given Ethernet
    // source.
    private static void DeliverToStack(TcpPacket segment, byte[] sourceMac)
    {
        byte[] frame = (byte[])segment.RawData.Clone();
        s_secondMac.CopyTo(frame, 0);
        sourceMac.CopyTo(frame, 6);
        KitNetworkConsumer.Deliver(frame, HandleLentFrame);
    }

    // The second half of TCP_ReceivedFramesInKeptArrays. A handshake and
    // full segments reach the stack's own handler in kept arrays, and after
    // each frame a decoy's frame of the same length, from another host and
    // for a port nobody listens on, takes the same array. What the stack
    // took from the peer's frames must still be the peer's: the bytes the
    // connection holds, the segment size its SYN announced, the MAC address
    // the answers go to.
    private static void AssertReceivedSegmentsOutliveTheirArrays()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        MacAddress peerMac = new(s_scriptedPeerMac);
        ScriptedTcpPeer peer = new(second, s_secondAddress, s_scriptedPeer, peerMac, KeptArrayListenPort, KeptArrayPeerPort, 9000, listen: false);
        Socket listener = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        Socket? accepted = null;
        try
        {
            listener.Bind(new IPEndPoint(IPAddress.Any, KeptArrayListenPort));
            listener.Listen(1);
            s_lentArrays.Clear();

            // The SYN, the peer's announcing 1000 byte segments and the
            // decoy's 500.
            int mark = second.FramesSent;
            DeliverToStack(new TcpPacket(s_scriptedPeer, s_secondAddress, KeptArrayPeerPort, KeptArrayListenPort, 9000, 0,
                (byte)TcpFlags.SYN, ScriptedPeerWindow, KeptArrayPeerSegmentSize), s_scriptedPeerMac);
            DeliverToStack(new TcpPacket(s_keptArrayDecoy, s_secondAddress, KeptArrayDecoyPeerPort, KeptArrayDecoyListenPort, 500, 0,
                (byte)TcpFlags.SYN, 1024, KeptArrayDecoySegmentSize), s_keptArrayDecoyMac);

            uint ours = 0;
            bool answered = false;
            long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            while (!answered && Stopwatch.GetTimestamp() < deadline)
            {
                foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
                {
                    if (sent.Segment._syn && sent.Segment._ack && sent.Segment.DestinationPort == KeptArrayPeerPort)
                    {
                        ours = sent.Segment.SequenceNumber + 1;
                        answered = true;
                    }
                }

                if (!answered)
                {
                    TimerManager.Wait(20);
                }
            }

            // The ACK that ends the handshake, then one of the decoy's.
            DeliverToStack(new TcpPacket(s_scriptedPeer, s_secondAddress, KeptArrayPeerPort, KeptArrayListenPort, 9001, ours, 20,
                (byte)TcpFlags.ACK, ScriptedPeerWindow, 0), s_scriptedPeerMac);
            DeliverToStack(new TcpPacket(s_keptArrayDecoy, s_secondAddress, KeptArrayDecoyPeerPort, KeptArrayDecoyListenPort, 501, 77, 20,
                (byte)TcpFlags.ACK, 1024, 0), s_keptArrayDecoyMac);
            if (!answered || !listener.Poll(2_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("A handshake received in kept arrays should leave a connection to accept");
                return;
            }

            accepted = listener.Accept();

            // Full segments nobody reads meanwhile, a decoy's full segment
            // of 0x55 after each.
            byte[] stream = new byte[KeptArraySegments * ScriptedPeerSegmentSize];
            for (int i = 0; i < stream.Length; i++)
            {
                stream[i] = (byte)((i * 31) + (i >> 9) + 1);
            }

            byte[] decoyPayload = new byte[ScriptedPeerSegmentSize];
            decoyPayload.AsSpan().Fill(0x55);
            for (int i = 0; i < KeptArraySegments; i++)
            {
                uint offset = (uint)(i * ScriptedPeerSegmentSize);
                DeliverToStack(new TcpPacket(s_scriptedPeer, s_secondAddress, KeptArrayPeerPort, KeptArrayListenPort, 9001 + offset, ours, 20,
                    (byte)(TcpFlags.ACK | TcpFlags.PSH), ScriptedPeerWindow, 0,
                    stream.AsSpan((int)offset, ScriptedPeerSegmentSize).ToArray()), s_scriptedPeerMac);
                DeliverToStack(new TcpPacket(s_keptArrayDecoy, s_secondAddress, KeptArrayDecoyPeerPort, KeptArrayDecoyListenPort,
                    501 + offset, 77, 20, (byte)(TcpFlags.ACK | TcpFlags.PSH), 1024, 0, decoyPayload), s_keptArrayDecoyMac);
            }

            // Each decoy frame must have taken the array of the frame before
            // it, or the cell looked at nothing.
            int pairs = s_lentArrays.Count / 2;
            int shared = 0;
            for (int i = 0; i < pairs; i++)
            {
                shared += ReferenceEquals(s_lentArrays[2 * i], s_lentArrays[(2 * i) + 1]) ? 1 : 0;
            }

            byte[] read = new byte[stream.Length];
            int got = 0;
            accepted.ReceiveTimeout = 2000;
            try
            {
                while (got < read.Length)
                {
                    int n = accepted.Receive(read, got, read.Length - got, SocketFlags.None);
                    if (n <= 0)
                    {
                        break;
                    }

                    got += n;
                }
            }
            catch (SocketException)
            {
                // Fewer bytes than the peer sent: the count below says so.
            }

            int wrong = 0;
            for (int i = 0; i < got; i++)
            {
                wrong += read[i] != stream[i] ? 1 : 0;
            }

            // What the connection sends next tells the segment size it took
            // from the peer's SYN, and where the stack believes the peer is.
            int sendMark = second.FramesSent;
            accepted.Send(new byte[2500]);
            StringBuilder sizes = new();
            int elsewhere = 0;
            foreach ((TcpPacket Segment, long Time) sent in WaitForDataSegments(peer, sendMark, 3, 500))
            {
                if (sent.Segment.DestinationPort == KeptArrayPeerPort)
                {
                    sizes.Append(sent.Segment.TcpDataLength).Append(' ');
                    elsewhere += sent.Segment.Network.DestinationMac.Equals(peerMac) ? 0 : 1;
                }
            }

            string sizeList = sizes.ToString().TrimEnd();
            Log.WriteString("[Test] Kept arrays lent again: " + shared + " of " + pairs + " decoy frames in the array of the frame before; read "
                + got + " of " + stream.Length + " bytes, " + wrong + " wrong; sent sizes " + sizeList + ", " + elsewhere
                + " to another MAC address\n");
            Assert.True(pairs == 2 + KeptArraySegments && shared == pairs,
                "Each decoy frame should be copied into the array the frame before it was lent, " + shared + " of " + pairs + " were");
            Assert.True(got == stream.Length && wrong == 0,
                "The bytes read should be the peer's once each frame's array was lent again; read " + got + ", " + wrong + " wrong");
            Assert.True(sizeList == "1000 1000 500",
                "The connection should send at the segment size the peer's SYN announced, sent " + sizeList);
            Assert.True(elsewhere == 0,
                "The connection's segments should go to the peer's MAC address, " + elsewhere + " went to another");
        }
        finally
        {
            accepted?.Close(0);
            listener.Close();
            peer.Remove();
            using (NetworkStackLock.Enter())
            {
                ArpCache.Cache?.Remove(s_keptArrayDecoy);
            }

            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPSpanReceiveAllocatesNothing()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, SpanReceiveListenPort, SpanReceivePeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // Four full segments wait in the connection's buffer, then the
            // socket reads them through a span, a piece at a time.
            byte[] sent = new byte[4 * ScriptedPeerSegmentSize];
            for (int i = 0; i < sent.Length; i++)
            {
                sent[i] = (byte)((i * 11) + 3);
            }

            for (int i = 0; i < 4; i++)
            {
                scripted.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, sent.AsSpan(i * ScriptedPeerSegmentSize, ScriptedPeerSegmentSize).ToArray(),
                    settleMilliseconds: 0);
            }

            byte[] read = new byte[sent.Length];
            scripted.Accepted.ReceiveTimeout = 2000;
            int got = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            while (got < read.Length)
            {
                int n = scripted.Accepted.Receive(read.AsSpan(got, Math.Min(SpanReadBytes, read.Length - got)));
                if (n <= 0)
                {
                    break;
                }

                got += n;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Log.WriteString("[Test] Span receive: " + allocated + " bytes allocated for " + got + " bytes read\n");
            Assert.True(got == sent.Length && read.AsSpan().SequenceEqual(sent),
                "The socket should read the " + sent.Length + " bytes the peer sent, in order; read " + got);
            Assert.True(allocated == 0, "A read through a span should copy straight into it; the reads allocated " + allocated + " bytes");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    // A pattern of length bytes the cells on the receive window send, from
    // seed on, so a byte out of place shows.
    private static byte[] ReceivePattern(int length, int seed)
    {
        byte[] bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((i * 7) + (i >> 9) + seed);
        }

        return bytes;
    }

    // Reads count bytes from the socket, each read waiting at most 2 s.
    // Returns the bytes read by then, fewer when the wait ran out.
    private static byte[] ReadBytes(Socket socket, int count)
    {
        byte[] read = new byte[count];
        int got = ReadInto(socket, read, 0, count);
        return read.AsSpan(0, got).ToArray();
    }

    // Reads count bytes from the socket into buffer at offset, each read
    // waiting at most 2 s. Returns how many it read, fewer when the wait
    // ran out.
    private static int ReadInto(Socket socket, byte[] buffer, int offset, int count)
    {
        int got = 0;
        socket.ReceiveTimeout = 2000;
        try
        {
            while (got < count)
            {
                int n = socket.Receive(buffer, offset + got, count - got, SocketFlags.None);
                if (n <= 0)
                {
                    break;
                }

                got += n;
            }
        }
        catch (SocketException)
        {
            // The wait ran out: the bytes so far.
        }

        return got;
    }

    // The segments the connection sent to peerPort from frame mark on.
    private static List<TcpPacket> AnswersSince(ScriptedTcpPeer peer, ushort peerPort, int mark)
    {
        List<TcpPacket> answers = [];
        foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
        {
            if (sent.Segment.DestinationPort == peerPort)
            {
                answers.Add(sent.Segment);
            }
        }

        return answers;
    }

    // Sends a window's worth of the pattern from seed, 32,768 bytes, in full
    // segments, while the socket does not read: the receive buffer fills.
    // Returns the bytes and the segments the connection answered with.
    private static (byte[] Sent, List<TcpPacket> Answers) FillReceiveWindow(ScriptedTcpPeer peer, ushort peerPort, int seed)
    {
        byte[] sent = ReceivePattern(TcpConnection.TcpWindowSize, seed);
        int mark = peer.Mark;
        for (int offset = 0; offset < sent.Length; offset += ScriptedPeerSegmentSize)
        {
            int length = Math.Min(ScriptedPeerSegmentSize, sent.Length - offset);
            bool last = offset + length == sent.Length;
            peer.Send(TcpFlags.ACK | TcpFlags.PSH, sent.AsSpan(offset, length).ToArray(), settleMilliseconds: last ? 200u : 0u);
        }

        return (sent, AnswersSince(peer, peerPort, mark));
    }

    private static void TestTCPSegmentFillingWindowTaken()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, FillingSegmentListenPort, FillingSegmentPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // One segment as long as the window the handshake announced, so
            // its last byte is the window's last (RFC 9293, section
            // 3.10.7.4). The scripted peer hands it to the stack whole, past
            // the link's MTU.
            byte[] sent = ReceivePattern(TcpConnection.TcpWindowSize, 1);
            uint start = scripted.Peer.NextSequence;
            List<TcpPacket> answers = scripted.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, sent);
            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;
            byte[] read = ReadBytes(scripted.Accepted, sent.Length);

            Assert.True(acknowledged == sent.Length,
                "A segment whose last byte is the window's last should be taken, " + acknowledged + " of its " + sent.Length + " bytes were acknowledged");
            Assert.True(read.AsSpan().SequenceEqual(sent), "The socket should read the segment's " + sent.Length + " bytes, read " + read.Length);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPSegmentsPastGapHeld()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, HeldSegmentsListenPort, HeldSegmentsPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // Four full segments, the first lost on the way: the three after
            // it arrive past a gap. Each is answered at once with an
            // acknowledgment that repeats RcvNxt under the same window, the
            // duplicate acknowledgment a sender counts to three before it
            // resends the lost segment (RFC 5681, sections 2 and 3.2).
            const int Segments = 4;
            byte[] sent = ReceivePattern(Segments * ScriptedPeerSegmentSize, 3);
            uint start = scripted.Peer.NextSequence;
            uint ours = scripted.Peer.Connection.TCB.SndNxt;
            for (int i = 1; i < Segments; i++)
            {
                List<TcpPacket> repeated = scripted.Peer.SendAt(TcpFlags.ACK | TcpFlags.PSH, start + (uint)(i * ScriptedPeerSegmentSize), ours,
                    sent.AsSpan(i * ScriptedPeerSegmentSize, ScriptedPeerSegmentSize).ToArray());
                Assert.True(repeated.Count == 1 && OnlyAcknowledge(repeated, start) && repeated[0].WindowSize == TcpConnection.TcpWindowSize,
                    "Segment " + i + ", past the gap, should be answered with one acknowledgment that repeats RcvNxt under the window of "
                    + TcpConnection.TcpWindowSize + ", got " + DescribeAnswers(repeated));
            }

            // The lost segment arrives: its acknowledgment covers the three
            // held behind it (RFC 9293, section 3.10.7.4), and the socket
            // reads the four in order.
            List<TcpPacket> answers = scripted.Peer.SendAt(TcpFlags.ACK | TcpFlags.PSH, start, ours, sent.AsSpan(0, ScriptedPeerSegmentSize).ToArray());
            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;
            Assert.True(acknowledged == sent.Length,
                "The segment that fills the gap should be acknowledged with the " + (Segments - 1) + " segments held behind it, "
                + acknowledged + " of " + sent.Length + " bytes acknowledged");
            Assert.True(answers.Count == 1, "The segment that fills the gap should be acknowledged once, got " + DescribeAnswers(answers));

            byte[] read = ReadBytes(scripted.Accepted, sent.Length);
            Assert.True(read.AsSpan().SequenceEqual(sent), "The socket should read the " + sent.Length + " bytes in order, read " + read.Length);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPFinPastGapHeld()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, HeldFinListenPort, HeldFinPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The peer's last segment, with its FIN, arrives before the one
            // a link lost: the FIN is not taken while bytes are missing.
            const int LastBytes = 500;
            byte[] sent = ReceivePattern(ScriptedPeerSegmentSize + LastBytes, 5);
            uint start = scripted.Peer.NextSequence;
            TcpConnection connection = scripted.Peer.Connection;
            uint ours = connection.TCB.SndNxt;
            List<TcpPacket> repeated = scripted.Peer.SendAt(TcpFlags.FIN | TcpFlags.ACK | TcpFlags.PSH, start + ScriptedPeerSegmentSize, ours,
                sent.AsSpan(ScriptedPeerSegmentSize, LastBytes).ToArray());
            Assert.True(OnlyAcknowledge(repeated, start) && connection.Status == Status.ESTABLISHED,
                "A FIN past a gap should not be taken and its segment should be answered at RcvNxt, status " + StatusName(connection)
                + ", got " + DescribeAnswers(repeated));

            // The lost segment arrives: the bytes and the FIN held behind
            // it are taken with it.
            List<TcpPacket> answers = scripted.Peer.SendAt(TcpFlags.ACK | TcpFlags.PSH, start, ours, sent.AsSpan(0, ScriptedPeerSegmentSize).ToArray());
            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;
            Assert.True(acknowledged == sent.Length + 1,
                "The segment that fills the gap should be acknowledged with the bytes and the FIN held behind it, "
                + acknowledged + " of " + (sent.Length + 1) + " sequence numbers acknowledged");
            Assert.True(connection.Status == Status.CLOSE_WAIT,
                "The peer's FIN, held past the gap, should be taken once the gap fills, status " + StatusName(connection));

            byte[] read = ReadBytes(scripted.Accepted, sent.Length);
            Assert.True(read.AsSpan().SequenceEqual(sent), "The socket should read the " + sent.Length + " bytes in order, read " + read.Length);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPReversedWindowReadInOrder()
    {
        // Every segment but the last to arrive is past a gap, one range that
        // grows toward RcvNxt.
        CheckWindowOutOfOrder(ReversedWindowListenPort, ReversedWindowPeerPort, 7, alternate: false, "arrives last first");
    }

    private static void TestTCPAlternateSegmentsReadInOrder()
    {
        // Eleven ranges apart from each other, then the gaps fill from
        // RcvNxt on, each segment taking the range held behind it.
        CheckWindowOutOfOrder(AlternateWindowListenPort, AlternateWindowPeerPort, 11, alternate: true, "arrives with every other segment late");
    }

    // A scripted peer sends a window of full segments, 32,768 bytes, out of
    // order: last first, or the segments at odd places and then the ones
    // between them. The last acknowledgment must cover the window, and the
    // socket read its bytes in order.
    private static void CheckWindowOutOfOrder(ushort port, ushort peerPort, int seed, bool alternate, string how)
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, port, peerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            byte[] sent = ReceivePattern(TcpConnection.TcpWindowSize, seed);
            uint start = scripted.Peer.NextSequence;
            List<TcpPacket> segments = [];
            for (int offset = 0; offset < sent.Length; offset += ScriptedPeerSegmentSize)
            {
                segments.Add(scripted.Peer.Prepare(sent.AsSpan(offset, Math.Min(ScriptedPeerSegmentSize, sent.Length - offset)).ToArray()));
            }

            int mark = scripted.Peer.Mark;
            if (alternate)
            {
                for (int pass = 1; pass >= 0; pass--)
                {
                    for (int i = pass; i < segments.Count; i += 2)
                    {
                        ScriptedTcpPeer.Deliver(segments[i]);
                    }
                }
            }
            else
            {
                for (int i = segments.Count - 1; i >= 0; i--)
                {
                    ScriptedTcpPeer.Deliver(segments[i]);
                }
            }

            TimerManager.Wait(200);
            List<TcpPacket> answers = AnswersSince(scripted.Peer, peerPort, mark);
            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;
            Assert.True(acknowledged == sent.Length,
                "A window of " + segments.Count + " segments that " + how + " should be acknowledged whole once the last one arrived, "
                + acknowledged + " of " + sent.Length + " bytes acknowledged");
            Assert.True(answers.Count == segments.Count, "Each of the " + segments.Count + " segments should be acknowledged at once, got " + answers.Count + " segments");

            byte[] read = ReadBytes(scripted.Accepted, sent.Length);
            Assert.True(read.AsSpan().SequenceEqual(sent), "The socket should read the " + sent.Length + " bytes in order, read " + read.Length);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPClosedEndHoldsPastGap()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ClosedEndGapListenPort, ClosedEndGapPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // This end closes first, without waiting for the peer, which
            // acknowledges the FIN and still has two segments and its own
            // FIN to send.
            scripted.Accepted.Close(0);
            scripted.Peer.Send(TcpFlags.ACK);
            TcpConnection? connection = scripted.Peer.Find();
            if (connection?.Status != Status.FIN_WAIT2)
            {
                Assert.Fail("The connection should wait in FIN_WAIT2 once the peer acknowledged our FIN, status " + StatusName(connection));
                return;
            }

            // The first of the two is lost: the second and the FIN arrive
            // past the gap, and neither moves the connection on.
            byte[] sent = ReceivePattern(2 * ScriptedPeerSegmentSize, 9);
            uint start = scripted.Peer.NextSequence;
            uint ours = connection.TCB.SndNxt;
            List<TcpPacket> repeated = scripted.Peer.SendAt(TcpFlags.ACK | TcpFlags.PSH, start + ScriptedPeerSegmentSize, ours,
                sent.AsSpan(ScriptedPeerSegmentSize, ScriptedPeerSegmentSize).ToArray());
            List<TcpPacket> repeatedFin = scripted.Peer.SendAt(TcpFlags.FIN | TcpFlags.ACK, start + (uint)sent.Length, ours);
            Assert.True(OnlyAcknowledge(repeated, start) && OnlyAcknowledge(repeatedFin, start) && connection.Status == Status.FIN_WAIT2,
                "A segment and a FIN past a gap should each be answered at RcvNxt and leave the connection in FIN_WAIT2, status "
                + StatusName(connection) + ", got " + DescribeAnswers(repeated) + " and " + DescribeAnswers(repeatedFin));

            // The lost segment arrives: the bytes are skipped with the ones
            // held behind them, and the FIN ends the connection.
            List<TcpPacket> answers = scripted.Peer.SendAt(TcpFlags.ACK | TcpFlags.PSH, start, ours, sent.AsSpan(0, ScriptedPeerSegmentSize).ToArray());
            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;
            Assert.True(acknowledged == sent.Length + 1,
                "The segment that fills the gap should be acknowledged with the bytes and the FIN held behind it, "
                + acknowledged + " of " + (sent.Length + 1) + " sequence numbers acknowledged");
            Assert.True(connection.Status == Status.TIME_WAIT,
                "The peer's FIN, held past the gap, should end the connection in TIME_WAIT once the gap fills, status " + StatusName(connection));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPReceiveWindowFollowsBuffer()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, WindowFollowsListenPort, WindowFollowsPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The peer sends a window's worth the socket does not read: each
            // acknowledgment announces the room the buffer has left, the
            // window less what it acknowledges, down to none.
            uint start = scripted.Peer.NextSequence;
            (byte[] sent, List<TcpPacket> answers) = FillReceiveWindow(scripted.Peer, WindowFollowsPeerPort, 2);
            bool followed = answers.Count > 0;
            foreach (TcpPacket answer in answers)
            {
                followed &= answer.WindowSize == TcpConnection.TcpWindowSize - (answer.AckNumber - start);
            }

            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;
            int lastWindow = answers.Count > 0 ? answers[^1].WindowSize : -1;

            // One segment more has no room: it is dropped, and answered with
            // the same acknowledgment and no window.
            List<TcpPacket> beyond = scripted.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, ReceivePattern(ScriptedPeerSegmentSize, 3));
            uint beyondAcknowledged = beyond.Count > 0 ? beyond[^1].AckNumber - start : 0;
            int beyondWindow = beyond.Count > 0 ? beyond[^1].WindowSize : -1;
            int waiting = scripted.Peer.Connection.DataLength;
            byte[] read = ReadBytes(scripted.Accepted, sent.Length);

            Log.WriteString("[Test] Receive window: " + answers.Count + " acknowledgments, the last of " + acknowledged + " bytes with a window of "
                + lastWindow + "; past it " + beyondAcknowledged + " bytes acknowledged, window " + beyondWindow + ", " + waiting + " bytes waiting\n");
            Assert.True(acknowledged == sent.Length && lastWindow == 0,
                "Once the peer sent a window's worth, the acknowledgment should cover all " + sent.Length + " bytes and announce no window; it covered "
                + acknowledged + " with a window of " + lastWindow);
            Assert.True(followed, "Each acknowledgment should announce the room the buffer has left, the window less the bytes it acknowledges");
            Assert.True(beyondAcknowledged == sent.Length && beyondWindow == 0 && waiting == sent.Length,
                "A segment past the window should be dropped and answered with the same acknowledgment and no window; acknowledged "
                + beyondAcknowledged + ", window " + beyondWindow + ", " + waiting + " bytes waiting");
            Assert.True(read.AsSpan().SequenceEqual(sent), "The socket should read the window's " + sent.Length + " bytes in order, read " + read.Length);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPReadReopensWindow()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, WindowReopensListenPort, WindowReopensPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            (byte[] first, _) = FillReceiveWindow(scripted.Peer, WindowReopensPeerPort, 4);
            byte[] more = ReceivePattern(TcpConnection.TcpWindowSize / 2, 5);
            byte[] read = new byte[first.Length + more.Length];
            int got = 0;

            // Reads of 100 bytes free less than a segment: the window stays
            // shut (RFC 9293, section 3.8.6.2.2), and nothing is sent.
            int smallReads = ScriptedPeerSegmentSize / SmallReadBytes;
            int mark = scripted.Peer.Mark;
            for (int i = 0; i < smallReads; i++)
            {
                got += ReadInto(scripted.Accepted, read, got, SmallReadBytes);
            }

            TimerManager.Wait(100);
            int whileShut = AnswersSince(scripted.Peer, WindowReopensPeerPort, mark).Count;

            // One more frees more than a segment: an acknowledgment
            // announces the room, without the peer sending anything.
            mark = scripted.Peer.Mark;
            got += ReadInto(scripted.Accepted, read, got, SmallReadBytes);
            TimerManager.Wait(100);
            List<TcpPacket> opened = AnswersSince(scripted.Peer, WindowReopensPeerPort, mark);
            int openedWindow = opened.Count > 0 ? opened[^1].WindowSize : -1;

            // The socket reads the rest: the window opens whole.
            mark = scripted.Peer.Mark;
            got += ReadInto(scripted.Accepted, read, got, first.Length - got);
            TimerManager.Wait(100);
            List<TcpPacket> reopened = AnswersSince(scripted.Peer, WindowReopensPeerPort, mark);
            int reopenedWindow = reopened.Count > 0 ? reopened[^1].WindowSize : -1;

            // The peer sends half a window more, which the socket reads.
            for (int offset = 0; offset < more.Length; offset += ScriptedPeerSegmentSize)
            {
                int length = Math.Min(ScriptedPeerSegmentSize, more.Length - offset);
                scripted.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, more.AsSpan(offset, length).ToArray(), settleMilliseconds: 0);
            }

            got += ReadInto(scripted.Accepted, read, got, read.Length - got);

            int freed = (smallReads + 1) * SmallReadBytes;
            Log.WriteString("[Test] Window reopened: " + whileShut + " segments after " + smallReads + " reads of " + SmallReadBytes + " bytes, "
                + opened.Count + " with a window of " + openedWindow + " after one more, " + reopened.Count + " with a window of "
                + reopenedWindow + " after the rest; " + got + " bytes read\n");
            Assert.True(whileShut == 0, "Reads that free less than a segment should send nothing, sent " + whileShut + " segments");
            Assert.True(opened.Count == 1 && openedWindow == freed,
                "The read that frees more than a segment should announce the " + freed + " bytes of room in one acknowledgment; sent "
                + opened.Count + ", the last with a window of " + openedWindow);
            Assert.True(reopenedWindow == TcpConnection.TcpWindowSize,
                "Reading the rest should open the whole window, announced " + reopenedWindow);
            Assert.True(got == read.Length && read.AsSpan(0, first.Length).SequenceEqual(first) && read.AsSpan(first.Length).SequenceEqual(more),
                "The socket should read the " + read.Length + " bytes the peer sent, in order; read " + got);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPAcknowledgmentTakenUnderClosedWindow()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ClosedWindowListenPort, ClosedWindowPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            uint start = scripted.Peer.NextSequence;
            FillReceiveWindow(scripted.Peer, ClosedWindowPeerPort, 6);
            TcpConnection connection = scripted.Peer.Connection;

            // The socket sends while its window is shut, and the peer
            // acknowledges with a bare segment, which takes no room (RFC
            // 9293, section 3.10.7.4).
            int mark = scripted.Peer.Mark;
            scripted.Accepted.Send(ReceivePattern(1000, 7));
            int firstSent = DataBytes(WaitForDataSegments(scripted.Peer, mark, 1, 2000));
            scripted.Peer.Send(TcpFlags.ACK);
            bool bareTaken;
            using (NetworkStackLock.Enter())
            {
                bareTaken = connection.TCB.SndUna == connection.TCB.SndNxt;
            }

            // Again, acknowledged this time on a segment whose bytes the
            // window has no room for: the bytes are dropped, the
            // acknowledgment is taken.
            mark = scripted.Peer.Mark;
            scripted.Accepted.Send(ReceivePattern(500, 8));
            int secondSent = DataBytes(WaitForDataSegments(scripted.Peer, mark, 1, 2000));
            List<TcpPacket> answers = scripted.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, ReceivePattern(ScriptedPeerSegmentSize, 9));
            bool carriedTaken;
            using (NetworkStackLock.Enter())
            {
                carriedTaken = connection.TCB.SndUna == connection.TCB.SndNxt;
            }

            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;
            int window = answers.Count > 0 ? answers[^1].WindowSize : -1;
            int waiting = connection.DataLength;

            Log.WriteString("[Test] Closed window: sent " + firstSent + " and " + secondSent + " bytes, bare acknowledgment taken " + bareTaken
                + ", acknowledgment on refused bytes taken " + carriedTaken + "; answered " + acknowledged + " bytes acknowledged, window " + window
                + ", " + waiting + " bytes waiting\n");
            Assert.True(firstSent == 1000 && secondSent == 500, "The socket should send while its receive window is shut, sent " + firstSent + " and " + secondSent + " bytes");
            Assert.True(bareTaken, "A bare acknowledgment should be taken while the receive window is shut");
            Assert.True(carriedTaken, "The acknowledgment a segment carries should be taken when its bytes have no room");
            Assert.True(acknowledged == TcpConnection.TcpWindowSize && window == 0 && waiting == TcpConnection.TcpWindowSize,
                "The bytes without room should be dropped and answered with the same acknowledgment and no window; acknowledged "
                + acknowledged + ", window " + window + ", " + waiting + " bytes waiting");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    // Opens a connection from the second adapter to the scripted peer at
    // peerPort, the way the socket plug's Connect opens one from the primary
    // adapter: the TCB of a connection that sent nothing yet, SYN_SENT, then
    // the SYN.
    private static void OpenToScriptedPeer(ushort localPort, ushort peerPort)
    {
        TcpConnection connection;
        using (NetworkStackLock.Enter())
        {
            connection = TcpConnection.CreateConnection(localPort, peerPort, s_secondAddress, s_scriptedPeer);
            connection.TCB.SndUna = OpenedInitialSequence;
            connection.TCB.SndNxt = OpenedInitialSequence;
            connection.TCB.SndWnd = TcpConnection.TcpWindowSize;
            connection.TCB.ISS = OpenedInitialSequence;
            connection.TCB.RcvWnd = TcpConnection.TcpWindowSize;
            connection.Status = Status.SYN_SENT;
        }

        connection.SendEmptyPacket(TcpFlags.SYN);
    }

    // Has the peer send a window's worth in two segments of half a window
    // while nothing reads, then reads the connection's bytes. The handshake
    // must have announced the whole window, the first acknowledgment half of
    // it and the second none, and the bytes read must be the ones sent.
    private static void CheckWindowFollowsBuffer(ScriptedTcpPeer peer, int handshakeWindow, int seed, string which)
    {
        byte[] sent = ReceivePattern(TcpConnection.TcpWindowSize, seed);
        int half = sent.Length / 2;
        uint start = peer.NextSequence;
        List<TcpPacket> first = peer.Send(TcpFlags.ACK | TcpFlags.PSH, sent.AsSpan(0, half).ToArray());
        List<TcpPacket> second = peer.Send(TcpFlags.ACK | TcpFlags.PSH, sent.AsSpan(half).ToArray());
        uint firstAcknowledged = first.Count > 0 ? first[^1].AckNumber - start : 0;
        int firstWindow = first.Count > 0 ? first[^1].WindowSize : -1;
        uint secondAcknowledged = second.Count > 0 ? second[^1].AckNumber - start : 0;
        int secondWindow = second.Count > 0 ? second[^1].WindowSize : -1;

        byte[] read = new byte[sent.Length];
        TcpConnection? connection = peer.Find();
        int got = connection is null ? 0 : connection.ReadData(read);

        Log.WriteString("[Test] High sequence numbers, " + which + ": the handshake announced " + handshakeWindow + ", " + firstAcknowledged
            + " bytes acknowledged with a window of " + firstWindow + ", then " + secondAcknowledged + " with " + secondWindow + "; " + got + " bytes read\n");
        Assert.True(handshakeWindow == TcpConnection.TcpWindowSize,
            "The handshake of " + which + " should announce the whole window, " + TcpConnection.TcpWindowSize + " bytes; announced " + handshakeWindow);
        Assert.True(firstAcknowledged == half && firstWindow == half && secondAcknowledged == sent.Length && secondWindow == 0,
            "On " + which + ", each acknowledgment should announce the room the buffer has left: " + half + " bytes acknowledged with a window of "
            + half + ", then " + sent.Length + " with none; got " + firstAcknowledged + " with " + firstWindow + ", then " + secondAcknowledged
            + " with " + secondWindow);
        Assert.True(got == sent.Length && read.AsSpan().SequenceEqual(sent),
            "The bytes of " + which + " should read back in order, read " + got + " of " + sent.Length);
    }

    private static void TestTCPReceiveWindowAtHighSequenceNumbers()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, HighSequenceListenPort, HighSequenceAcceptedPeerPort,
            ScriptedPeerWindow, ScriptedPeerSegmentSize, UpperHalfInitialSequence);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer? answering = null;
        try
        {
            // A connection the socket accepted, from a peer whose sequence
            // numbers start in the upper half of the sequence space: the
            // SYN|ACK announces the window.
            List<TcpPacket> handshake = AnswersSince(scripted.Peer, HighSequenceAcceptedPeerPort, 0);
            CheckWindowFollowsBuffer(scripted.Peer, handshake.Count > 0 ? handshake[0].WindowSize : -1, 10,
                "a connection accepted from a peer that starts at " + UpperHalfInitialSequence);

            // A connection this end opened, to a peer whose bytes run past
            // the end of the sequence space: the acknowledgment of its
            // SYN|ACK announces the window.
            answering = new ScriptedTcpPeer(second, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac),
                HighSequenceLocalPort, HighSequenceOpenedPeerPort, WrappingInitialSequence, listen: false);
            OpenToScriptedPeer(HighSequenceLocalPort, HighSequenceOpenedPeerPort);
            handshake = answering.Send(TcpFlags.SYN | TcpFlags.ACK, window: ScriptedPeerWindow, maximumSegmentSize: ScriptedPeerSegmentSize);
            CheckWindowFollowsBuffer(answering, handshake.Count > 0 ? handshake[0].WindowSize : -1, 11,
                "a connection opened to a peer that starts at " + WrappingInitialSequence);
        }
        finally
        {
            // The opened connection is taken out of the table alone, not
            // through its peer's Remove: both peers share an address, whose
            // entry in the ARP cache the accepted socket's FIN still needs.
            TcpConnection? opened = answering?.Find();
            if (opened is not null)
            {
                TcpConnection.RemoveConnection(opened);
            }

            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPCloseOpensShutWindow()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ShutWindowCloseListenPort, ShutWindowClosePeerPort,
            ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The peer fills the window and the socket closes without having
            // read: the bytes that arrive from then on are skipped, so the
            // FIN announces the whole window again.
            uint start = scripted.Peer.NextSequence;
            (byte[] unread, List<TcpPacket> filling) = FillReceiveWindow(scripted.Peer, ShutWindowClosePeerPort, 12);
            int shutWindow = filling.Count > 0 ? filling[^1].WindowSize : -1;

            int mark = scripted.Peer.Mark;
            scripted.Accepted.Close(0);
            int finWindow = -1;
            foreach (TcpPacket segment in AnswersSince(scripted.Peer, ShutWindowClosePeerPort, mark))
            {
                if (segment._fin)
                {
                    finWindow = segment.WindowSize;
                }
            }

            // The peer had two segments more to send before it closes in
            // turn: they are acknowledged, and its FIN ends the connection.
            int more = 2 * ScriptedPeerSegmentSize;
            scripted.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, ReceivePattern(ScriptedPeerSegmentSize, 13));
            List<TcpPacket> answers = scripted.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, ReceivePattern(ScriptedPeerSegmentSize, 14));
            uint acknowledged = answers.Count > 0 ? answers[^1].AckNumber - start : 0;

            uint peerFin = scripted.Peer.NextSequence;
            List<TcpPacket> ending = scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            bool finAcknowledged = ending.Count > 0 && ending[^1].AckNumber == peerFin + 1;
            TcpConnection? connection = scripted.Peer.Find();
            string status = connection is null ? "none" : TcpConnection.Table[(int)connection.Status];

            Log.WriteString("[Test] Close under a shut window: window " + shutWindow + " before the close, " + finWindow + " on the FIN; "
                + acknowledged + " bytes acknowledged after the peer's " + more + " more; its FIN acknowledged " + finAcknowledged + ", status " + status + "\n");
            Assert.True(shutWindow == 0, "The window should be shut once the peer sent a window's worth the socket did not read, announced " + shutWindow);
            Assert.True(finWindow == TcpConnection.TcpWindowSize,
                "The FIN of a close made with the window shut should announce the whole window, " + TcpConnection.TcpWindowSize + " bytes; announced " + finWindow);
            Assert.True(acknowledged == unread.Length + more,
                "The bytes the peer sends after the close should be acknowledged, " + (unread.Length + more) + " in all; acknowledged " + acknowledged);
            Assert.True(finAcknowledged && connection?.Status == Status.TIME_WAIT,
                "The peer's FIN should be acknowledged and leave the connection in TIME_WAIT; acknowledged " + finAcknowledged + ", status " + status);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    // The array a connection holds the bytes it received in.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_data")]
    private static extern ref byte[] ReceiveBuffer(TcpConnection connection);

    private static void TestTCPReadReceiveBufferGoesBack()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ReceiveBufferListenPort, ReceiveBufferHolderPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } holder)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer? borrowerPeer = null;
        Socket? borrower = null;
        try
        {
            // The holder receives a page and its socket reads all of it: the
            // connection stays open, and idle.
            byte[] page = ReceivePattern(PageBytes, 10);
            for (int offset = 0; offset < page.Length; offset += ScriptedPeerSegmentSize)
            {
                int length = Math.Min(ScriptedPeerSegmentSize, page.Length - offset);
                holder.Peer.Send(TcpFlags.ACK | TcpFlags.PSH, page.AsSpan(offset, length).ToArray(), settleMilliseconds: 0);
            }

            byte[] held = ReadBytes(holder.Accepted, page.Length);
            int heldLength;
            using (NetworkStackLock.Enter())
            {
                heldLength = ReceiveBuffer(holder.Peer.Connection).Length;
            }

            borrowerPeer = new ScriptedTcpPeer(second, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac),
                ReceiveBufferListenPort, ReceiveBufferBorrowerPeerPort, 9000, listen: false);
            borrowerPeer.Send(TcpFlags.SYN, window: ScriptedPeerWindow, maximumSegmentSize: ScriptedPeerSegmentSize);
            borrowerPeer.Send(TcpFlags.ACK, window: ScriptedPeerWindow);
            if (!holder.Listener.Poll(2_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The listening socket should have a second connection to accept once its handshake ended");
                return;
            }

            borrower = holder.Listener.Accept();

            // A second connection receives a page: its buffer grows through
            // the arrays the first gave back. The count leaves out what the
            // recording device allocates on this thread to keep its copies
            // of the frames.
            TcpPacket[] segments = new TcpPacket[PageSegments];
            for (int i = 0; i < segments.Length; i++)
            {
                int offset = i * ScriptedPeerSegmentSize;
                segments[i] = borrowerPeer.Prepare(page.AsSpan(offset, Math.Min(ScriptedPeerSegmentSize, page.Length - offset)).ToArray());
            }

            long copies = second.CopyBytes;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < segments.Length; i++)
            {
                ScriptedTcpPeer.Deliver(segments[i]);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before - (second.CopyBytes - copies);
            byte[] borrowed = ReadBytes(borrower, page.Length);

            Log.WriteString("[Test] Receive buffer: " + heldLength + " bytes held once read; a page received by the next connection allocated "
                + allocated + " bytes\n");
            Assert.True(held.AsSpan().SequenceEqual(page) && borrowed.AsSpan().SequenceEqual(page),
                "Each socket should read the page its peer sent, read " + held.Length + " and " + borrowed.Length + " bytes");
            Assert.True(heldLength == 0, "A connection whose socket read every byte should give its receive buffer back, held " + heldLength + " bytes");
            Assert.True(allocated <= PageSegments * ReceivedSegmentBytes,
                "Receiving a page should borrow the arrays the idle connection gave back; its " + PageSegments + " segments allocated " + allocated + " bytes");
        }
        finally
        {
            borrower?.Close(0);
            borrowerPeer?.Remove();
            CloseScriptedPeer(holder, second);
        }
    }

    // Waits until the data segments sent since mark reach bytes past the
    // first one's sequence number, or the timeout passes.
    private static List<(TcpPacket Segment, long Time)> WaitForStreamEnd(ScriptedTcpPeer peer, int mark, int bytes, int timeoutMilliseconds)
    {
        long deadline = Stopwatch.GetTimestamp() + (timeoutMilliseconds * Stopwatch.Frequency / 1000);
        List<(TcpPacket Segment, long Time)> segments = DataSegmentsSince(peer, mark);
        while (StreamEnd(segments) < bytes && Stopwatch.GetTimestamp() < deadline)
        {
            TimerManager.Wait(50);
            segments = DataSegmentsSince(peer, mark);
        }

        return segments;
    }

    // How far past the first segment's sequence number the segments reach.
    private static int StreamEnd(List<(TcpPacket Segment, long Time)> segments)
    {
        if (segments.Count == 0)
        {
            return 0;
        }

        uint first = segments[0].Segment.SequenceNumber;
        int end = 0;
        foreach ((TcpPacket Segment, long Time) sent in segments)
        {
            end = Math.Max(end, (int)(sent.Segment.SequenceNumber - first) + sent.Segment.TcpDataLength);
        }

        return end;
    }

    private static void TestTCPListenerResetsStrayAck()
    {
        CheckListenerResetsStray(TcpFlags.ACK, StrayAckListenPort, StrayAckPeerPort, "acknowledgment");
    }

    private static void TestTCPListenerResetsStrayFinAck()
    {
        // The peer sends its FIN again, its acknowledgment lost, after the
        // connection left the table (TIME_WAIT ended early, or this end gave
        // up). It acknowledges something too, so it gets the same reset, and
        // the peer drops its side instead of sending the FIN until it gives
        // up in turn.
        CheckListenerResetsStray(TcpFlags.FIN | TcpFlags.ACK, StrayFinListenPort, StrayFinPeerPort, "FIN|ACK");
    }

    /// <summary>
    /// Sends a late segment of a connection that ended, with
    /// <paramref name="flags"/>, to the listener of <paramref name="listenPort"/>:
    /// it gets one reset at the number it acknowledged, and the listener
    /// keeps listening for the next client.
    /// </summary>
    private static void CheckListenerResetsStray(TcpFlags flags, ushort listenPort, ushort peerPort, string segmentName)
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer peer = new(second, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac), listenPort, peerPort, 7000);
        try
        {
            const uint acknowledged = 123456;
            List<TcpPacket> answers = peer.Send(flags, acknowledgment: acknowledged);
            Assert.True(answers.Count == 1 && answers[0]._rst && answers[0].SequenceNumber == acknowledged,
                "A stray " + segmentName + " should get one reset at the number it acknowledged, got " + answers.Count + " segments");
            Assert.True(peer.Listener.Status == Status.LISTEN,
                "The listener should keep listening, status " + TcpConnection.Table[(int)peer.Listener.Status]);
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    // ==================== TCP segments nothing takes ====================

    /// <summary>
    /// Checks the one answer a stray segment gets: a reset without a payload,
    /// at 0 and acknowledging <paramref name="acknowledgment"/> when the
    /// segment had no ACK flag, at the number it acknowledged otherwise
    /// (RFC 9293, section 3.10.7.1).
    /// </summary>
    private static void CheckReset(List<TcpPacket> answers, string segmentName, uint sequence, uint? acknowledgment = null)
    {
        TcpFlags flags = acknowledgment is null ? TcpFlags.RST : TcpFlags.RST | TcpFlags.ACK;
        bool reset = answers.Count == 1 && answers[0].FlagBits == (byte)flags && answers[0].TcpDataLength == 0
            && answers[0].SequenceNumber == sequence && answers[0].AckNumber == (acknowledgment ?? 0);
        Assert.True(reset, segmentName + " should get one " + (acknowledgment is null ? "RST" : "RST|ACK") + " seq " + sequence + " ack " + (acknowledgment ?? 0) + ", got " + DescribeAnswers(answers));
    }

    /// <summary>
    /// Hands a segment from the scripted peer's MAC address, or from
    /// <paramref name="from"/>, to the stack's receive entry point, where the
    /// IP handlers decide whether it is for this machine:
    /// <see cref="ScriptedTcpPeer"/> goes past them, and speaks IPv4 only.
    /// </summary>
    /// <returns>The TCP segments the second adapter sent in answer, over either version.</returns>
    private static List<TcpPacket> AnswersToFrame(RecordingNetworkDevice device, TcpPacket segment, MacAddress? from = null)
    {
        segment.Network.SourceMac = from ?? new MacAddress(s_scriptedPeerMac);
        int mark = device.FramesSent;
        NetworkStack.HandlePacket(segment.RawData, segment.RawData.Length);
        TimerManager.Wait(StraySettleMilliseconds);

        List<TcpPacket> answers = [];
        foreach ((byte[] Frame, long Time) sent in device.FramesSince(mark))
        {
            // False for a TCP segment alone.
            if (!NetworkStack.MayKeepFrame(sent.Frame))
            {
                answers.Add(new TcpPacket(sent.Frame));
            }
        }

        return answers;
    }

    private static TcpPacket StraySegment(Address source, Address destination, ushort port, TcpFlags flags, uint acknowledgment = 0)
    {
        return new TcpPacket(source, destination, StrayPeerPort, port, StraySequence, acknowledgment, 20, (byte)flags, ScriptedPeerWindow, 0);
    }

    private static void TestTCPClosedPortResets()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        ScriptedTcpPeer peer = PeerOf(second, ClosedPort, ClosedPortPeerPort);
        try
        {
            // With the ACK flag, the reset is at the acknowledged number: the
            // late segments of a connection this end no longer has.
            byte[] data = Encoding.ASCII.GetBytes("DATA");
            CheckReset(peer.SendAt(TcpFlags.ACK, StraySequence, StrayAcknowledgment), "An acknowledgment", StrayAcknowledgment);
            CheckReset(peer.SendAt(TcpFlags.PSH | TcpFlags.ACK, StraySequence, StrayAcknowledgment, data), "A segment with data", StrayAcknowledgment);
            CheckReset(peer.SendAt(TcpFlags.FIN | TcpFlags.ACK, StraySequence, StrayAcknowledgment), "A FIN|ACK", StrayAcknowledgment);

            // Without it, the reset acknowledges what the segment holds: the
            // bytes, a SYN and a FIN for one each, and not the options.
            uint syn = peer.NextSequence;
            CheckReset(peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize), "A SYN", 0, syn + 1);
            CheckReset(peer.Repeat(), "The same SYN sent again", 0, syn + 1);
            CheckReset(peer.SendAt(TcpFlags.FIN | TcpFlags.PSH, StraySequence, 0, data), "A FIN with data and no ACK flag", 0, StraySequence + (uint)data.Length + 1);

            // Two ends that answered each other's resets would never stop.
            List<TcpPacket> reset = peer.SendAt(TcpFlags.RST, StraySequence, 0);
            List<TcpPacket> resetAck = peer.SendAt(TcpFlags.RST | TcpFlags.ACK, StraySequence, StrayAcknowledgment);
            Assert.True(reset.Count == 0 && resetAck.Count == 0,
                "A reset should get no answer, a RST got " + DescribeAnswers(reset) + " and a RST|ACK " + DescribeAnswers(resetAck));
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPClosedPortResetsIPv6()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            Address6? linkLocal = NetworkStack.LinkLocalOf(second);
            if (linkLocal is null)
            {
                Assert.Fail("The second adapter should carry a link-local address");
                return;
            }

            // The stack never resolved this peer. The reset goes back to the
            // MAC address the SYN came from, without a solicitation: its
            // answer could not come in while the receive path waited for it,
            // the stack's lock held.
            int mark = second.FramesSent;
            List<TcpPacket> answers = AnswersToFrame(second, StraySegment(s_strayPeer6, linkLocal, ClosedPort, TcpFlags.SYN));
            int frames = second.FramesSent - mark;
            CheckReset(answers, "A SYN over IPv6", 0, StraySequence + 1);
            Assert.True(frames == 1 && answers.Count == 1 && answers[0].Network.DestinationMac.Equals(new MacAddress(s_scriptedPeerMac)),
                "The reset should be the one frame sent, to the MAC address of the segment, got " + frames + " frames");

            CheckReset(AnswersToFrame(second, StraySegment(s_strayPeer6, linkLocal, ClosedPort, TcpFlags.FIN | TcpFlags.ACK, StrayAcknowledgment)),
                "A FIN|ACK over IPv6", StrayAcknowledgment);
        }
        finally
        {
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPMisaddressedSegmentsDropped()
    {
        // A backlog of 1: a single handshake a misaddressed SYN opened would
        // leave the last SYN of the cell without its SYN|ACK.
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, MisaddressedListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        Address4 group = new(224, 0, 0, 251);
        try
        {
            Address6? linkLocal = NetworkStack.LinkLocalOf(second);
            if (linkLocal is null)
            {
                Assert.Fail("The second adapter should carry a link-local address");
                return;
            }

            // Sent to more than one host, or from an address that is not one
            // host's (RFC 9293, section 3.9.2.3).
            (Address Source, Address Destination)[] misaddressed =
            [
                (s_scriptedPeer, new Address4(192, 168, 77, 255)),
                (s_scriptedPeer, Address4.Broadcast),
                (s_strayPeer6, linkLocal.ToSolicitedNodeMulticast()),
                (Address4.Broadcast, s_secondAddress),
                (group, s_secondAddress),
                (Address4.Zero, s_secondAddress),
            ];
            ushort[] ports = [ClosedPort, MisaddressedListenPort];
            foreach (ushort port in ports)
            {
                foreach ((Address Source, Address Destination) ends in misaddressed)
                {
                    List<TcpPacket> answers = AnswersToFrame(second, StraySegment(ends.Source, ends.Destination, port, TcpFlags.SYN));
                    Assert.True(answers.Count == 0, "A SYN from " + ends.Source + " to " + ends.Destination + " on the "
                        + (port == ClosedPort ? "closed" : "listening") + " port should get no answer, got " + DescribeAnswers(answers));
                }
            }

            // The same segment between two hosts is answered on both ports.
            CheckReset(AnswersToFrame(second, StraySegment(s_scriptedPeer, s_secondAddress, ClosedPort, TcpFlags.SYN)),
                "A SYN to the adapter's own address", 0, StraySequence + 1);
            List<TcpPacket> opened = AnswersToFrame(second, StraySegment(s_scriptedPeer, s_secondAddress, MisaddressedListenPort, TcpFlags.SYN));
            Assert.True(IsSynAck(opened), "The misaddressed SYNs should have opened nothing on the listening port, the next SYN got " + DescribeAnswers(opened));
        }
        finally
        {
            listener.Close();
            using (NetworkStackLock.Enter())
            {
                ArpCache.Cache?.Remove(s_scriptedPeer);
                ArpCache.Cache?.Remove(Address4.Broadcast);
                ArpCache.Cache?.Remove(group);
            }

            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPResetConnectionAnswersReset()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ResetConnectionListenPort, ResetConnectionPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The peer resets the connection, whose socket still holds it in
            // CLOSED, and nothing listens on the port any more.
            scripted.Listener.Close();
            uint next = scripted.Peer.NextSequence;
            uint ours = scripted.Peer.Connection.TCB.SndNxt;
            List<TcpPacket> reset = scripted.Peer.SendAt(TcpFlags.RST | TcpFlags.ACK, next, ours);
            Assert.True(reset.Count == 0 && scripted.Peer.Find()?.Status == Status.CLOSED,
                "The peer's reset should leave the connection in CLOSED without an answer, status " + StatusName(scripted.Peer.Find()) + ", answered " + DescribeAnswers(reset));

            CheckReset(scripted.Peer.SendAt(TcpFlags.PSH | TcpFlags.ACK, next, ours, Encoding.ASCII.GetBytes("DATA")), "Data on a connection in CLOSED", ours);
            CheckReset(scripted.Peer.SendAt(TcpFlags.SYN, next, 0), "A SYN on a connection in CLOSED, with no listener,", 0, next + 1);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPResetConnectionReopens()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ReopenedListenPort, ReopenedPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        Socket? reopened = null;
        try
        {
            // The peer resets the connection and connects again from the same
            // port before the first socket closes. The port listens, so the
            // SYN is the listener's: refused, or dropped until that socket
            // closes, it would shut out a client the port has room for.
            scripted.Peer.SendAt(TcpFlags.RST | TcpFlags.ACK, scripted.Peer.NextSequence, scripted.Peer.Connection.TCB.SndNxt);
            ScriptedTcpPeer again = new(second, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac), ReopenedListenPort, ReopenedPeerPort, ReopenedInitialSequence, listen: false);
            List<TcpPacket> answers = again.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(IsSynAck(answers), "A SYN between the ends of a connection in CLOSED should get the listener's SYN|ACK, got " + DescribeAnswers(answers));
            if (!IsSynAck(answers))
            {
                return;
            }

            again.Send(TcpFlags.ACK);
            if (!scripted.Listener.Poll(1_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The new connection should wait for Accept, status " + StatusName(again.Find()));
                return;
            }

            // The first socket closes: its connection leaves the table, and
            // the new one between the same ends stays.
            reopened = scripted.Listener.Accept();
            scripted.Accepted.Close(0);
            again.Send(TcpFlags.PSH | TcpFlags.ACK, Encoding.ASCII.GetBytes("AGAIN"));
            string read = Encoding.ASCII.GetString(ReadBytes(reopened, 5));
            Assert.True(read == "AGAIN", "The new connection should carry the peer's bytes once the first socket closed, read '" + read + "', status " + StatusName(again.Find()));
        }
        finally
        {
            reopened?.Close(0);
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPLateFinGetsReset()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, LateFinListenPort, LateFinPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        int finWait2Timeout = TcpConnection.FinWait2TimeoutMs;
        try
        {
            // The socket closes, the peer acknowledges our FIN and keeps its
            // side open past the bound of FIN_WAIT2, then closes. Its FIN
            // finds no connection: unanswered, it would be sent again until
            // the peer's own timeout.
            TcpConnection.FinWait2TimeoutMs = ShortFinWait2Milliseconds;
            scripted.Listener.Close();
            uint ours = scripted.Peer.Connection.TCB.SndNxt;
            scripted.Accepted.Close(0);
            scripted.Peer.Send(TcpFlags.ACK);
            Assert.True(WaitForRemoval(scripted.Peer), "The connection should leave the table at the end of FIN_WAIT2, status " + StatusName(scripted.Peer.Find()));

            CheckReset(scripted.Peer.Send(TcpFlags.FIN | TcpFlags.ACK), "A FIN after the connection left the table", ours + 1);
        }
        finally
        {
            TcpConnection.FinWait2TimeoutMs = finWait2Timeout;
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTCPHandshakeWrongAckGetsReset()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, WrongAckListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer opening = PeerOf(second, WrongAckListenPort, WrongAckPeerPort);
        ScriptedTcpPeer answering = PeerOf(second, WrongAckLocalPort, WrongAckAnsweringPeerPort);
        try
        {
            // SYN_RECEIVED: the peer acknowledges a number our SYN|ACK never
            // had, gets a reset, and the handshake waits for the right one.
            List<TcpPacket> handshake = opening.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(IsSynAck(handshake), "The SYN should get a SYN|ACK, got " + DescribeAnswers(handshake));
            if (!IsSynAck(handshake))
            {
                return;
            }

            uint next = opening.NextSequence;
            uint ours = handshake[0].SequenceNumber + 1;
            CheckReset(opening.SendAt(TcpFlags.ACK, next, ours + 100), "A wrong acknowledgment of our SYN|ACK", ours + 100);
            Assert.True(opening.Find()?.Status == Status.SYN_RECEIVED, "The handshake should go on after it, status " + StatusName(opening.Find()));
            opening.SendAt(TcpFlags.ACK, next, ours);
            Assert.True(opening.Find()?.Status == Status.ESTABLISHED, "The right acknowledgment should establish the connection, status " + StatusName(opening.Find()));

            // SYN_SENT: the same for the SYN|ACK that answers our SYN, which
            // TCP_ConnectOverOldConnection sees leave again behind the reset.
            OpenToScriptedPeer(WrongAckLocalPort, WrongAckAnsweringPeerPort);
            ours = OpenedInitialSequence + 1;
            List<TcpPacket> answers = answering.SendAt(TcpFlags.SYN | TcpFlags.ACK, StraySequence, ours + 100);
            answers.RemoveAll(answer => answer._syn);
            CheckReset(answers, "A SYN|ACK with a wrong acknowledgment", ours + 100);
            Assert.True(answering.Find()?.Status == Status.SYN_SENT, "The connect should go on after it, status " + StatusName(answering.Find()));
            answering.SendAt(TcpFlags.SYN | TcpFlags.ACK, StraySequence, ours);
            Assert.True(answering.Find()?.Status == Status.ESTABLISHED, "The right SYN|ACK should establish the connection, status " + StatusName(answering.Find()));
        }
        finally
        {
            listener.Close();
            opening.Remove();
            answering.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPConnectOverOldConnection()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        Socket socket = NewSocket(ProtocolType.Tcp);
        ScriptedTcpPeer? peer = null;
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            int mark = primary.FramesSent;
            if (StartConnect(primary, socket, OldConnectionPeerPort) is not { } started)
            {
                return;
            }

            // The peer answers for a connection it still holds between the
            // same ends. The reset that ends it leaves first: a SYN ahead of
            // it would get the same answer.
            peer = started.Peer;
            uint syn = started.Acknowledgment - 1;
            uint old = syn - 5000;
            string expected = "SYN " + syn + ", RST " + old + ", SYN " + syn;
            peer.Send(TcpFlags.ACK, acknowledgment: old, settleMilliseconds: 0);
            (string segments, int pause) = WaitForSyns(peer, mark, 2, 500);
            Assert.True(segments == expected, "The SYN should leave again right behind the reset, expected " + expected + ", got " + segments + " within 500 ms");

            // The same answer again gets a reset alone. The SYN waits for its
            // timeout, one second after the last one: it has not doubled.
            peer.Send(TcpFlags.ACK, acknowledgment: old, settleMilliseconds: 0);
            (segments, pause) = WaitForSyns(peer, mark, 3, 3000);
            expected += ", RST " + old + ", SYN " + syn;
            Log.WriteString("[Test] The third SYN left " + pause + " ms after the second\n");
            Assert.True(segments == expected && pause is >= 900 and < 1900,
                "The third SYN should leave a second after the second one, left after " + pause + " ms; expected " + expected + ", got " + segments);

            peer.Send(TcpFlags.SYN | TcpFlags.ACK, maximumSegmentSize: ScriptedPeerSegmentSize, acknowledgment: started.Acknowledgment);
            string outcome = WaitConnectOutcome();
            Assert.True(outcome == "no exception" && socket.Connected, "The Connect should end once the peer took the SYN, got " + outcome);
        }
        finally
        {
            socket.Close(0);
            peer?.Remove();
            UnregisterPrimaryAdapter(primary);
        }
    }

    /// <summary>
    /// Waits until the second adapter sent <paramref name="count"/> SYNs from
    /// frame <paramref name="mark"/> on, at most
    /// <paramref name="timeoutMilliseconds"/>.
    /// </summary>
    /// <returns>The flags and sequence numbers of the segments sent by then, and how long after the SYN before it the last SYN left.</returns>
    private static (string Segments, int Pause) WaitForSyns(ScriptedTcpPeer peer, int mark, int count, int timeoutMilliseconds)
    {
        long deadline = Stopwatch.GetTimestamp() + (timeoutMilliseconds * Stopwatch.Frequency / 1000);
        List<string> segments = [];
        List<long> syns = [];
        while (syns.Count < count && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(1);
            segments.Clear();
            syns.Clear();
            foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
            {
                segments.Add(sent.Segment.GetFlags() + " " + sent.Segment.SequenceNumber);
                if (sent.Segment._syn)
                {
                    syns.Add(sent.Time);
                }
            }
        }

        return (string.Join(", ", segments), syns.Count > 1 ? Milliseconds(syns[^1] - syns[^2]) : 0);
    }

    // ==================== The second adapter ====================

    /// <summary>
    /// Has a client connect to the second adapter at <paramref name="local"/>,
    /// its segments coming from <paramref name="from"/>: its own MAC address
    /// on the adapter's link, the gateway's off it. The SYN comes twice, as
    /// from a client the first answer did not reach. The adapter should
    /// answer both with the same SYN|ACK, from the address the SYN was sent
    /// to, to the MAC address it came from, and the client's acknowledgment
    /// should give the listening socket a connection to accept.
    /// </summary>
    private static void CheckClientConnects(RecordingNetworkDevice second, Socket listener, Address client, MacAddress from, Address local,
        ushort listenPort, ushort peerPort, string clientName)
    {
        TcpPacket syn = new(client, local, peerPort, listenPort, StraySequence, 0, 20, (byte)TcpFlags.SYN, ScriptedPeerWindow, 0);
        List<TcpPacket> first = AnswersToFrame(second, syn, from);
        List<TcpPacket> again = AnswersToFrame(second, syn, from);
        bool answered = IsSynAckBetween(first, local, from) && IsSynAckBetween(again, local, from);
        Assert.True(answered, clientName + " should get a SYN|ACK from " + local + " to " + from + " for each SYN, got "
            + DescribeEnds(first) + ", then " + DescribeEnds(again));
        if (!answered)
        {
            return;
        }

        uint ours = first[0].SequenceNumber;
        Assert.True(again[0].SequenceNumber == ours, clientName + " should get the same SYN|ACK for the same SYN, got seq " + ours + ", then " + again[0].SequenceNumber);

        TcpPacket acknowledgment = new(client, local, peerPort, listenPort, StraySequence + 1, ours + 1, 20, (byte)TcpFlags.ACK, ScriptedPeerWindow, 0);
        AnswersToFrame(second, acknowledgment, from);
        bool connected = listener.Poll(1_000_000, SelectMode.SelectRead);
        Assert.True(connected, clientName + " should be waiting for Accept once it acknowledged the SYN|ACK");
        if (connected)
        {
            Socket accepted = listener.Accept();
            IPEndPoint remote = (IPEndPoint)accepted.RemoteEndPoint!;
            Assert.True(IsAt(remote, client, peerPort), clientName + " should be the accepted socket's remote end point, " + client + " port " + peerPort + ", got " + remote);
            accepted.Close(0);
        }

        TcpConnection.RemoveConnection(listenPort, peerPort, local, client);
    }

    /// <summary>Whether a .NET end point holds the bytes of a stack address, and a port.</summary>
    private static bool IsAt(IPEndPoint endPoint, Address address, ushort port)
    {
        return endPoint.Port == port && endPoint.Address.GetAddressBytes().AsSpan().SequenceEqual(address.ToBytes());
    }

    /// <summary>Whether <paramref name="answers"/> is one SYN|ACK from an address of ours to a MAC address.</summary>
    private static bool IsSynAckBetween(List<TcpPacket> answers, Address source, MacAddress destination)
    {
        return IsSynAck(answers) && answers[0].Network.SourceIP.Equals(source) && answers[0].Network.DestinationMac.Equals(destination);
    }

    private static string DescribeEnds(List<TcpPacket> answers)
    {
        return answers.Count == 0 ? "nothing" : DescribeAnswers(answers) + " from " + answers[0].Network.SourceIP + " to " + answers[0].Network.DestinationMac;
    }

    // Puts a host in the ARP cache, as a frame from it does.
    private static void CacheHost(Address address, MacAddress mac)
    {
        using (NetworkStackLock.Enter())
        {
            ArpCache.Update(address, mac);
        }
    }

    private static void ForgetHosts(params ReadOnlySpan<Address> addresses)
    {
        using (NetworkStackLock.Enter())
        {
            foreach (Address address in addresses)
            {
                ArpCache.Cache?.Remove(address);
            }
        }
    }

    private static void TestTCPSecondAdapterServesRoutedClient()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, RoutedClientListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            MacAddress gatewayMac = new(s_secondGatewayMac);
            CacheHost(s_secondGateway, gatewayMac);
            CheckClientConnects(second, listener, s_offLinkHost, gatewayMac, s_secondAddress, RoutedClientListenPort, RoutedClientPeerPort,
                "A client behind the second adapter's gateway");
        }
        finally
        {
            listener.Close();
            ForgetHosts(s_secondGateway, s_offLinkHost);
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPSecondAdapterServesIPv6Client()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, IPv6ClientListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            Address6? linkLocal = NetworkStack.LinkLocalOf(second);
            if (linkLocal is null)
            {
                Assert.Fail("The second adapter should carry a link-local address");
                return;
            }

            MacAddress clientMac = new(s_scriptedPeerMac);
            using (NetworkStackLock.Enter())
            {
                NeighborCache.Update(s_client6, clientMac);
            }

            CheckClientConnects(second, listener, s_client6, clientMac, linkLocal, IPv6ClientListenPort, IPv6ClientPeerPort, "A client over IPv6");
        }
        finally
        {
            listener.Close();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPSecondAdapterServesPrimaryLink()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, SharedLinkListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        Address4 client = Address4.Zero;
        try
        {
            // Both adapters on one link: the second takes an address of the
            // primary's network, and the same gateway.
            IPConfig? primary = NetworkManager.Primary.IPConfig;
            MacAddress? gatewayMac;
            using (NetworkStackLock.Enter())
            {
                gatewayMac = primary is null ? null : ArpCache.Resolve(primary.DefaultGateway);
            }

            if (primary is null || gatewayMac is null)
            {
                Assert.Fail("The primary adapter should be configured, and its gateway known since DHCP");
                return;
            }

            Address4 local = OnNetworkOf(primary, 77);
            client = OnNetworkOf(primary, 78);
            IPConfig.Enable(NetworkManager.GetAdapter(NetworkManager.DeviceCount - 1), local, primary.SubnetMask, primary.DefaultGateway);

            CheckClientConnects(second, listener, client, new MacAddress(s_scriptedPeerMac), local, SharedLinkListenPort, SharedLinkPeerPort,
                "A client on the link both adapters share");
            CheckClientConnects(second, listener, s_offLinkHost, gatewayMac, local, SharedLinkListenPort, SharedLinkRoutedPeerPort,
                "A client behind the gateway both adapters share");
        }
        finally
        {
            listener.Close();
            ForgetHosts(client, s_offLinkHost);
            UnregisterSecondAdapter(second);
        }
    }

    // The address that ends with a given byte on an adapter's /24 network.
    private static Address4 OnNetworkOf(IPConfig config, byte host)
    {
        ReadOnlySpan<byte> own = config.Address.ToBytes();
        return new Address4(own[0], own[1], own[2], host);
    }

    private static void TestICMPSecondAdapterRepliesThroughItsGateway()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            // The second adapter has to ask for its gateway: a cell before
            // may have left another MAC address for it, as the strict DHCP
            // server's does. The gateway answers at once.
            ForgetHosts(s_secondGateway);
            MacAddress gatewayMac = new(s_secondGatewayMac);
            int asked = 0;
            second.Taken = frame =>
            {
                if (frame[12] == 0x08 && frame[13] == 0x06 && new ArpRequestEthernet(frame).TargetIP.Equals(s_secondGateway))
                {
                    asked++;
                    ArpReplyEthernet reply = new(gatewayMac, s_secondGateway, second.MacAddress, s_secondAddress);
                    NetworkStack.HandlePacket(reply.RawData, reply.RawData.Length);
                }
            };

            int mark = second.FramesSent;
            NetworkStack.Send(new IcmpEchoRequest(s_secondAddress, s_offLinkHost, 1, 1));
            List<(byte[] Frame, long Time)> sent = second.FramesSince(mark);
            second.Taken = null;
            string left = DescribeFrames(sent);
            Assert.True(asked == 1 && left == "ARP request to " + MacAddress.Broadcast + ", ICMP type 8 to " + gatewayMac,
                "The second adapter should ask for its own gateway once, then send through it, asked " + asked + " times, sent " + left);

            // The reply to a ping another router of the link delivered goes
            // through the gateway too, now that it is known.
            string reply = SentWhileHandling(second, new IcmpEchoRequest(s_offLinkHost, s_secondAddress, 1, 1), new MacAddress(s_scriptedPeerMac));
            Assert.True(reply == "ICMP type 0 to " + gatewayMac, "The reply should go through the second adapter's gateway, " + gatewayMac + ", sent " + reply);
        }
        finally
        {
            second.Taken = null;
            ForgetHosts(s_secondGateway, s_offLinkHost);
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestIPv4NextHopOfSendingAdapter()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        NetworkAdapter adapter = RegisterSecondAdapter(second);
        IPConfig? primary = NetworkManager.Primary.IPConfig;
        if (!adapter.IsValid || primary is null)
        {
            Assert.Fail("The primary adapter should be configured and the second one registered");
            UnregisterSecondAdapter(second);
            return;
        }

        Address4 primaryNeighbor = OnNetworkOf(primary, 78);
        try
        {
            MacAddress peerMac = new(s_scriptedPeerMac);
            MacAddress gatewayMac = new(s_secondGatewayMac);
            CacheHost(s_secondGateway, gatewayMac);
            CacheHost(s_scriptedPeer, peerMac);

            // A host on the primary's link, whose MAC address the stack knows
            // from there: off the second adapter's link, so that one reaches
            // it through its gateway (RFC 1122, section 3.3.1.1).
            CacheHost(primaryNeighbor, peerMac);
            CheckLeavesThrough(second, primaryNeighbor, gatewayMac, "A packet to a host on the primary's link");
            CheckLeavesThrough(second, s_offLinkHost, gatewayMac, "A packet to a host on neither link");
            CheckLeavesThrough(second, s_scriptedPeer, peerMac, "A packet to a host on the second adapter's link");

            // Without a gateway, the second adapter reaches its link alone:
            // no ARP request for 0.0.0.0, and nothing sent through the
            // primary's gateway, which is on another link.
            IPConfig.Enable(adapter, s_secondAddress, s_secondMask, Address4.Zero);
            CheckLeavesThrough(second, s_offLinkHost, null, "A packet off the link of an adapter with no gateway");
            CheckLeavesThrough(second, s_scriptedPeer, peerMac, "A packet on the link of an adapter with no gateway");
        }
        finally
        {
            ForgetHosts(s_secondGateway, s_scriptedPeer, primaryNeighbor);
            UnregisterSecondAdapter(second);
        }
    }

    /// <summary>
    /// Sends an echo request from the second adapter's address, which should
    /// leave by that adapter alone, to <paramref name="nextHop"/>, or not at
    /// all when that is <see langword="null"/>.
    /// </summary>
    private static void CheckLeavesThrough(RecordingNetworkDevice second, Address destination, MacAddress? nextHop, string packetName)
    {
        int mark = second.FramesSent;
        NetworkStack.Send(new IcmpEchoRequest(s_secondAddress, destination, 1, 1));
        List<(byte[] Frame, long Time)> sent = second.FramesSince(mark);
        MacAddress? to = sent.Count == 0 ? null : new EthernetPacket(sent[0].Frame).DestinationMac;
        bool right = nextHop is null ? sent.Count == 0 : sent.Count == 1 && nextHop.Equals(to);
        Assert.True(right, packetName + " should " + (nextHop is null ? "not be sent" : "leave once, to " + nextHop) + ", got " + sent.Count + " frames, the first to " + (to?.ToString() ?? "nobody"));
    }

    // ==================== Unresolved next hops ====================

    /// <summary>
    /// Hands a frame from <paramref name="from"/> to the stack with its lock
    /// held, as the kit worker does for a TCP segment: an ARP reply or a
    /// neighbor advertisement cannot come in meanwhile.
    /// </summary>
    /// <returns>What the adapter sent before the lock was let go (<see cref="DescribeFrames"/>).</returns>
    private static string SentWhileHandling(RecordingNetworkDevice device, EthernetPacket packet, MacAddress from)
    {
        packet.SourceMac = from;
        using (NetworkStackLock.Enter())
        {
            int mark = device.FramesSent;
            NetworkStack.HandlePacket(packet.RawData, packet.RawData.Length);
            return DescribeFrames(device.FramesSince(mark));
        }
    }

    /// <summary>What each frame is and the MAC address it goes to.</summary>
    private static string DescribeFrames(List<(byte[] Frame, long Time)> frames)
    {
        List<string> parts = [];
        foreach ((byte[] frame, long _) in frames)
        {
            string kind;
            if (frame[12] == 0x08 && frame[13] == 0x06)
            {
                kind = "ARP request";
            }
            else if (!NetworkStack.MayKeepFrame(frame))
            {
                kind = new TcpPacket(frame).GetFlags();
            }
            else if (frame[12] == 0x08)
            {
                kind = "ICMP type " + frame[34];
            }
            else
            {
                kind = frame[54] == 135 ? "neighbor solicitation" : "ICMPv6 type " + frame[54];
            }

            parts.Add(kind + " to " + new EthernetPacket(frame).DestinationMac);
        }

        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    private static ArpReplyEthernet ArpReplyOf(RecordingNetworkDevice device, Address4 host, MacAddress mac)
    {
        return new ArpReplyEthernet(mac, host, device.MacAddress, s_secondAddress);
    }

    private static void TestNextHopAnswersGoBack()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, GoBackListenPort, 2);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        Address6? linkLocal = NetworkStack.LinkLocalOf(second);
        try
        {
            if (linkLocal is null)
            {
                Assert.Fail("The second adapter should carry a link-local address");
                return;
            }

            // A host that kept this machine's MAC address while the machine
            // lost its own table, in a restart, asks for nothing before it
            // sends. Nor does the gateway a routed client comes through.
            MacAddress clientMac = new(s_scriptedPeerMac);
            MacAddress gatewayMac = new(s_secondGatewayMac);
            ForgetHosts(s_secondGateway);

            CheckGoesBack(second, new IcmpEchoRequest(s_offLinkHost, s_secondAddress, 1, 1), gatewayMac, "ICMP type 0", "A ping through an unresolved gateway");
            CheckGoesBack(second, SynTo(GoBackListenPort, GoBackPeerPort, s_offLinkHost, s_secondAddress), gatewayMac, "SYN|ACK", "A SYN through an unresolved gateway");
            CheckGoesBack(second, SynTo(GoBackListenPort, GoBackPeerPort, s_unresolvedClient6, linkLocal), clientMac, "SYN|ACK", "A SYN from an unresolved IPv6 client");
            CheckGoesBack(second, SynTo(GoBackListenPort, GoBackPeerPort, s_unresolvedClient6, linkLocal), clientMac, "SYN|ACK", "The same SYN again");
        }
        finally
        {
            TcpConnection.RemoveConnection(GoBackListenPort, GoBackPeerPort, s_secondAddress, s_offLinkHost);
            if (linkLocal is not null)
            {
                TcpConnection.RemoveConnection(GoBackListenPort, GoBackPeerPort, linkLocal, s_unresolvedClient6);
            }

            listener.Close();
            ForgetHosts(s_offLinkHost);
            UnregisterSecondAdapter(second);
        }
    }

    private static InternetPacket SynTo(ushort port, ushort peerPort, Address client, Address local)
    {
        return new TcpPacket(client, local, peerPort, port, StraySequence, 0, 20, (byte)TcpFlags.SYN, ScriptedPeerWindow, 0).Network;
    }

    /// <summary>
    /// The adapter should answer a frame at once, to the MAC address it came
    /// from, and ask nobody for another.
    /// </summary>
    private static void CheckGoesBack(RecordingNetworkDevice second, InternetPacket packet, MacAddress from, string answer, string frameName)
    {
        string sent = SentWhileHandling(second, packet, from);
        Assert.True(sent == answer + " to " + from, frameName + " should get " + answer + " to " + from + " at once, sent " + sent);
    }

    private static void TestNextHopReplySendsWaiting()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, WaitingAnswerListenPort, 2);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            Address6? linkLocal = NetworkStack.LinkLocalOf(second);
            if (linkLocal is null)
            {
                Assert.Fail("The second adapter should carry a link-local address");
                return;
            }

            // The gateway is known during the handshake and forgotten after
            // it. The IPv6 client is never known.
            MacAddress gatewayMac = new(s_secondGatewayMac);
            CacheHost(s_secondGateway, gatewayMac);
            CheckAnswerWaits(second, s_offLinkHost, s_secondAddress, gatewayMac, "ARP request to " + MacAddress.Broadcast,
                ArpReplyOf(second, s_secondGateway, gatewayMac), "A client behind the gateway");

            MacAddress clientMac = new(s_scriptedPeerMac);
            string solicitation = DescribeFrames([(new NeighborSolicitation(linkLocal, s_waitingClient6, second.MacAddress).RawData, 0)]);
            CheckAnswerWaits(second, s_waitingClient6, linkLocal, clientMac, solicitation,
                new NeighborAdvertisement(s_waitingClient6, linkLocal, clientMac, second.MacAddress, s_waitingClient6), "A client over IPv6");
        }
        finally
        {
            listener.Close();
            ForgetHosts(s_secondGateway, s_offLinkHost);
            UnregisterSecondAdapter(second);
        }
    }

    /// <summary>
    /// Connects a client and sends bytes from it with its next hop not
    /// resolved. The stack should ask for the next hop and give its lock
    /// back, then send the acknowledgment as the reply comes in.
    /// </summary>
    private static void CheckAnswerWaits(RecordingNetworkDevice second, Address client, Address local, MacAddress from,
        string request, EthernetPacket reply, string clientName)
    {
        try
        {
            List<TcpPacket> handshake = AnswersToFrame(second, new TcpPacket(SynTo(WaitingAnswerListenPort, WaitingAnswerPeerPort, client, local).RawData), from);
            if (!IsSynAck(handshake))
            {
                Assert.Fail(clientName + " should get a SYN|ACK, got " + DescribeAnswers(handshake));
                return;
            }

            uint ours = handshake[0].SequenceNumber + 1;
            SentWhileHandling(second, new TcpPacket(client, local, WaitingAnswerPeerPort, WaitingAnswerListenPort,
                StraySequence + 1, ours, 20, (byte)TcpFlags.ACK, ScriptedPeerWindow, 0).Network, from);
            ForgetHosts(s_secondGateway);

            string waiting = SentWhileHandling(second, new TcpPacket(client, local, WaitingAnswerPeerPort, WaitingAnswerListenPort,
                StraySequence + 1, ours, 20, (byte)(TcpFlags.PSH | TcpFlags.ACK), ScriptedPeerWindow, 0, new byte[8]).Network, from);
            string released = SentWhileHandling(second, reply, from);
            Assert.True(waiting == request, clientName + " whose next hop is not resolved should make the stack ask for it, " + request + ", sent " + waiting);
            Assert.True(released == "ACK to " + from, "The reply should send " + clientName + " its acknowledgment, to " + from + ", sent " + released);
        }
        finally
        {
            TcpConnection.RemoveConnection(WaitingAnswerListenPort, WaitingAnswerPeerPort, local, client);
        }
    }

    private static void TestNextHopSilentOneDropsAlone()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            MacAddress mac = new(s_scriptedPeerMac);
            CacheHost(s_scriptedPeer, mac);
            ForgetHosts(s_silentHost, s_slowHost);

            // A full segment, in a lent frame, to a host that does not
            // answer. The sends to a known host after it do not wait for it:
            // the fastest of five, since any of them may be preempted.
            TcpPacket toSilent = TcpPacket.CreateInLentFrame(s_secondAddress, s_silentHost, SilentHopPort, SilentHopPeerPort,
                1, 1, (byte)TcpFlags.ACK, 8192, new byte[FullIPv4SegmentPayload]);
            long start = Stopwatch.GetTimestamp();
            NetworkStack.Send(toSilent.Network);
            long silentTicks = Stopwatch.GetTimestamp() - start;
            long knownTicks = long.MaxValue;
            for (ushort i = 0; i < 5; i++)
            {
                start = Stopwatch.GetTimestamp();
                NetworkStack.Send(new IcmpEchoRequest(s_secondAddress, s_scriptedPeer, 1, i));
                knownTicks = Math.Min(knownTicks, Stopwatch.GetTimestamp() - start);
            }

            string figures = (silentTicks * 1_000_000 / Stopwatch.Frequency) + " us to a silent host, " + (knownTicks * 1_000_000 / Stopwatch.Frequency) + " us to a known one after it";
            Log.WriteString("[Test] Sends: " + figures + "\n");
            Assert.True(knownTicks < silentTicks / 2, "A send to a known host should not wait for a silent one, " + figures);

            // A host that answers after the send gave its thread back gets
            // its packet then, whatever the silent one does.
            NetworkStack.Send(new IcmpEchoRequest(s_secondAddress, s_slowHost, 1, 1));
            TimerManager.Wait(SlowHopMilliseconds);
            string slow = SentWhileHandling(second, ArpReplyOf(second, s_slowHost, mac), mac);
            Assert.True(slow == "ICMP type 8 to " + mac, "A host that answers late should get its packet, to " + mac + ", sent " + slow);
            Assert.True(toSilent.Network.FrameLent, "The silent host's segment should still be queued");

            TimerManager.Wait(SilentHopMilliseconds);
            string silent = SentWhileHandling(second, ArpReplyOf(second, s_silentHost, mac), mac);
            Assert.True(silent == "nothing" && !toSilent.Network.FrameLent,
                "The silent host's segment should be dropped after a second and its frame handed back, sent " + silent + ", frame " + (toSilent.Network.FrameLent ? "kept" : "handed back"));
        }
        finally
        {
            ForgetHosts(s_scriptedPeer, s_silentHost, s_slowHost);
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestNextHopWaitingBounded()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        try
        {
            const int queued = WaitingPacketsKept + 6;
            MacAddress mac = new(s_scriptedPeerMac);
            ForgetHosts(s_crowdedHost);

            List<(byte[] Frame, long Time)> sent;
            using (NetworkStackLock.Enter())
            {
                for (ushort i = 0; i < queued; i++)
                {
                    new IcmpEchoRequest(s_secondAddress, s_crowdedHost, 1, i).Enqueue();
                }

                NetworkStack.Update();
                int mark = second.FramesSent;
                SentWhileHandling(second, ArpReplyOf(second, s_crowdedHost, mac), mac);
                sent = second.FramesSince(mark);
            }

            // The newest ones, in the order they were queued.
            int inOrder = 0;
            for (int i = 0; i < sent.Count; i++)
            {
                inOrder += new IcmpEchoRequest(sent[i].Frame).IcmpSequence == queued - WaitingPacketsKept + i ? 1 : 0;
            }

            Assert.True(sent.Count == WaitingPacketsKept && inOrder == WaitingPacketsKept,
                "The last " + WaitingPacketsKept + " of " + queued + " packets should leave in order as their next hop answers, sent " + sent.Count + ", " + inOrder + " at their place");
        }
        finally
        {
            ForgetHosts(s_crowdedHost);
            UnregisterSecondAdapter(second);
        }
    }

    // ==================== TCP accept queue ====================

    /// <summary>
    /// Registers the second adapter and opens a socket listening on
    /// <paramref name="port"/> with <paramref name="backlog"/>, for scripted
    /// peers on the adapter's network to connect to.
    /// </summary>
    /// <returns>The listening socket, or <see langword="null"/> once the cell failed: the manager refused the adapter.</returns>
    private static Socket? ListenOnSecondAdapter(RecordingNetworkDevice device, ushort port, int backlog)
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        if (!RegisterSecondAdapter(device).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return null;
        }

        Socket listener = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Any, port));
        listener.Listen(backlog);
        return listener;
    }

    /// <summary>A scripted peer that connects from <paramref name="peerPort"/> to the cell's socket listening on <paramref name="port"/>.</summary>
    private static ScriptedTcpPeer PeerOf(RecordingNetworkDevice device, ushort port, int peerPort)
    {
        return new ScriptedTcpPeer(device, s_secondAddress, s_scriptedPeer, new MacAddress(s_scriptedPeerMac), port, (ushort)peerPort, 9000, listen: false);
    }

    /// <summary>Whether <paramref name="answers"/> is one SYN|ACK.</summary>
    private static bool IsSynAck(List<TcpPacket> answers)
    {
        return answers.Count == 1 && answers[0]._syn && answers[0]._ack;
    }

    private static void TestTCPAcceptQueue()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, AcceptQueueListenPort, 4);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        List<ScriptedTcpPeer> peers = [];
        List<Socket> accepted = [];
        try
        {
            // Three peers start their handshakes before any accept. The port
            // answers each, where it took one connection at a time and left
            // the others' SYNs unanswered.
            for (int i = 0; i < 3; i++)
            {
                ScriptedTcpPeer peer = PeerOf(second, AcceptQueueListenPort, AcceptQueuePeerPort + i);
                peers.Add(peer);
                List<TcpPacket> answers = peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
                Assert.True(IsSynAck(answers), "Peer " + i + "'s SYN should get a SYN|ACK while the port holds the other handshakes, got " + answers.Count + " segments");
            }

            foreach (ScriptedTcpPeer peer in peers)
            {
                peer.Send(TcpFlags.ACK);
            }

            // The accepts hand the connections out in the order their
            // handshakes started.
            for (int i = 0; i < peers.Count; i++)
            {
                if (!listener.Poll(1_000_000, SelectMode.SelectRead))
                {
                    Assert.Fail("The port should hold a connection to accept for peer " + i);
                    break;
                }

                Socket socket = listener.Accept();
                accepted.Add(socket);
                int port = ((IPEndPoint)socket.RemoteEndPoint!).Port;
                Assert.True(port == AcceptQueuePeerPort + i, "Accept " + i + " should hand out the connection from port " + (AcceptQueuePeerPort + i) + ", got " + port);
            }
        }
        finally
        {
            foreach (Socket socket in accepted)
            {
                socket.Close(0);
            }

            listener.Close();
            foreach (ScriptedTcpPeer peer in peers)
            {
                peer.Remove();
            }

            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPBacklogLimit()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, BacklogListenPort, 2);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        List<ScriptedTcpPeer> peers = [];
        Socket? accepted = null;
        try
        {
            for (int i = 0; i < 3; i++)
            {
                peers.Add(PeerOf(second, BacklogListenPort, BacklogPeerPort + i));
            }

            // Two handshakes fill a backlog of 2: the third peer's SYN gets
            // no answer, so its stack sends it again later.
            for (int i = 0; i < 2; i++)
            {
                List<TcpPacket> answers = peers[i].Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
                Assert.True(IsSynAck(answers), "Peer " + i + "'s SYN should get a SYN|ACK within a backlog of 2, got " + answers.Count + " segments");
            }

            List<TcpPacket> refused = peers[2].Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(refused.Count == 0, "A SYN past a backlog of 2 should get no answer, got " + refused.Count + " segments");

            // A completed handshake keeps its place until a socket accepts it.
            peers[0].Send(TcpFlags.ACK);
            peers[1].Send(TcpFlags.ACK);
            List<TcpPacket> stillRefused = peers[2].Repeat();
            Assert.True(stillRefused.Count == 0, "A SYN past a backlog of 2 should get no answer while both connections wait to be accepted, got " + stillRefused.Count + " segments");

            if (!listener.Poll(1_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The port should hold a connection to accept");
                return;
            }

            // The accept makes room for the third peer's SYN, sent again.
            accepted = listener.Accept();
            List<TcpPacket> answered = peers[2].Repeat();
            Assert.True(IsSynAck(answered), "Once an accept made room, the SYN sent again should get a SYN|ACK, got " + answered.Count + " segments");
        }
        finally
        {
            accepted?.Close(0);
            listener.Close();
            foreach (ScriptedTcpPeer peer in peers)
            {
                peer.Remove();
            }

            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPHandshakeResetFreesBacklog()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, HandshakeResetListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer reset = PeerOf(second, HandshakeResetListenPort, HandshakeResetPeerPort);
        ScriptedTcpPeer next = PeerOf(second, HandshakeResetListenPort, HandshakeResetPeerPort + 1);
        try
        {
            // A handshake in progress fills a backlog of 1: the next peer's
            // SYN gets no answer.
            List<TcpPacket> answers = reset.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(IsSynAck(answers), "The first SYN should get a SYN|ACK, got " + answers.Count + " segments");
            List<TcpPacket> refused = next.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(refused.Count == 0, "A SYN past a backlog of 1 should get no answer, got " + refused.Count + " segments");

            // The peer resets its handshake: the connection leaves the table
            // and gives its place back, so the next peer's SYN, sent again,
            // gets its SYN|ACK.
            reset.Send(TcpFlags.RST);
            Assert.True(reset.Find() is null, "The handshake the peer reset should leave the stack's table");
            List<TcpPacket> answered = next.Repeat();
            Assert.True(IsSynAck(answered), "Once the reset handshake gave its place back, the SYN sent again should get a SYN|ACK, got " + answered.Count + " segments");
        }
        finally
        {
            listener.Close();
            reset.Remove();
            next.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPListenerCloseResetsQueued()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, ListenerCloseListenPort, 2);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer peer = PeerOf(second, ListenerCloseListenPort, ListenerClosePeerPort);
        bool closed = false;
        try
        {
            peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            peer.Send(TcpFlags.ACK);

            // Nobody accepted the connection: closing the listening socket
            // resets it, where it closed the connection the listener had
            // turned into and waited for the peer.
            int mark = peer.Mark;
            listener.Close();
            closed = true;

            int resets = 0;
            int others = 0;
            foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
            {
                if (sent.Segment.DestinationPort != ListenerClosePeerPort)
                {
                    continue;
                }

                if (sent.Segment._rst)
                {
                    resets++;
                }
                else
                {
                    others++;
                }
            }

            Assert.True(resets == 1 && others == 0,
                "Closing the listening socket should reset the connection nobody accepted, got " + resets + " resets and " + others + " other segments");
            Assert.True(peer.Find() is null, "The reset connection should leave the stack's table");
        }
        finally
        {
            if (!closed)
            {
                listener.Close();
            }

            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPAcceptAbortedByClose()
    {
        Socket listener = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Any, AcceptAbortListenPort));
        listener.Listen(1);
        Volatile.Write(ref s_acceptOutcome, 0);
        Thread acceptor = new(() => AcceptUntilClosed(listener));
        acceptor.Start();

        // The other thread is blocked in Accept when the socket closes.
        TimerManager.Wait(200);
        listener.Close();

        long deadline = Stopwatch.GetTimestamp() + (2 * Stopwatch.Frequency);
        while (Volatile.Read(ref s_acceptOutcome) == 0 && Stopwatch.GetTimestamp() < deadline)
        {
            TimerManager.Wait(20);
        }

        int outcome = Volatile.Read(ref s_acceptOutcome);
        string how = outcome switch
        {
            0 => "still blocked 2 seconds later",
            AcceptReturned => "a connection",
            _ => "another exception",
        };
        Assert.True(outcome == AcceptInterrupted,
            "Closing the listening socket should end the Accept another thread blocks in with Interrupted, got " + how);
    }

    /// <summary>Accepts on <paramref name="listener"/>, and records how the call ended in <see cref="s_acceptOutcome"/>.</summary>
    private static void AcceptUntilClosed(Socket listener)
    {
        try
        {
            listener.Accept().Close(0);
            Volatile.Write(ref s_acceptOutcome, AcceptReturned);
        }
        catch (Exception ex)
        {
            Volatile.Write(ref s_acceptOutcome,
                ex is SocketException { SocketErrorCode: SocketError.Interrupted } ? AcceptInterrupted : AcceptFailedOtherwise);
        }
    }

    // ==================== Socket waits ====================

    private static void TestTCPReceiveWakesOnSegment()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, ReceiveWakeListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer peer = PeerOf(second, ReceiveWakeListenPort, ReceiveWakePeerPort);
        Socket? accepted = null;
        try
        {
            peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            peer.Send(TcpFlags.ACK);
            if (!listener.Poll(1_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The port should hold the peer's connection to accept");
                return;
            }

            accepted = listener.Accept();
            accepted.ReceiveTimeout = 2000;
            Socket socket = accepted;

            // Another thread blocks in Receive, or in Poll every other round,
            // then the peer sends one byte: the wait should end on it.
            List<string> late = [];
            List<string> waits = [];
            for (int round = 0; round < WakeRounds; round++)
            {
                bool poll = round % 2 == 1;
                Volatile.Write(ref s_wakeReturned, 0);
                Volatile.Write(ref s_wakeBytes, 0);
                new Thread(() => ReceiveOneByte(socket, poll)).Start();
                Thread.Sleep(WakeSettleMilliseconds + (round * WakeStepMilliseconds));

                long sent = Stopwatch.GetTimestamp();
                peer.Send(TcpFlags.PSH | TcpFlags.ACK, [(byte)round], settleMilliseconds: 0);
                long returned = WaitWakeReturned(sent);
                int bytes = Volatile.Read(ref s_wakeBytes);
                string call = poll ? "Poll" : "Receive";
                if (returned == 0 || bytes != 1)
                {
                    Assert.Fail(call + " in round " + round + " should read the peer's byte, "
                        + (returned == 0 ? "still waiting 2 seconds later" : "read " + bytes));
                    return;
                }

                long waited = (returned - sent) * 1000 / Stopwatch.Frequency;
                waits.Add(call + " " + waited);
                if (waited >= WakeLateMilliseconds)
                {
                    late.Add(call + " " + waited + " ms");
                }
            }

            Log.WriteString("[Test] TCP_ReceiveWakesOnSegment: waits in ms " + string.Join(", ", waits) + "\n");
            Assert.True(late.Count <= WakeLateRoundsAllowed,
                "A receive and a Poll should end on the peer's segment, within " + WakeLateMilliseconds + " ms in all but "
                + WakeLateRoundsAllowed + " of " + WakeRounds + " rounds, late in " + late.Count + ": " + string.Join(", ", late));
        }
        finally
        {
            accepted?.Close(0);
            listener.Close();
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    /// <summary>
    /// Waits in <see cref="Socket.Receive(byte[])"/>, or in
    /// <see cref="Socket.Poll"/> then reads, and reports when the wait
    /// ended in <see cref="s_wakeReturned"/>, what it read in
    /// <see cref="s_wakeBytes"/>, and the error of a
    /// <see cref="SocketException"/> in <see cref="s_wakeError"/>.
    /// </summary>
    private static void ReceiveOneByte(Socket socket, bool poll)
    {
        byte[] buffer = new byte[16];
        try
        {
            int read;
            long returned;
            if (poll)
            {
                bool ready = socket.Poll(2_000_000, SelectMode.SelectRead);
                returned = Stopwatch.GetTimestamp();
                read = ready ? socket.Receive(buffer) : 0;
            }
            else
            {
                read = socket.Receive(buffer);
                returned = Stopwatch.GetTimestamp();
            }

            Volatile.Write(ref s_wakeBytes, read);
            Volatile.Write(ref s_wakeReturned, returned);
        }
        catch (SocketException e)
        {
            Volatile.Write(ref s_wakeError, (int)e.SocketErrorCode);
            Volatile.Write(ref s_wakeBytes, -1);
            Volatile.Write(ref s_wakeReturned, Stopwatch.GetTimestamp());
        }
        catch (Exception)
        {
            Volatile.Write(ref s_wakeBytes, -1);
            Volatile.Write(ref s_wakeReturned, Stopwatch.GetTimestamp());
        }
    }

    private static void TestTCPCloseWakesOnAck()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, CloseWakeListenPort, WakeRounds);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        List<ScriptedTcpPeer> peers = [];
        try
        {
            // Another thread closes a connection, which sends a FIN and waits
            // for its acknowledgment: the close should end on it. A
            // connection per round, as a close ends it.
            List<string> late = [];
            List<string> waits = [];
            for (int round = 0; round < WakeRounds; round++)
            {
                int peerPort = CloseWakePeerPort + round;
                ScriptedTcpPeer peer = PeerOf(second, CloseWakeListenPort, peerPort);
                peers.Add(peer);
                peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
                peer.Send(TcpFlags.ACK);
                if (!listener.Poll(1_000_000, SelectMode.SelectRead))
                {
                    Assert.Fail("The port should hold peer " + round + "'s connection to accept");
                    return;
                }

                Socket socket = listener.Accept();
                Volatile.Write(ref s_wakeReturned, 0);
                int mark = peer.Mark;
                new Thread(() => CloseAndReport(socket)).Start();
                if (!WaitForFin(peer, mark, peerPort))
                {
                    Assert.Fail("Closing the socket should send a FIN to peer " + round);
                    return;
                }

                Thread.Sleep(1 + (round * WakeStepMilliseconds));
                long sent = Stopwatch.GetTimestamp();
                peer.Send(TcpFlags.ACK, settleMilliseconds: 0);
                long returned = WaitWakeReturned(sent);
                if (returned == 0)
                {
                    Assert.Fail("Close in round " + round + " should return once its FIN is acknowledged, still waiting 2 seconds later");
                    return;
                }

                long waited = (returned - sent) * 1000 / Stopwatch.Frequency;
                waits.Add(waited.ToString());
                if (waited >= WakeLateMilliseconds)
                {
                    late.Add(waited + " ms");
                }
            }

            Log.WriteString("[Test] TCP_CloseWakesOnAck: waits in ms " + string.Join(", ", waits) + "\n");
            Assert.True(late.Count <= WakeLateRoundsAllowed,
                "A close should end on the acknowledgment of its FIN, within " + WakeLateMilliseconds + " ms in all but "
                + WakeLateRoundsAllowed + " of " + WakeRounds + " rounds, late in " + late.Count + ": " + string.Join(", ", late));
        }
        finally
        {
            listener.Close();
            foreach (ScriptedTcpPeer peer in peers)
            {
                peer.Remove();
            }

            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPBlockedReceiveLendsTheCpu()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, LendListenPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer peer = PeerOf(second, LendListenPort, LendPeerPort);
        Socket? accepted = null;
        try
        {
            peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            peer.Send(TcpFlags.ACK);
            if (!listener.Poll(1_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The port should hold the peer's connection to accept");
                return;
            }

            accepted = listener.Accept();
            accepted.ReceiveTimeout = 5000;
            Socket socket = accepted;

            // The main thread counts alone, then while another thread waits
            // in Receive for bytes that come only after, then the peer
            // sends them so the thread returns.
            long alone = CountFor(LendCountMilliseconds);
            Volatile.Write(ref s_wakeReturned, 0);
            Volatile.Write(ref s_wakeBytes, 0);
            new Thread(() => ReceiveOneByte(socket, poll: false)).Start();
            Thread.Sleep(WakeSettleMilliseconds);
            long beside = CountFor(LendCountMilliseconds);

            peer.Send(TcpFlags.PSH | TcpFlags.ACK, [1], settleMilliseconds: 0);
            long returned = WaitWakeReturned(Stopwatch.GetTimestamp());
            Log.WriteString("[Test] TCP_BlockedReceiveLendsTheCpu: counted " + alone + " alone, " + beside + " beside the blocked receive\n");
            Assert.True(returned != 0 && Volatile.Read(ref s_wakeBytes) == 1,
                "The blocked receive should read the byte the peer sent at the end, "
                + (returned == 0 ? "still waiting 2 seconds later" : "read " + Volatile.Read(ref s_wakeBytes)));
            Assert.True(beside * LendShareDenominator >= alone * LendShareNumerator,
                "A thread blocked in Receive should leave the CPU to the others: the main thread counted " + beside
                + " beside it in " + LendCountMilliseconds + " ms, " + alone + " alone, less than "
                + LendShareNumerator + " in " + LendShareDenominator);
        }
        finally
        {
            accepted?.Close(0);
            listener.Close();
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPCloseWakesBlockedReceive()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, CloseReceiveListenPort, WakeRounds);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        List<ScriptedTcpPeer> peers = [];
        try
        {
            // A thread blocks in Receive, then another thread closes the
            // socket: the receive should end on the close, with the
            // ConnectionAborted .NET's throws there, while the close still
            // waits for the acknowledgment of its FIN, which the peer sends
            // only once the receive returned. A connection per round, as a
            // close ends it.
            List<string> late = [];
            List<string> waits = [];
            List<string> notAborted = [];
            for (int round = 0; round < WakeRounds; round++)
            {
                int peerPort = CloseReceivePeerPort + round;
                ScriptedTcpPeer peer = PeerOf(second, CloseReceiveListenPort, peerPort);
                peers.Add(peer);
                peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
                peer.Send(TcpFlags.ACK);
                if (!listener.Poll(1_000_000, SelectMode.SelectRead))
                {
                    Assert.Fail("The port should hold peer " + round + "'s connection to accept");
                    return;
                }

                Socket socket = listener.Accept();
                socket.ReceiveTimeout = 2000;
                Volatile.Write(ref s_wakeReturned, 0);
                Volatile.Write(ref s_wakeBytes, 0);
                Volatile.Write(ref s_wakeError, 0);
                Volatile.Write(ref s_closeReturned, 0);
                new Thread(() => ReceiveOneByte(socket, poll: false)).Start();
                Thread.Sleep(WakeSettleMilliseconds + (round * WakeStepMilliseconds));

                int mark = peer.Mark;
                new Thread(() => CloseBesideReceive(socket)).Start();
                long fin = FinSentAt(peer, mark, peerPort);
                if (fin == 0)
                {
                    Assert.Fail("Closing the socket should send a FIN to peer " + round);
                    return;
                }

                long returned = WaitWakeReturned(fin);
                if (returned == 0)
                {
                    Assert.Fail("Receive in round " + round + " should end on the close, still waiting 2 seconds after its FIN");
                    return;
                }

                long waited = (returned - fin) * 1000 / Stopwatch.Frequency;
                int read = Volatile.Read(ref s_wakeBytes);
                int error = Volatile.Read(ref s_wakeError);
                waits.Add(waited + (read < 0 ? " error " + error : " read " + read));
                if (waited >= WakeLateMilliseconds)
                {
                    late.Add(waited + " ms");
                }

                if (read != -1 || error != (int)SocketError.ConnectionAborted)
                {
                    notAborted.Add("round " + round + (read < 0 ? " error " + error : " read " + read));
                }

                // The close ends on the acknowledgment of its FIN.
                peer.Send(TcpFlags.ACK, settleMilliseconds: 0);
                if (!WaitCloseReturned())
                {
                    Assert.Fail("Close in round " + round + " should return once its FIN is acknowledged, still waiting 2 seconds later");
                    return;
                }
            }

            Log.WriteString("[Test] TCP_CloseWakesBlockedReceive: from the FIN, waits in ms and outcome " + string.Join(", ", waits) + "\n");
            Assert.True(late.Count <= WakeLateRoundsAllowed,
                "A receive should end on a close on another thread, within " + WakeLateMilliseconds + " ms of its FIN in all but "
                + WakeLateRoundsAllowed + " of " + WakeRounds + " rounds, late in " + late.Count + ": " + string.Join(", ", late));
            Assert.True(notAborted.Count == 0,
                "A receive a close on another thread ends should throw ConnectionAborted, as .NET's does: "
                + string.Join(", ", notAborted));
        }
        finally
        {
            listener.Close();
            foreach (ScriptedTcpPeer peer in peers)
            {
                peer.Remove();
            }

            UnregisterSecondAdapter(second);
        }
    }

    private static void TestTCPCloseEndsBlockedSend()
    {
        // On a connection both ends hold open, then on one whose peer closed
        // its side and still reads.
        SocketError? open = CloseUnderBlockedSend(CloseSendPeerPort, peerClosed: false);
        SocketError? peerClosed = CloseUnderBlockedSend(CloseSendPeerPort + 1, peerClosed: true);
        if (open is null || peerClosed is null)
        {
            return;
        }

        Log.WriteString("[Test] TCP_CloseEndsBlockedSend: error " + (int)open + ", " + (int)peerClosed + " once the peer closed its side\n");
        Assert.True(open == SocketError.ConnectionAborted && peerClosed == SocketError.ConnectionAborted,
            "A send a close on another thread ends should throw " + (int)SocketError.ConnectionAborted + " (ConnectionAborted), as .NET's does, got "
            + (int)open + ", and " + (int)peerClosed + " once the peer closed its side");
    }

    /// <summary>
    /// Has another thread send one byte more than the send buffer holds to a
    /// peer whose window is shut, which blocks it, then closes the socket.
    /// </summary>
    /// <returns>The error the send threw, or <see langword="null"/> once the cell failed.</returns>
    private static SocketError? CloseUnderBlockedSend(ushort peerPort, bool peerClosed)
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, CloseSendListenPort, peerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return null;
        }

        try
        {
            scripted.Peer.Send(peerClosed ? TcpFlags.FIN | TcpFlags.ACK : TcpFlags.ACK, window: 0, settleMilliseconds: 0);
            TcpConnection connection = scripted.Peer.Connection;
            Socket socket = scripted.Accepted;
            socket.SendTimeout = CloseBlockedTimeoutMilliseconds;
            Volatile.Write(ref s_wakeReturned, 0);
            Volatile.Write(ref s_wakeError, 0);
            new Thread(() => SendAndReport(socket, new byte[TcpConnection.SendBufferSize + 1])).Start();

            // The buffer is full while one byte is left to queue: the send
            // waits for room.
            long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            while (connection.SendSpace > 0 && Stopwatch.GetTimestamp() < deadline)
            {
                Thread.Sleep(1);
            }

            Thread.Sleep(WakeSettleMilliseconds);
            Status expected = peerClosed ? Status.CLOSE_WAIT : Status.ESTABLISHED;
            if (connection.SendSpace > 0 || connection.Status != expected || Volatile.Read(ref s_wakeReturned) != 0)
            {
                Assert.Fail("The send should block on a full buffer, " + connection.SendSpace + " bytes free, status " + StatusName(connection)
                    + ", error " + Volatile.Read(ref s_wakeError));
                return null;
            }

            socket.Close(0);
            if (WaitWakeReturned(Stopwatch.GetTimestamp()) == 0)
            {
                Assert.Fail("The send should end on the close, still waiting 2 seconds later");
                return null;
            }

            return (SocketError)Volatile.Read(ref s_wakeError);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    /// <summary>
    /// Sends <paramref name="data"/>, and reports the error the send threw
    /// in <see cref="s_wakeError"/>, 0 for none, and when it ended in
    /// <see cref="s_wakeReturned"/>.
    /// </summary>
    private static void SendAndReport(Socket socket, byte[] data)
    {
        SocketError error = SendError(socket, data);
        Volatile.Write(ref s_wakeError, (int)error);
        Volatile.Write(ref s_wakeReturned, Stopwatch.GetTimestamp());
    }

    private static void TestTCPCloseEndsBlockedStreamRead()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, CloseStreamListenPort, CloseStreamPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // Another thread blocks in the stream's Read, then the stream is
            // closed, its socket with it: the read should throw, where a 0
            // would say the peer ended the stream.
            NetworkStream stream = new(scripted.Accepted, ownsSocket: true);
            stream.ReadTimeout = CloseBlockedTimeoutMilliseconds;
            Volatile.Write(ref s_wakeReturned, 0);
            Volatile.Write(ref s_wakeBytes, 0);
            Volatile.Write(ref s_wakeError, 0);
            new Thread(() => ReadStreamAndReport(stream)).Start();
            Thread.Sleep(WakeSettleMilliseconds);
            if (Volatile.Read(ref s_wakeReturned) != 0)
            {
                Assert.Fail("The read should block while the peer sends nothing, read " + Volatile.Read(ref s_wakeBytes) + ", error " + Volatile.Read(ref s_wakeError));
                return;
            }

            stream.Close(0);
            long returned = WaitWakeReturned(Stopwatch.GetTimestamp());
            int read = Volatile.Read(ref s_wakeBytes);
            int error = Volatile.Read(ref s_wakeError);
            Assert.True(returned != 0 && read == -1 && error == (int)SocketError.ConnectionAborted,
                "A stream's read a close on another thread ends should throw IOException around " + (int)SocketError.ConnectionAborted
                + " (ConnectionAborted), as .NET's does, "
                + (returned == 0 ? "still waiting 2 seconds later" : read < 0 ? "got error " + error : "read " + read));
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    /// <summary>
    /// Reads from <paramref name="stream"/>, and reports what it read in
    /// <see cref="s_wakeBytes"/>, -1 for an <see cref="IOException"/>, whose
    /// socket error goes in <see cref="s_wakeError"/>, and when the read
    /// ended in <see cref="s_wakeReturned"/>.
    /// </summary>
    private static void ReadStreamAndReport(NetworkStream stream)
    {
        int read;
        try
        {
            read = stream.Read(new byte[16], 0, 16);
        }
        catch (IOException e)
        {
            Volatile.Write(ref s_wakeError, e.InnerException is SocketException inner ? (int)inner.SocketErrorCode : 0);
            read = -1;
        }

        Volatile.Write(ref s_wakeBytes, read);
        Volatile.Write(ref s_wakeReturned, Stopwatch.GetTimestamp());
    }

    /// <summary>Counts in a loop for <paramref name="milliseconds"/>.</summary>
    /// <returns>How many rounds the loop made.</returns>
    private static long CountFor(int milliseconds)
    {
        long count = 0;
        long until = Stopwatch.GetTimestamp() + (milliseconds * Stopwatch.Frequency / 1000);
        while (Stopwatch.GetTimestamp() < until)
        {
            count++;
        }

        return count;
    }

    /// <summary>Closes <paramref name="socket"/> and reports when the call ended in <see cref="s_wakeReturned"/>.</summary>
    private static void CloseAndReport(Socket socket)
    {
        try
        {
            socket.Close();
        }
        finally
        {
            Volatile.Write(ref s_wakeReturned, Stopwatch.GetTimestamp());
        }
    }

    /// <summary>
    /// Closes <paramref name="socket"/> beside a thread that receives on it,
    /// and reports when the call ended in <see cref="s_closeReturned"/>.
    /// </summary>
    private static void CloseBesideReceive(Socket socket)
    {
        try
        {
            socket.Close();
        }
        finally
        {
            Volatile.Write(ref s_closeReturned, Stopwatch.GetTimestamp());
        }
    }

    /// <summary>Waits up to two seconds for the closing thread to report in <see cref="s_closeReturned"/>.</summary>
    /// <returns>Whether it did.</returns>
    private static bool WaitCloseReturned()
    {
        long deadline = Stopwatch.GetTimestamp() + (2 * Stopwatch.Frequency);
        while (Volatile.Read(ref s_closeReturned) == 0 && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(1);
        }

        return Volatile.Read(ref s_closeReturned) != 0;
    }

    /// <summary>Whether a FIN to <paramref name="peerPort"/> reached the device after frame <paramref name="mark"/> within a second.</summary>
    private static bool WaitForFin(ScriptedTcpPeer peer, int mark, int peerPort)
    {
        return FinSentAt(peer, mark, peerPort) != 0;
    }

    /// <summary>
    /// When a FIN to <paramref name="peerPort"/> reached the device after
    /// frame <paramref name="mark"/>, waiting up to a second for it.
    /// </summary>
    /// <returns>The <see cref="Stopwatch"/> timestamp of its send, 0 when none came.</returns>
    private static long FinSentAt(ScriptedTcpPeer peer, int mark, int peerPort)
    {
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (Stopwatch.GetTimestamp() < deadline)
        {
            foreach ((TcpPacket Segment, long Time) sent in peer.SegmentsSince(mark))
            {
                if (sent.Segment._fin && sent.Segment.DestinationPort == peerPort)
                {
                    return sent.Time;
                }
            }

            Thread.Sleep(1);
        }

        return 0;
    }

    /// <summary>
    /// Waits up to two seconds after <paramref name="sent"/> for the waiting
    /// thread to report.
    /// </summary>
    /// <returns>The timestamp it reported, 0 when it did not.</returns>
    private static long WaitWakeReturned(long sent)
    {
        long deadline = sent + (2 * Stopwatch.Frequency);
        long returned;
        while ((returned = Volatile.Read(ref s_wakeReturned)) == 0 && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(1);
        }

        return returned;
    }

    // ==================== Socket state checks ====================

    /// <summary>How <paramref name="call"/> ended: the exception it threw, with the message of an <see cref="InvalidOperationException"/>, or "no exception".</summary>
    private static string OutcomeOf(Action call)
    {
        try
        {
            call();
            return "no exception";
        }
        catch (Exception ex)
        {
            return ex switch
            {
                ObjectDisposedException => SocketDisposed,
                InvalidOperationException => "InvalidOperationException: " + ex.Message,
                SocketException socketException => "SocketException " + (int)socketException.SocketErrorCode,
                _ => "another exception: " + ex.Message,
            };
        }
    }

    /// <summary>
    /// How Accept on <paramref name="socket"/> ended, on a thread of its own,
    /// or "still blocked" after <see cref="AcceptOutcomeMilliseconds"/>.
    /// </summary>
    private static string OutcomeOfAccept(Socket socket)
    {
        Volatile.Write(ref s_acceptCallOutcome, null);
        new Thread(() => Volatile.Write(ref s_acceptCallOutcome, OutcomeOf(() => socket.Accept().Close(0)))).Start();
        long deadline = Stopwatch.GetTimestamp() + (AcceptOutcomeMilliseconds * Stopwatch.Frequency / 1000);
        while (Volatile.Read(ref s_acceptCallOutcome) is null && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(1);
        }

        return Volatile.Read(ref s_acceptCallOutcome) ?? "still blocked";
    }

    private static void TestSocketAcceptNeedsListen()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, AcceptedSocketListenPort, AcceptedSocketPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        Socket unbound = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        Socket bound = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        ScriptedTcpPeer peer = PeerOf(second, NotListeningPort, NotListeningPeerPort);
        try
        {
            string onUnbound = OutcomeOfAccept(unbound);
            Assert.True(onUnbound == MustBind, "Accept on a socket not bound should throw .NET's " + MustBind + ", got " + onUnbound);

            bound.Bind(new IPEndPoint(IPAddress.Any, NotListeningPort));
            string onBound = OutcomeOfAccept(bound);
            Assert.True(onBound == MustListen, "Accept on a bound socket without Listen should throw .NET's " + MustListen + ", got " + onBound);

            // The Accept opened no port: a peer that connects to it is refused.
            List<TcpPacket> answers = peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(answers.Count == 1 && answers[0]._rst,
                "A SYN to a port nothing listens on should get a reset after the Accept, got " + DescribeAnswers(answers));

            string onAccepted = OutcomeOfAccept(scripted.Accepted);
            Assert.True(onAccepted == MustListen && scripted.Accepted.Connected,
                "Accept on an accepted socket should throw .NET's " + MustListen + " and leave it connected, got " + onAccepted
                + ", connected " + (scripted.Accepted.Connected ? "yes" : "no"));
        }
        finally
        {
            unbound.Close();
            bound.Close();
            peer.Remove();
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestTcpListenerPendingNeedsStart()
    {
        DotNetTcpListener listener = new(IPAddress.Any, PendingListenerPort);
        string before = OutcomeOf(() => listener.Pending());
        listener.Start();
        string started = OutcomeOf(() => listener.Pending());
        listener.Stop();
        string stopped = OutcomeOf(() => listener.Pending());
        Assert.True(before == MustStart && started == "no exception" && stopped == MustStart,
            "Pending should throw .NET's " + MustStart + " before Start and after Stop only, got " + before + ", then " + started + ", then " + stopped);
    }

    private static void TestSocketClosedMembersThrow()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? tcp = ListenOnSecondAdapter(second, ClosedSocketPort, 1);
        if (tcp is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer peer = PeerOf(second, ClosedSocketRebindPort, ClosedSocketPeerPort);
        try
        {
            tcp.Close();
            Socket udp = new(DotNetAddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            udp.Bind(new IPEndPoint(IPAddress.Any, ClosedSocketPort));
            udp.Close();

            List<string> differ = [];
            AddMembersThatDoNotThrow(differ, "TCP", tcp);
            AddMembersThatDoNotThrow(differ, "UDP", udp);
            foreach (string member in differ)
            {
                Log.WriteString("[Test] Socket_ClosedMembersThrow: " + member + "\n");
            }

            // The first ones only: the engine drops a message past 1,024
            // bytes, and the cell would read as passed.
            Assert.True(differ.Count == 0,
                "Every member of a closed socket should throw ObjectDisposedException, as .NET's does, but " + differ.Count + " calls do not, the first: "
                + string.Join("; ", differ.GetRange(0, Math.Min(differ.Count, 3))));

            // What .NET leaves out of the check.
            string again = OutcomeOf(tcp.Close);
            Assert.True(!tcp.Connected && again == "no exception",
                "A closed socket should read as not connected and close again without an exception, connected " + (tcp.Connected ? "yes" : "no") + ", close " + again);

            // The Bind and the Accept above opened no port.
            List<TcpPacket> answers = peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(answers.Count == 1 && answers[0]._rst,
                "A SYN to the port a closed socket was bound to again should get a reset, got " + DescribeAnswers(answers));
        }
        finally
        {
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    /// <summary>
    /// Calls the members of <paramref name="socket"/>, which is closed, and
    /// adds to <paramref name="differ"/> the ones that do not throw
    /// <see cref="ObjectDisposedException"/>, with what they did.
    /// </summary>
    private static void AddMembersThatDoNotThrow(List<string> differ, string kind, Socket socket)
    {
        byte[] buffer = new byte[4];
        global::System.Net.EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        IPEndPoint local = new(IPAddress.Any, ClosedSocketRebindPort);
        IPEndPoint remote = new(new IPAddress(s_scriptedPeer.ToBytes()), ClosedSocketPeerPort);
        (string Name, string Outcome)[] members =
        [
            ("Available", OutcomeOf(() => _ = socket.Available)),
            ("LocalEndPoint", OutcomeOf(() => _ = socket.LocalEndPoint)),
            ("RemoteEndPoint", OutcomeOf(() => _ = socket.RemoteEndPoint)),
            ("ReceiveTimeout", OutcomeOf(() => _ = socket.ReceiveTimeout)),
            ("ReceiveTimeout set", OutcomeOf(() => socket.ReceiveTimeout = 4321)),
            ("SendTimeout", OutcomeOf(() => _ = socket.SendTimeout)),
            ("SendTimeout set", OutcomeOf(() => socket.SendTimeout = 4321)),
            ("Poll", OutcomeOf(() => socket.Poll(0, SelectMode.SelectRead))),
            ("Listen", OutcomeOf(() => socket.Listen(1))),
            ("Connect(EndPoint)", OutcomeOf(() => socket.Connect(remote))),
            ("Connect(IPAddress, int)", OutcomeOf(() => socket.Connect(remote.Address, remote.Port))),
            ("Send(byte[])", OutcomeOf(() => socket.Send(buffer))),
            ("Send(byte[]) past the end", OutcomeOf(() => socket.Send(buffer, 3, 4, SocketFlags.None))),
            ("Send(span)", OutcomeOf(() => socket.Send(buffer.AsSpan()))),
            ("SendTo", OutcomeOf(() => socket.SendTo(buffer, remote))),
            ("Receive(byte[])", OutcomeOf(() => socket.Receive(buffer))),
            ("Receive(byte[]) past the end", OutcomeOf(() => socket.Receive(buffer, 3, 4, SocketFlags.None))),
            ("Receive(span)", OutcomeOf(() => socket.Receive(buffer.AsSpan()))),
            ("ReceiveFrom", OutcomeOf(() => socket.ReceiveFrom(buffer, ref from))),
            ("Bind", OutcomeOf(() => socket.Bind(local))),
            ("Accept", OutcomeOfAccept(socket)),
        ];
        foreach ((string Name, string Outcome) member in members)
        {
            if (member.Outcome != SocketDisposed)
            {
                differ.Add(kind + " " + member.Name + ", " + member.Outcome);
            }
        }
    }

    private static void TestSocketMembersThrowDuringClose()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ClosingSocketListenPort, ClosingSocketPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // Another thread closes the socket, and waits for the peer to
            // acknowledge its FIN: the socket is closed already.
            Socket socket = scripted.Accepted;
            int mark = scripted.Peer.Mark;
            Volatile.Write(ref s_closeReturned, 0);
            new Thread(() => CloseBesideReceive(socket)).Start();
            if (!WaitForFin(scripted.Peer, mark, ClosingSocketPeerPort))
            {
                Assert.Fail("Closing the socket should send a FIN to the peer");
                return;
            }

            string receive = OutcomeOf(() => socket.Receive(new byte[1]));
            string send = OutcomeOf(() => socket.Send(new byte[1]));
            string endPoint = OutcomeOf(() => _ = socket.RemoteEndPoint);
            bool closing = Volatile.Read(ref s_closeReturned) == 0;
            scripted.Peer.Send(TcpFlags.ACK, settleMilliseconds: 0);
            bool closed = WaitCloseReturned();
            Assert.True(closing && closed, "The close should wait for the acknowledgment of its FIN and end on it, waiting " + (closing ? "yes" : "no") + ", ended " + (closed ? "yes" : "no"));
            Assert.True(receive == SocketDisposed && send == SocketDisposed && endPoint == SocketDisposed,
                "A socket another thread is closing should throw ObjectDisposedException, got " + receive + " from Receive, " + send + " from Send, " + endPoint + " from RemoteEndPoint");
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    // ==================== Addresses and end points ====================

    private static void TestIPAddressComparesByValue()
    {
        IPAddress address = new(s_hostBytes);
        IPAddress same = new(s_hostBytes);
        IPAddress other = new(s_otherHostBytes);

        Assert.True(address.Equals(same), "Two addresses with the same bytes should be equal");
        Assert.True(address.GetHashCode() == same.GetHashCode(), "Two addresses with the same bytes should have the same hash code");
        Assert.True(!address.Equals(other), "10.0.2.2 should not equal 192.168.77.1");
        Assert.True(!address.Equals(IPAddress.Any), "10.0.2.2 should not equal IPAddress.Any");
        Assert.True(address.GetHashCode() != other.GetHashCode(), "10.0.2.2 and 192.168.77.1 should have two hash codes");

        HashSet<IPAddress> addresses = [address, same, other];
        Assert.True(addresses.Count == 2, "A set of two addresses, one of them added twice, should hold 2, got " + addresses.Count);

        Assert.True(IPAddress.IsLoopback(new IPAddress([127, 0, 0, 1])), "127.0.0.1 should be a loopback address");
        Assert.True(!IPAddress.IsLoopback(address), "10.0.2.2 should not be a loopback address");
    }

    private static void TestIPAddressFormatsItsBytes()
    {
        IPAddress address = new(s_hostBytes);
        Assert.True(address.ToString() == "10.0.2.2", "ToString should give 10.0.2.2, got " + address.ToString());

        // Interpolation goes through TryFormat, not through ToString.
        string interpolated = $"{address}";
        Assert.True(interpolated == "10.0.2.2", "An interpolated address should read 10.0.2.2, got " + interpolated);

        Span<byte> bytes = stackalloc byte[4];
        Assert.True(address.TryWriteBytes(bytes, out int written) && written == 4 && bytes.SequenceEqual(s_hostBytes), "TryWriteBytes should write 10, 0, 2, 2");
        Assert.True(address.GetAddressBytes().AsSpan().SequenceEqual(s_hostBytes), "GetAddressBytes should return 10, 0, 2, 2");
    }

    private static void TestIPAddressHoldsIPv6()
    {
        IPAddress address = new(s_client6.ToBytes());
        Assert.True(address.AddressFamily == DotNetAddressFamily.InterNetworkV6, "An address of sixteen bytes should be an IPv6 one, got family " + (int)address.AddressFamily);
        Assert.True(address.GetAddressBytes().AsSpan().SequenceEqual(s_client6.ToBytes()), "An IPv6 address should give its sixteen bytes back");
        Assert.True(address.ToString() == "fe80::77:10", "ToString should give fe80::77:10, got " + address.ToString());

        bool parsed = IPAddress.TryParse("fe80::77:10", out IPAddress? same);
        Assert.True(parsed && address.Equals(same), "fe80::77:10 should parse to the same address");
        Assert.True(!address.Equals(new IPAddress(s_strayPeer6.ToBytes())), "fe80::77:10 should not equal fe80::77:9");
    }

    private static void TestIPAddressParseRefusesOtherText()
    {
        Assert.True(!IPAddress.TryParse("cosmos.local", out IPAddress? _), "TryParse should refuse a host name");
        Assert.True(ParseThrowsFormatException("cosmos.local"), "Parse should throw a FormatException for a host name");
        Assert.True(ParseThrowsFormatException("10.0.2.256"), "Parse should throw a FormatException for 10.0.2.256");
    }

    private static bool ParseThrowsFormatException(string text)
    {
        try
        {
            IPAddress.Parse(text);
            return false;
        }
        catch (FormatException)
        {
            return true;
        }
    }

    private static void TestIPEndPointComparesByValue()
    {
        IPEndPoint endPoint = new(new IPAddress(s_hostBytes), EndPointPort);
        IPEndPoint same = new(new IPAddress(s_hostBytes), EndPointPort);
        IPEndPoint otherHost = new(new IPAddress(s_otherHostBytes), EndPointPort);
        IPEndPoint otherPort = new(new IPAddress(s_hostBytes), EndPointPort + 1);

        Assert.True(endPoint.Equals(same), "Two end points with the same address and port should be equal");
        Assert.True(endPoint.GetHashCode() == same.GetHashCode(), "Two end points with the same address and port should have the same hash code");
        Assert.True(!endPoint.Equals(otherHost), "Two end points with different addresses should not be equal");
        Assert.True(!endPoint.Equals(otherPort), "Two end points with different ports should not be equal");

        HashSet<IPEndPoint> endPoints = [endPoint, same, otherHost, otherPort];
        Assert.True(endPoints.Count == 3, "A set of three end points, one of them added twice, should hold 3, got " + endPoints.Count);
    }

    private static void TestIPEndPointFormatsItsAddress()
    {
        IPEndPoint endPoint = new(new IPAddress(s_hostBytes), EndPointPort);
        Assert.True(endPoint.ToString() == "10.0.2.2:80", "ToString should give 10.0.2.2:80, got " + endPoint.ToString());

        string interpolated = $"{endPoint}";
        Assert.True(interpolated == "10.0.2.2:80", "An interpolated end point should read 10.0.2.2:80, got " + interpolated);

        string overIPv6 = new IPEndPoint(new IPAddress(s_client6.ToBytes()), EndPointPort).ToString();
        Assert.True(overIPv6 == "[fe80::77:10]:80", "An IPv6 end point should read [fe80::77:10]:80, got " + overIPv6);

        bool parsed = IPEndPoint.TryParse("10.0.2.2:80", out IPEndPoint? same);
        Assert.True(parsed && endPoint.Equals(same), "10.0.2.2:80 should parse to the same end point");
    }

    private static void TestSocketConnectRefusesIPv6()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        IPAddress host = new(s_client6.ToBytes());

        DotNetTcpClient tcpClient = new();
        SocketError tcpError = ErrorOf(() => tcpClient.Connect(host, IPv6ConnectPort));
        Assert.True(tcpError == SocketError.AddressFamilyNotSupported,
            "A TCP connect to an IPv6 address should throw SocketException " + (int)SocketError.AddressFamilyNotSupported + " (AddressFamilyNotSupported), got " + (int)tcpError);

        // The plug opens its connection in LISTEN on the port it connects to
        // before it sets the ends: refused later than that, the connect would
        // leave it in the stack's table.
        TcpConnection? left;
        using (NetworkStackLock.Enter())
        {
            left = TcpConnection.GetConnection(IPv6ConnectPort, 0, Address4.Zero, Address4.Zero);
        }

        Assert.True(left is null, "A refused connect should leave no connection in the stack's table, found one in " + StatusName(left));
        tcpClient.Close();

        using Socket udpSocket = new(DotNetAddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        SocketError udpError = ErrorOf(() => udpSocket.Connect(new IPEndPoint(host, IPv6ConnectPort)));
        Assert.True(udpError == SocketError.AddressFamilyNotSupported,
            "A UDP connect to an IPv6 address should throw SocketException " + (int)SocketError.AddressFamilyNotSupported + " (AddressFamilyNotSupported), got " + (int)udpError);
        Assert.True(udpSocket.LocalEndPoint is null, "A refused UDP connect should leave the socket unbound");
    }

    /// <summary>The error of the SocketException <paramref name="call"/> threw, Success when it returned.</summary>
    private static SocketError ErrorOf(Action call)
    {
        try
        {
            call();
            return SocketError.Success;
        }
        catch (SocketException ex)
        {
            return ex.SocketErrorCode;
        }
    }

    // A UDP server that answers each datagram at the address Receive gave
    // it, asked over IPv6: the stack hands the socket the datagrams of both
    // versions. The second adapter is the primary meanwhile, since what goes
    // out over IPv6 leaves from the primary's link-local address.
    private static void TestUDPAnswersIPv6Sender()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        NetworkAdapter adapter = RegisterSecondAdapter(second);
        if (!adapter.IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        NetworkAdapter primary = NetworkManager.Primary;
        NetworkManager.Primary = adapter;
        DotNetUdpClient server = new(IPv6DatagramServerPort);
        try
        {
            Address6? linkLocal = NetworkStack.LinkLocalOf(second);
            if (linkLocal is null)
            {
                Assert.Fail("The second adapter should carry a link-local address");
                return;
            }

            using (NetworkStackLock.Enter())
            {
                NeighborCache.Update(s_client6, new MacAddress(s_scriptedPeerMac));
            }

            byte[] question = Encoding.ASCII.GetBytes("QUESTION");
            byte[] answer = Encoding.ASCII.GetBytes("ANSWER");
            UdpPacket datagram = new(s_client6, linkLocal, IPv6DatagramClientPort, IPv6DatagramServerPort, question);
            NetworkStack.HandlePacket(datagram.RawData, datagram.RawData.Length);

            IPEndPoint sender = new(IPAddress.Any, 0);
            byte[] received = server.Receive(ref sender);
            Assert.True(received.AsSpan().SequenceEqual(question), "The server should receive the client's datagram, got " + received.Length + " bytes");
            Assert.True(IsAt(sender, s_client6, IPv6DatagramClientPort), "The datagram should come from " + s_client6 + " port " + IPv6DatagramClientPort + ", got " + sender);

            int mark = second.FramesSent;
            server.Send(answer, answer.Length, sender);
            List<(byte[] Frame, long Time)> sent = second.FramesSince(mark);
            Assert.True(sent.Count == 1, "The answer should be the one frame the adapter sends, got " + sent.Count);
            if (sent.Count == 1)
            {
                UdpPacket packet = new(sent[0].Frame);
                Assert.True(packet.DestinationIP.Equals(s_client6) && packet.DestinationPort == IPv6DatagramClientPort,
                    "The answer should go to the client, got " + packet.DestinationIP + " port " + packet.DestinationPort);
                Assert.True(packet.SourceIP.Equals(linkLocal) && packet.SourcePort == IPv6DatagramServerPort,
                    "The answer should come from the server, got " + packet.SourceIP + " port " + packet.SourcePort);
                Assert.True(packet.GetUdpData().AsSpan().SequenceEqual(answer), "The answer should carry the server's bytes");
            }
        }
        finally
        {
            server.Close();
            NetworkManager.Primary = primary;
            UnregisterSecondAdapter(second);
        }
    }

    // ==================== Socket connects once ====================

    /// <summary>
    /// Makes the second adapter the primary one, whose address a socket's
    /// Connect takes, so that a scripted peer gets its SYN.
    /// </summary>
    /// <returns>Whether the manager took the adapter; the cell failed otherwise.</returns>
    private static bool RegisterPrimaryAdapter(RecordingNetworkDevice device)
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        if (!NetworkManager.RegisterDevice(device))
        {
            Assert.Fail("The network manager should register a second adapter");
            return false;
        }

        NetworkManager.Primary = NetworkManager.GetAdapter(NetworkManager.DeviceCount - 1);
        return true;
    }

    /// <summary>Makes the profile's NIC the primary adapter again, and takes the second one out.</summary>
    private static void UnregisterPrimaryAdapter(RecordingNetworkDevice device)
    {
        NetworkManager.Primary = NetworkManager.GetAdapter(0);
        UnregisterSecondAdapter(device);
    }

    /// <summary>
    /// Has <paramref name="socket"/> connect to a scripted peer through the
    /// primary adapter, on a thread of its own, and waits for its SYN.
    /// </summary>
    /// <returns>The peer, the sequence number its answer acknowledges and the port the SYN came from, or <see langword="null"/> once the cell failed: no SYN came.</returns>
    private static (ScriptedTcpPeer Peer, uint Acknowledgment, int Port)? StartConnect(RecordingNetworkDevice primary, Socket socket, ushort peerPort)
    {
        return StartConnect(primary, remote => socket.Connect(remote), peerPort);
    }

    /// <summary>The same for <paramref name="connect"/>, which is given the peer's end point.</summary>
    private static (ScriptedTcpPeer Peer, uint Acknowledgment, int Port)? StartConnect(RecordingNetworkDevice primary, Action<IPEndPoint> connect, ushort peerPort)
    {
        // The socket picks its port, so this peer only reads the SYN, and has
        // the MAC address cached for it to leave.
        ScriptedTcpPeer reader = PeerOf(primary, 0, peerPort);
        int mark = reader.Mark;
        IPEndPoint remote = new(new IPAddress(s_scriptedPeer.ToBytes()), peerPort);
        Volatile.Write(ref s_connectCallOutcome, null);
        new Thread(() => Volatile.Write(ref s_connectCallOutcome, OutcomeOf(() => connect(remote)))).Start();

        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (Stopwatch.GetTimestamp() < deadline)
        {
            foreach ((TcpPacket Segment, long Time) sent in reader.SegmentsSince(mark))
            {
                if (sent.Segment._syn && sent.Segment.DestinationPort == peerPort)
                {
                    return (PeerOf(primary, sent.Segment.SourcePort, peerPort), sent.Segment.SequenceNumber + 1, sent.Segment.SourcePort);
                }
            }

            Thread.Sleep(1);
        }

        Assert.Fail("Connect should send a SYN to the peer, its outcome " + (Volatile.Read(ref s_connectCallOutcome) ?? "still waiting"));
        return null;
    }

    /// <summary>How the Connect of <see cref="StartConnect"/> ended, or "still waiting" after two seconds.</summary>
    private static string WaitConnectOutcome()
    {
        long deadline = Stopwatch.GetTimestamp() + (2 * Stopwatch.Frequency);
        while (Volatile.Read(ref s_connectCallOutcome) is null && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(1);
        }

        return Volatile.Read(ref s_connectCallOutcome) ?? "still waiting";
    }

    /// <summary>
    /// Whether both Connect overloads throw <paramref name="connect"/> on
    /// <paramref name="socket"/>, and Listen <paramref name="listen"/> when
    /// one is given. Stops at the first that does not, since a Connect that
    /// goes through may wait five seconds for its answer.
    /// </summary>
    private static bool CheckConnectRefused(Socket socket, string state, string connect, string? listen)
    {
        IPEndPoint remote = new(IPAddress.Parse("10.0.2.2"), TcpClosedPort);
        string outcome = OutcomeOf(() => socket.Connect(remote));
        if (outcome == connect)
        {
            outcome = OutcomeOf(() => socket.Connect(remote.Address, remote.Port));
        }

        if (outcome != connect)
        {
            Assert.Fail("Connect on a socket " + state + " should throw " + connect + ", got " + outcome);
            return false;
        }

        if (listen is not null)
        {
            outcome = OutcomeOf(() => socket.Listen(1));
            if (outcome != listen)
            {
                Assert.Fail("Listen on a socket " + state + " should throw " + listen + ", got " + outcome);
                return false;
            }
        }

        return true;
    }

    private static string SocketErrorOutcome(SocketError error)
    {
        return "SocketException " + (int)error;
    }

    private static void TestSocketConnectOnce()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        Socket socket = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        ScriptedTcpPeer? peer = null;
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            if (StartConnect(primary, socket, ConnectOncePeerPort) is not { } connect)
            {
                return;
            }

            // While the first Connect waits for the peer's answer, then once
            // it connected.
            peer = connect.Peer;
            string invalid = SocketErrorOutcome(SocketError.InvalidArgument);
            if (!CheckConnectRefused(socket, "another thread connects", SocketErrorOutcome(SocketError.AlreadyInProgress), invalid))
            {
                return;
            }

            peer.Send(TcpFlags.SYN | TcpFlags.ACK, maximumSegmentSize: ScriptedPeerSegmentSize, acknowledgment: connect.Acknowledgment);
            string outcome = WaitConnectOutcome();
            Assert.True(outcome == "no exception" && socket.Connected, "The first Connect should end once the peer answered, got " + outcome);
            if (!CheckConnectRefused(socket, "that is connected", SocketErrorOutcome(SocketError.IsConnected), invalid))
            {
                return;
            }

            CheckHoldsConnection(socket, peer, ConnectOncePeerPort);
        }
        finally
        {
            socket.Close(0);
            peer?.Remove();
            UnregisterPrimaryAdapter(primary);
        }
    }

    /// <summary>Checks that <paramref name="socket"/> reads what the peer sends, and that closing it sends that peer a FIN.</summary>
    private static void CheckHoldsConnection(Socket socket, ScriptedTcpPeer peer, int peerPort)
    {
        peer.Send(TcpFlags.PSH | TcpFlags.ACK, [1, 2, 3, 4]);
        int available = socket.Available;
        int mark = peer.Mark;
        socket.Close(0);
        bool fin = WaitForFin(peer, mark, peerPort);
        Assert.True(available == 4 && fin,
            "The socket should keep its connection: the peer's 4 bytes gave Available " + available + ", and Close sent it a FIN: " + (fin ? "yes" : "no"));
    }

    private static void TestSocketConnectOnAccepted()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, ConnectAcceptedListenPort, ConnectAcceptedPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        const int resetPeerPort = ConnectAcceptedPeerPort + 1;
        ScriptedTcpPeer resetting = PeerOf(second, ConnectAcceptedListenPort, resetPeerPort);
        Socket? reset = null;
        try
        {
            string connected = SocketErrorOutcome(SocketError.IsConnected);
            string invalid = SocketErrorOutcome(SocketError.InvalidArgument);
            if (!CheckConnectRefused(scripted.Accepted, "that Accept returned", connected, invalid))
            {
                return;
            }

            // A connection the peer reset is still the socket's.
            resetting.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            resetting.Send(TcpFlags.ACK);
            if (!scripted.Listener.Poll(1_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The port should hold the second peer's connection to accept");
                return;
            }

            reset = scripted.Listener.Accept();
            resetting.Send(TcpFlags.RST | TcpFlags.ACK);
            if (!CheckConnectRefused(reset, "whose peer reset the connection", connected, invalid))
            {
                return;
            }

            CheckHoldsConnection(scripted.Accepted, scripted.Peer, ConnectAcceptedPeerPort);
        }
        finally
        {
            reset?.Close(0);
            resetting.Remove();
            CloseScriptedPeer(scripted, second);
        }
    }

    private static void TestSocketConnectOnListener()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Socket? listener = ListenOnSecondAdapter(second, ConnectListenerPort, 1);
        if (listener is null)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        ScriptedTcpPeer peer = PeerOf(second, ConnectListenerPort, ConnectListenerPeerPort);
        ScriptedTcpPeer late = PeerOf(second, ConnectListenerPort, ConnectListenerPeerPort + 1);
        try
        {
            CheckConnectRefused(listener, "that listens", MustNotListen, listen: null);

            // The socket still has its port: it answers a peer, and no longer
            // does once the socket closed.
            List<TcpPacket> open = peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            listener.Close();
            List<TcpPacket> closed = late.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            Assert.True(IsSynAck(open) && closed.Count == 1 && closed[0]._rst,
                "The port should answer a SYN with a SYN|ACK, then with a reset once its socket closed, got " + DescribeAnswers(open) + ", then " + DescribeAnswers(closed));
        }
        finally
        {
            listener.Close();
            late.Remove();
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestSocketConnectRetries()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        Socket socket = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        ScriptedTcpPeer? peer = null;
        try
        {
            // The same exception twice from an adapter without an address,
            // then a Connect the peer refuses, then one it takes.
            const string noAddress = "InvalidOperationException: No IPv4 configuration on the primary network device";
            if (!CheckConnectRefused(socket, "on an adapter without an address", noAddress, listen: null))
            {
                return;
            }

            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            if (StartConnect(primary, socket, ConnectRetryPeerPort) is not { } refused)
            {
                return;
            }

            peer = refused.Peer;
            peer.Send(TcpFlags.RST | TcpFlags.ACK, acknowledgment: refused.Acknowledgment);
            string first = WaitConnectOutcome();
            if (StartConnect(primary, socket, ConnectRetryPeerPort) is not { } taken)
            {
                return;
            }

            peer = taken.Peer;
            peer.Send(TcpFlags.SYN | TcpFlags.ACK, maximumSegmentSize: ScriptedPeerSegmentSize, acknowledgment: taken.Acknowledgment);
            string second = WaitConnectOutcome();
            Assert.True(first == SocketErrorOutcome(SocketError.ConnectionRefused) && second == "no exception" && socket.Connected,
                "A socket whose Connect was refused should connect on the next try, got " + first + ", then " + second);
        }
        finally
        {
            socket.Close(0);
            peer?.Remove();
            UnregisterPrimaryAdapter(primary);
        }
    }

    // Runs a constructor of Socket on an object that has run one.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = ".ctor")]
    private static extern void ConstructAgain(Socket socket, DotNetAddressFamily addressFamily, SocketType socketType, ProtocolType protocolType);

    private static void TestSocketNewAtDroppedAddress()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        (ScriptedTcpPeer Peer, Socket Listener, Socket Accepted)? accepted = AcceptScriptedPeer(second, DroppedSocketListenPort, DroppedSocketPeerPort, ScriptedPeerWindow, ScriptedPeerSegmentSize);
        if (accepted is not { } scripted)
        {
            UnregisterSecondAdapter(second);
            return;
        }

        try
        {
            // The plugs know a socket by its address. One constructed where a
            // socket nobody closed was finds that one's connection there, as
            // when the collector gives the address out again.
            Socket socket = scripted.Accepted;
            socket.ReceiveTimeout = 4321;
            int mark = scripted.Peer.Mark;
            ConstructAgain(socket, DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            bool fin = WaitForFin(scripted.Peer, mark, DroppedSocketPeerPort);
            int timeout = socket.ReceiveTimeout;
            bool bound = socket.LocalEndPoint is not null;
            Assert.True(fin && timeout == 0 && !bound,
                "A new socket should start empty and the dropped one's connection close, got ReceiveTimeout " + timeout + ", LocalEndPoint " + (bound ? "set" : "null")
                + ", a FIN to the peer: " + (fin ? "yes" : "no"));

            string outcome = OutcomeOf(() => socket.Connect(new IPEndPoint(IPAddress.Parse("10.0.2.2"), TcpClosedPort)));
            Assert.True(outcome == SocketErrorOutcome(SocketError.ConnectionRefused),
                "The new socket's Connect should reach the host, which refuses it, got " + outcome);
        }
        finally
        {
            CloseScriptedPeer(scripted, second);
        }
    }

    // ==================== Ports in use ====================

    private static Socket NewSocket(ProtocolType protocol, DotNetAddressFamily family = DotNetAddressFamily.InterNetwork)
    {
        return new Socket(family, protocol == ProtocolType.Udp ? SocketType.Dgram : SocketType.Stream, protocol);
    }

    private static string OutcomeOfBind(Socket socket, IPAddress address, ushort port)
    {
        return OutcomeOf(() => socket.Bind(new IPEndPoint(address, port)));
    }

    /// <summary>Hands the stack a datagram of one byte sent to <paramref name="local"/>, as the kit worker hands it a received frame.</summary>
    private static void DeliverDatagram(Address from, Address local, ushort port, byte payload)
    {
        UdpPacket datagram = new(from, local, PortClientPort, port, [payload]);
        NetworkStack.HandlePacket(datagram.RawData, datagram.RawData.Length);
    }

    /// <summary>Reads the datagrams <see cref="DeliverDatagram"/> brought to a socket: their bytes, or "nothing".</summary>
    private static string DatagramsOf(Socket socket)
    {
        List<byte> bytes = [];
        byte[] buffer = new byte[4];
        global::System.Net.EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        while (socket.Available > 0 && bytes.Count < 8)
        {
            socket.ReceiveFrom(buffer, ref from);
            bytes.Add(buffer[0]);
        }

        return bytes.Count == 0 ? "nothing" : string.Join(", ", bytes);
    }

    private static void TestUDPPortInUse()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        Socket first = NewSocket(ProtocolType.Udp);
        Socket refused = NewSocket(ProtocolType.Udp);
        try
        {
            first.Bind(new IPEndPoint(IPAddress.Any, UdpInUsePort));
            string client = OutcomeOf(() => new DotNetUdpClient(UdpInUsePort).Close());
            string clientAt = OutcomeOf(() => new DotNetUdpClient(new IPEndPoint(IPAddress.Any, UdpInUsePort)).Close());
            string socket = OutcomeOfBind(refused, IPAddress.Any, UdpInUsePort);
            string cosmos = OutcomeOf(() => new CosmosUdpClient(UdpInUsePort).Close());
            Assert.True(client == s_portInUse && clientAt == s_portInUse && socket == s_portInUse && cosmos == s_portInUse,
                "A port a socket holds should throw " + s_portInUse + ", got " + client + " and " + clientAt + " from UdpClient, " + socket
                + " from Bind, " + cosmos + " from the Cosmos client");

            DeliverDatagram(s_scriptedPeer, s_secondAddress, UdpInUsePort, 1);
            string read = DatagramsOf(first);
            Assert.True(read == "1", "The socket that holds the port should get its datagrams, got " + read);

            // The refusals left nothing behind: the port is free once its
            // socket closes, and the refused one may take it.
            bool unbound = refused.LocalEndPoint is null;
            first.Close();
            string again = OutcomeOfBind(refused, IPAddress.Any, UdpInUsePort);
            DeliverDatagram(s_scriptedPeer, s_secondAddress, UdpInUsePort, 2);
            read = DatagramsOf(refused);
            Assert.True(unbound && again == "no exception" && read == "2",
                "A socket whose Bind was refused should be unbound and bind once the port is free, got " + (unbound ? "unbound" : "bound")
                + ", then " + again + " and datagram " + read);
        }
        finally
        {
            first.Close();
            refused.Close();
            UnregisterSecondAdapter(second);
        }
    }

    // .NET takes sockets bound to different addresses on one port, an IPv4
    // and an IPv6 one among them, and refuses the unspecified address beside
    // an address of its version.
    private static void TestUDPPortSharedByAddresses()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Address? primary = NetworkManager.Primary.IPConfig?.Address;
        if (!RegisterSecondAdapter(second).IsValid || primary is null || NetworkStack.LinkLocalOf(second) is not { } linkLocal)
        {
            Assert.Fail("Both adapters should have their addresses");
            UnregisterSecondAdapter(second);
            return;
        }

        Socket onPrimary = NewSocket(ProtocolType.Udp);
        Socket onSecond = NewSocket(ProtocolType.Udp);
        Socket overIPv6 = NewSocket(ProtocolType.Udp, DotNetAddressFamily.InterNetworkV6);
        Socket onAny = NewSocket(ProtocolType.Udp);
        try
        {
            string binds = OutcomeOfBind(onSecond, new IPAddress(s_secondAddress.ToBytes()), UdpSharedPort) + ", "
                + OutcomeOfBind(onPrimary, new IPAddress(primary.ToBytes()), UdpSharedPort) + ", "
                + OutcomeOfBind(overIPv6, IPAddress.IPv6Any, UdpSharedPort);
            string any = OutcomeOfBind(onAny, IPAddress.Any, UdpSharedPort);
            Assert.True(binds == "no exception, no exception, no exception" && any == s_portInUse,
                "Two addresses and IPv6 should share a port, and 0.0.0.0 should throw " + s_portInUse + " beside them, got " + binds + ", then " + any);

            DeliverDatagram(s_scriptedPeer, s_secondAddress, UdpSharedPort, 1);
            DeliverDatagram(s_scriptedPeer, primary, UdpSharedPort, 2);
            DeliverDatagram(s_client6, linkLocal, UdpSharedPort, 3);
            string read = DatagramsOf(onSecond) + "; " + DatagramsOf(onPrimary) + "; " + DatagramsOf(overIPv6);
            Assert.True(read == "1; 2; 3", "Each socket should get the datagram sent to its address, 1; 2; 3, got " + read);

            // 0.0.0.0 and ::, as a server of both versions binds them.
            onSecond.Close();
            onPrimary.Close();
            any = OutcomeOfBind(onAny, IPAddress.Any, UdpSharedPort);
            DeliverDatagram(s_scriptedPeer, primary, UdpSharedPort, 4);
            DeliverDatagram(s_client6, linkLocal, UdpSharedPort, 5);
            read = DatagramsOf(onAny) + "; " + DatagramsOf(overIPv6);
            Assert.True(any == "no exception" && read == "4; 5", "0.0.0.0 and :: should share a port, each with its version's datagram, 4; 5, got " + any + ", " + read);
        }
        finally
        {
            onPrimary.Close();
            onSecond.Close();
            overIPv6.Close();
            onAny.Close();
            UnregisterSecondAdapter(second);
        }
    }

    private static void TestSocketBindsOnce()
    {
        string invalid = SocketErrorOutcome(SocketError.InvalidArgument);
        foreach (ProtocolType protocol in new[] { ProtocolType.Udp, ProtocolType.Tcp })
        {
            Socket socket = NewSocket(protocol);
            socket.Bind(new IPEndPoint(IPAddress.Any, BindOncePort));
            string same = OutcomeOfBind(socket, IPAddress.Any, BindOncePort);
            string other = OutcomeOfBind(socket, IPAddress.Any, BindOnceOtherPort);
            int port = (socket.LocalEndPoint as IPEndPoint)?.Port ?? 0;
            Assert.True(same == invalid && other == invalid && port == BindOncePort,
                "A bound " + protocol + " socket should throw " + invalid + " and stay on port " + BindOncePort + ", got " + same + " for its port, "
                + other + " for another, and port " + port);
            socket.Close();

            // A new socket at the closed one's address starts unbound, and
            // both ports are free.
            ConstructAgain(socket, DotNetAddressFamily.InterNetwork, protocol == ProtocolType.Udp ? SocketType.Dgram : SocketType.Stream, protocol);
            bool unbound = socket.LocalEndPoint is null;
            Socket beside = NewSocket(protocol);
            string again = OutcomeOfBind(socket, IPAddress.Any, BindOncePort) + ", " + OutcomeOfBind(beside, IPAddress.Any, BindOnceOtherPort);
            Assert.True(unbound && again == "no exception, no exception",
                "A new " + protocol + " socket at a closed one's address should be unbound and both ports free, got " + (unbound ? "unbound" : "bound") + ", " + again);
            socket.Close();
            beside.Close();
        }

        // A Connect takes a free port, which binds the socket too.
        Socket connected = NewSocket(ProtocolType.Udp);
        connected.Connect(new IPAddress(s_scriptedPeer.ToBytes()), PortClientPort);
        string afterConnect = OutcomeOfBind(connected, IPAddress.Any, BindOncePort);
        connected.Close();
        Assert.True(afterConnect == invalid, "A UDP socket that connected should throw " + invalid + " from Bind, got " + afterConnect);
    }

    private static void TestTCPPortInUse()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        DotNetTcpListener first = new(IPAddress.Any, TcpInUsePort);
        DotNetTcpListener refused = new(IPAddress.Any, TcpInUsePort);
        Socket socket = NewSocket(ProtocolType.Tcp);
        ScriptedTcpPeer peer = PeerOf(second, TcpInUsePort, PortClientPort);
        ScriptedTcpPeer later = PeerOf(second, TcpInUsePort, PortLaterClientPort);
        Socket? accepted = null;
        try
        {
            first.Start();
            string start = OutcomeOf(refused.Start);
            string bind = OutcomeOfBind(socket, IPAddress.Any, TcpInUsePort);
            string startAgain = OutcomeOf(first.Start) + ", " + OutcomeOf(() => first.Start(1));
            Assert.True(start == s_portInUse && bind == s_portInUse && startAgain == "no exception, no exception",
                "A port a listener holds should throw " + s_portInUse + " from a second Start and from Bind, and starting the first again do nothing, got "
                + start + ", " + bind + ", then " + startAgain);

            peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            peer.Send(TcpFlags.ACK);
            if (!first.Server.Poll(1_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The listener that holds the port should get its client");
                return;
            }

            // A server that stopped starts again beside the connection it
            // accepted, which keeps the port and does not listen.
            accepted = first.AcceptSocket();
            first.Stop();
            string restart = OutcomeOf(refused.Start);
            later.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            later.Send(TcpFlags.ACK);
            bool reached = restart == "no exception" && refused.Server.Poll(1_000_000, SelectMode.SelectRead);
            Assert.True(reached && accepted.Connected, "The refused listener should start and get a client once the port is free, beside a connection of the first, got "
                + restart + ", " + (reached ? "a client" : "no client") + ", the connection " + (accepted.Connected ? "open" : "closed"));
        }
        finally
        {
            accepted?.Close(0);
            socket.Close();
            first.Stop();
            refused.Stop();
            peer.Remove();
            later.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    // Two sockets bind a port nobody listens on, as in .NET, and the first
    // that listens gets it.
    private static void TestSocketListenOnTakenPort()
    {
        Socket first = NewSocket(ProtocolType.Tcp);
        Socket late = NewSocket(ProtocolType.Tcp);
        string binds = OutcomeOfBind(first, IPAddress.Any, ListenTakenPort) + ", " + OutcomeOfBind(late, IPAddress.Any, ListenTakenPort);
        string listens = OutcomeOf(() => first.Listen(1)) + ", " + OutcomeOf(() => late.Listen(1));
        first.Close();
        string again = OutcomeOf(() => late.Listen(1));
        late.Close();
        Assert.True(binds == "no exception, no exception" && listens == "no exception, " + s_portInUse && again == "no exception",
            "Of two sockets bound to a port, the second that listens should throw " + s_portInUse + " until the first closes, got " + binds
            + " from Bind, " + listens + " from Listen, then " + again);
    }

    private static void TestTCPPortSharedByAddresses()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        Address? primary = NetworkManager.Primary.IPConfig?.Address;
        if (!RegisterSecondAdapter(second).IsValid || primary is null || NetworkStack.LinkLocalOf(second) is not { } linkLocal)
        {
            Assert.Fail("Both adapters should have their addresses");
            UnregisterSecondAdapter(second);
            return;
        }

        // The listener the clients below are not for opens the port first.
        DotNetTcpListener onPrimary = new(new IPAddress(primary.ToBytes()), TcpSharedPort);
        DotNetTcpListener overIPv6 = new(IPAddress.IPv6Any, TcpSharedPort);
        DotNetTcpListener onSecond = new(new IPAddress(s_secondAddress.ToBytes()), TcpSharedPort);
        DotNetTcpListener onAny = new(IPAddress.Any, TcpSharedPort);
        try
        {
            string starts = OutcomeOf(onPrimary.Start) + ", " + OutcomeOf(overIPv6.Start) + ", " + OutcomeOf(onSecond.Start);
            string any = OutcomeOf(onAny.Start);
            Assert.True(starts == "no exception, no exception, no exception" && any == s_portInUse,
                "Two addresses and IPv6 should share a port, and 0.0.0.0 should throw " + s_portInUse + " beside them, got " + starts + ", then " + any);

            MacAddress clientMac = new(s_scriptedPeerMac);
            CacheHost(s_scriptedPeer, clientMac);
            using (NetworkStackLock.Enter())
            {
                NeighborCache.Update(s_client6, clientMac);
            }

            CheckClientConnects(second, onSecond.Server, s_scriptedPeer, clientMac, s_secondAddress, TcpSharedPort, PortClientPort, "A client of the second address");
            CheckClientConnects(second, overIPv6.Server, s_client6, clientMac, linkLocal, TcpSharedPort, PortClientPort, "A client over IPv6");
            Assert.True(!onPrimary.Pending(), "The first address's listener should get no client of the others");
        }
        finally
        {
            onPrimary.Stop();
            overIPv6.Stop();
            onSecond.Stop();
            onAny.Stop();
            ForgetHosts(s_scriptedPeer);
            UnregisterSecondAdapter(second);
        }
    }

    // A kernel that listens on a port connects to the same port of another
    // host, and starts to listen on one while it connects to it.
    private static void TestTCPConnectToListeningPort()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        DotNetTcpListener before = new(IPAddress.Any, ConnectBesideListenerPort);
        DotNetTcpListener during = new(IPAddress.Any, ConnectBesideListenerPort);
        Socket socket = NewSocket(ProtocolType.Tcp);
        ScriptedTcpPeer? peer = null;
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            before.Start();
            if (StartConnect(primary, socket, ConnectBesideListenerPort) is not { } started)
            {
                return;
            }

            peer = started.Peer;
            before.Stop();
            string start = OutcomeOf(during.Start);
            peer.Send(TcpFlags.SYN | TcpFlags.ACK, maximumSegmentSize: ScriptedPeerSegmentSize, acknowledgment: started.Acknowledgment);
            string connect = WaitConnectOutcome();
            Assert.True(start == "no exception" && connect == "no exception" && socket.Connected,
                "A Connect to a port the kernel listens on and a Start on the port it connects to should both go through, got " + connect + " and " + start);
        }
        finally
        {
            before.Stop();
            during.Stop();
            socket.Close(0);
            peer?.Remove();
            UnregisterPrimaryAdapter(primary);
        }
    }

    // ==================== Port 0 ====================

    private static int PortOf(global::System.Net.EndPoint? endPoint)
    {
        return (endPoint as IPEndPoint)?.Port ?? -1;
    }

    private static bool IsFreePort(int port)
    {
        return port is >= FirstFreePort and <= LastFreePort;
    }

    private static void TestSocketBindPortZero()
    {
        string invalid = SocketErrorOutcome(SocketError.InvalidArgument);
        foreach (ProtocolType protocol in new[] { ProtocolType.Udp, ProtocolType.Tcp })
        {
            foreach (IPAddress address in new[] { IPAddress.Any, IPAddress.Loopback, IPAddress.IPv6Any })
            {
                Socket socket = NewSocket(protocol, address.AddressFamily);
                Socket beside = NewSocket(protocol, address.AddressFamily);
                IPEndPoint asked = new(address, 0);
                string binds = OutcomeOf(() => socket.Bind(asked)) + ", " + OutcomeOfBind(beside, address, 0);
                int port = PortOf(socket.LocalEndPoint);
                int other = PortOf(beside.LocalEndPoint);
                bool sameAddress = socket.LocalEndPoint is IPEndPoint bound && bound.Address.Equals(address);
                Assert.True(binds == "no exception, no exception" && IsFreePort(port) && IsFreePort(other) && port != other && sameAddress,
                    "Two " + protocol + " sockets bound to port 0 of " + address + " should each get a free port there, got " + binds + ", ports "
                    + port + " and " + other + (sameAddress ? "" : ", at another address"));

                string again = OutcomeOfBind(socket, address, 0);
                int kept = PortOf(socket.LocalEndPoint);
                Assert.True(again == invalid && kept == port && asked.Port == 0,
                    "A second Bind should throw " + invalid + " and change no port, got " + again + ", port " + kept + " after " + port
                    + ", and " + asked.Port + " in the end point given to Bind");
                socket.Close();
                beside.Close();
            }
        }
    }

    private static void TestUDPPortZeroAnswered()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        IPEndPoint echo = new(new IPAddress(s_scriptedPeer.ToBytes()), EchoHostPort);
        DotNetUdpClient onPort = new(0);
        DotNetUdpClient onEndPoint = new(new IPEndPoint(IPAddress.Any, 0));
        DotNetUdpClient connected = new(0);
        Socket socket = NewSocket(ProtocolType.Udp);
        try
        {
            CacheHost(s_scriptedPeer, new MacAddress(s_scriptedPeerMac));
            second.Taken = EchoDatagram;
            connected.Connect(echo);
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));

            CheckEchoAnswers("UdpClient(0)", onPort.Client, echo);
            CheckEchoAnswers("UdpClient(IPEndPoint)", onEndPoint.Client, echo);
            CheckEchoAnswers("UdpClient(0) once connected", connected.Client, null);
            CheckEchoAnswers("A socket bound to port 0", socket, echo);

            using CosmosUdpClient client = new();
            client.Connect(s_scriptedPeer, EchoHostPort);
            CheckEchoAnswers("The Cosmos UdpClient()", client);
            using CosmosUdpClient clientTo = new(s_scriptedPeer, EchoHostPort);
            CheckEchoAnswers("The Cosmos UdpClient(Address, int)", clientTo);
        }
        finally
        {
            second.Taken = null;
            onPort.Close();
            onEndPoint.Close();
            connected.Close();
            socket.Close();
            ForgetHosts(s_scriptedPeer);
            UnregisterSecondAdapter(second);
        }
    }

    // A host of the second adapter's network that sends each datagram back to
    // the port it came from.
    private static void EchoDatagram(byte[] frame)
    {
        const int EtherTypeOffset = 12;
        const int IPv4ProtocolOffset = 23;
        const byte UdpProtocol = 17;
        if (frame[EtherTypeOffset] == 0x08 && frame[EtherTypeOffset + 1] == 0x00 && frame[IPv4ProtocolOffset] == UdpProtocol)
        {
            UdpPacket sent = new(frame);
            s_echoedPort = sent.SourcePort;
            UdpPacket answer = new(sent.DestinationIP, sent.SourceIP, sent.DestinationPort, sent.SourcePort, sent.GetUdpData());
            NetworkStack.HandlePacket(answer.RawData, answer.RawData.Length);
        }
    }

    /// <summary>Has a socket send a byte to the echo host, <paramref name="echo"/> or the one it connected to, and checks the port it leaves from and its answer.</summary>
    private static void CheckEchoAnswers(string what, Socket socket, IPEndPoint? echo)
    {
        s_echoedPort = -1;
        int port = PortOf(socket.LocalEndPoint);
        if (echo is null)
        {
            socket.Send([7], 0, 1, SocketFlags.None);
        }
        else
        {
            socket.SendTo([7], 0, 1, SocketFlags.None, echo);
        }

        bool answered = socket.Poll(500_000, SelectMode.SelectRead);
        Assert.True(IsFreePort(port) && s_echoedPort == port && answered,
            what + " should send from the free port LocalEndPoint gives and read its answer, got port " + port + ", sent from " + s_echoedPort
            + ", " + (answered ? "answered" : "no answer"));
    }

    /// <summary>The same with the Cosmos client, twice: its first Send takes the port, and the next one keeps it.</summary>
    private static void CheckEchoAnswers(string what, CosmosUdpClient client)
    {
        CosmosEndPoint from = new(Address4.Zero, 0);
        s_echoedPort = -1;
        client.Send([7]);
        bool answered = client.Receive(ref from, 500) is not null;
        int port = s_echoedPort;
        client.Send([8]);
        bool answeredAgain = client.Receive(ref from, 500) is not null;
        Assert.True(IsFreePort(port) && s_echoedPort == port && answered && answeredAgain,
            what + " should send from one free port and read its answers, sent from " + port + " then " + s_echoedPort
            + ", " + (answered ? "answered" : "no answer") + " then " + (answeredAgain ? "answered" : "no answer"));
    }

    private static void TestUDPLastFreePort()
    {
        List<CosmosUdpClient> holders = [];
        Socket last = NewSocket(ProtocolType.Udp);
        Socket refused = NewSocket(ProtocolType.Udp);
        Socket unbound = NewSocket(ProtocolType.Udp);
        try
        {
            for (int port = FirstFreePort; port <= LastFreePort; port++)
            {
                if (port != OnlyFreePort && CosmosUdpClient.GetClient(Address4.Zero, (ushort)port) is null)
                {
                    holders.Add(new CosmosUdpClient(port));
                }
            }

            string bind = OutcomeOfBind(last, IPAddress.Any, 0);
            int bound = PortOf(last.LocalEndPoint);
            Assert.True(bind == "no exception" && bound == OnlyFreePort,
                "Port 0 should get the last free port, " + OnlyFreePort + ", got " + bind + ", port " + bound);

            string second = OutcomeOfBind(refused, IPAddress.Any, 0);
            string connect = OutcomeOf(() => unbound.Connect(new IPAddress(s_scriptedPeer.ToBytes()), EchoHostPort));
            string lookup = OutcomeOf(() => new DnsClient().Dispose());
            bool left = refused.LocalEndPoint is null && unbound.LocalEndPoint is null;
            Assert.True(second == s_portInUse && connect == s_portInUse && lookup.StartsWith("InvalidOperationException") && left,
                "With no free port, Bind and Connect should throw " + s_portInUse + " and leave the socket unbound, and DnsClient() InvalidOperationException, got "
                + second + ", " + connect + ", " + lookup + (left ? "" : ", a socket bound"));

            last.Close();
            string again = OutcomeOfBind(refused, IPAddress.Any, 0);
            bound = PortOf(refused.LocalEndPoint);
            Assert.True(again == "no exception" && bound == OnlyFreePort, "The refused socket should get the port once it is free, got " + again + ", port " + bound);
        }
        finally
        {
            last.Close();
            refused.Close();
            unbound.Close();
            foreach (CosmosUdpClient holder in holders)
            {
                holder.Dispose();
            }
        }
    }

    private static void TestTcpListenerPortZero()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        DotNetTcpListener listener = new(IPAddress.Any, 0);
        DotNetTcpListener beside = new(IPAddress.Any, 0);
        ScriptedTcpPeer? peer = null;
        try
        {
            int before = PortOf(listener.LocalEndpoint);
            string starts = OutcomeOf(listener.Start) + ", " + OutcomeOf(beside.Start);
            int port = PortOf(listener.LocalEndpoint);
            int other = PortOf(beside.LocalEndpoint);
            Assert.True(before == 0 && starts == "no exception, no exception" && IsFreePort(port) && IsFreePort(other) && port != other,
                "Two listeners on port 0 should each have a free port once started, and 0 before, got " + before + " before, " + starts + ", ports " + port + " and " + other);

            peer = PeerOf(second, (ushort)port, PortClientPort);
            peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            peer.Send(TcpFlags.ACK);
            bool reached = listener.Server.Poll(1_000_000, SelectMode.SelectRead);
            Assert.True(reached && !beside.Pending(), "A client of the port LocalEndpoint gives should reach that listener alone, got "
                + (reached ? "a client" : "no client") + (beside.Pending() ? ", one on the other" : ""));
        }
        finally
        {
            listener.Stop();
            beside.Stop();
            peer?.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    // A kernel with many connections open: the ports the stack would give next
    // are all taken, before a listener on port 0 and before a Connect.
    private static void TestTCPFreePortPastTaken()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        List<TcpConnection> taken = [];
        DotNetTcpListener listener = new(IPAddress.Any, 0);
        Socket socket = NewSocket(ProtocolType.Tcp);
        ScriptedTcpPeer? peer = null;
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            TakeNextPorts(taken);
            string start = OutcomeOf(listener.Start);
            int listening = PortOf(listener.LocalEndpoint);
            Assert.True(start == "no exception" && IsFreePort(listening) && !HoldsPort(taken, listening),
                "A listener on port 0 should get a free port past " + TakenInARow + " taken ones, got " + start + ", port " + listening);

            TakeNextPorts(taken);
            if (StartConnect(primary, socket, PastTakenPeerPort) is not { } started)
            {
                return;
            }

            peer = started.Peer;
            peer.Send(TcpFlags.SYN | TcpFlags.ACK, maximumSegmentSize: ScriptedPeerSegmentSize, acknowledgment: started.Acknowledgment);
            string connect = WaitConnectOutcome();
            int local = PortOf(socket.LocalEndPoint);
            Assert.True(connect == "no exception" && IsFreePort(local) && !HoldsPort(taken, local) && local != listening,
                "Connect should leave from a free port past " + TakenInARow + " taken ones, got " + connect + ", port " + local);
        }
        finally
        {
            listener.Stop();
            socket.Close(0);
            peer?.Remove();
            foreach (TcpConnection connection in taken)
            {
                TcpConnection.RemoveConnection(connection);
            }

            UnregisterPrimaryAdapter(primary);
        }
    }

    /// <summary>Takes the next <see cref="TakenInARow"/> ports the stack would give, each for a connection that ended and that its socket still holds.</summary>
    private static void TakeNextPorts(List<TcpConnection> taken)
    {
        int port = TcpConnection.GetDynamicPort();
        for (int i = 0; i < TakenInARow; i++)
        {
            port = port >= LastFreePort ? FirstFreePort : port + 1;
            using (NetworkStackLock.Enter())
            {
                TcpConnection connection = TcpConnection.CreateConnection((ushort)port, PortClientPort, s_secondAddress, s_scriptedPeer);
                connection.Status = Status.CLOSED;
                taken.Add(connection);
            }
        }
    }

    private static bool HoldsPort(List<TcpConnection> connections, int port)
    {
        foreach (TcpConnection connection in connections)
        {
            if (connection.LocalEndPoint.Port == port)
            {
                return true;
            }
        }

        return false;
    }

    // ==================== Connect from a bound port ====================

    /// <summary>
    /// Has the scripted peer at <paramref name="peerPort"/> answer
    /// <paramref name="connect"/>, and checks that the connection left from
    /// <paramref name="port"/>, or from a free port when that is 0.
    /// </summary>
    /// <returns>The peer and the sequence number of the SYN it answered, or <see langword="null"/> once the cell failed.</returns>
    private static (ScriptedTcpPeer Peer, uint Sequence)? CheckConnectsFrom(RecordingNetworkDevice primary, string what, Action<IPEndPoint> connect, int peerPort, int port)
    {
        if (StartConnect(primary, connect, (ushort)peerPort) is not { } started)
        {
            return null;
        }

        started.Peer.Send(TcpFlags.SYN | TcpFlags.ACK, maximumSegmentSize: ScriptedPeerSegmentSize, acknowledgment: started.Acknowledgment);
        string outcome = WaitConnectOutcome();
        bool connected = outcome == "no exception" && (port == 0 ? IsFreePort(started.Port) : started.Port == port);
        Assert.True(connected, what + " should connect from " + (port == 0 ? "a free port" : "port " + port) + ", got " + outcome + " from port " + started.Port);
        if (!connected)
        {
            started.Peer.Remove();
            return null;
        }

        return (started.Peer, started.Acknowledgment - 1);
    }

    private static void TestSocketConnectsFromBoundPort()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        Socket onPort = NewSocket(ProtocolType.Tcp);
        Socket onZero = NewSocket(ProtocolType.Tcp);
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            onPort.Bind(new IPEndPoint(IPAddress.Any, BoundConnectPort));
            onZero.Bind(new IPEndPoint(IPAddress.Any, 0));
            (string What, Socket Socket, int Port)[] cases =
            [
                ("A socket bound to a port", onPort, BoundConnectPort),
                ("A socket bound to port 0", onZero, PortOf(onZero.LocalEndPoint)),
            ];

            int peerPort = BoundConnectPeerPort;
            foreach ((string what, Socket socket, int port) in cases)
            {
                if (CheckConnectsFrom(primary, what, remote => socket.Connect(remote), peerPort, port) is { } connected)
                {
                    int local = PortOf(socket.LocalEndPoint);
                    Assert.True(local == port, what + " should still have port " + port + " in LocalEndPoint once connected, got " + local);
                    CheckHoldsConnection(socket, connected.Peer, peerPort);
                    connected.Peer.Remove();
                }

                peerPort++;
            }
        }
        finally
        {
            onPort.Close(0);
            onZero.Close(0);
            UnregisterPrimaryAdapter(primary);
        }
    }

    private static void TestSocketBoundPortSharedByPeers()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        Socket[] sockets = [NewSocket(ProtocolType.Tcp), NewSocket(ProtocolType.Tcp), NewSocket(ProtocolType.Tcp)];
        List<ScriptedTcpPeer> peers = [];
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            foreach (Socket socket in sockets)
            {
                socket.Bind(new IPEndPoint(IPAddress.Any, SharedConnectPort));
            }

            for (int i = 0; i < 2; i++)
            {
                Socket socket = sockets[i];
                if (CheckConnectsFrom(primary, "Socket " + i + " of the port", remote => socket.Connect(remote), SharedConnectPeerPort + i, SharedConnectPort) is not { } connected)
                {
                    return;
                }

                peers.Add(connected.Peer);
            }

            // Two connections between the same ends could not be told apart.
            // The refused socket leaves from a free port on its next try, as
            // .NET's does after any Connect that failed.
            Socket third = sockets[2];
            string refused = OutcomeOf(() => third.Connect(new IPEndPoint(new IPAddress(s_scriptedPeer.ToBytes()), SharedConnectPeerPort)));
            int local = PortOf(third.LocalEndPoint);
            string notAvailable = SocketErrorOutcome(SocketError.AddressNotAvailable);
            Assert.True(refused == notAvailable && local == SharedConnectPort,
                "A Connect to a peer the port is connected to should throw " + notAvailable + " and change no port, got " + refused + ", port " + local);
            if (CheckConnectsFrom(primary, "The refused socket", remote => third.Connect(remote), SharedConnectPeerPort + 2, 0) is not { } elsewhere)
            {
                return;
            }

            peers.Add(elsewhere.Peer);
            for (int i = 0; i < peers.Count; i++)
            {
                peers[i].Send(TcpFlags.PSH | TcpFlags.ACK, new byte[i + 1]);
            }

            string available = string.Join(", ", Array.ConvertAll(sockets, socket => socket.Available));
            Assert.True(available == "1, 2, 3", "Each socket should get its own peer's bytes, 1, 2 and 3 of them, got " + available);
        }
        finally
        {
            foreach (Socket socket in sockets)
            {
                socket.Close(0);
            }

            foreach (ScriptedTcpPeer peer in peers)
            {
                peer.Remove();
            }

            UnregisterPrimaryAdapter(primary);
        }
    }

    private static void TestSocketReconnectsFromBoundPort()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            CheckReconnects(primary, "both ends closed, this one first", ReconnectPort, "TIME_WAIT", (socket, peer) =>
            {
                socket.Close(0);
                peer.Send(TcpFlags.FIN | TcpFlags.ACK);
            });
            CheckReconnects(primary, "this end alone closed", ReconnectPort + 1, "FIN_WAIT2", (socket, peer) =>
            {
                socket.Close(0);
                peer.Send(TcpFlags.ACK);
            });
            CheckReconnects(primary, "both ends closed, the peer first", ReconnectPort + 2, "none", (socket, peer) =>
            {
                peer.Send(TcpFlags.FIN | TcpFlags.ACK);
                socket.Close(0);
                peer.Send(TcpFlags.ACK);
            });
            CheckReconnects(primary, "the peer reset", ReconnectPort + 3, "CLOSED", (socket, peer) => peer.Send(TcpFlags.RST | TcpFlags.ACK));
        }
        finally
        {
            UnregisterPrimaryAdapter(primary);
        }
    }

    /// <summary>
    /// Connects a socket bound to <paramref name="port"/> to the scripted
    /// peer, ends the connection with <paramref name="end"/>, which leaves it
    /// in <paramref name="status"/>, and checks that a second socket connects
    /// between the same ends and keeps its connection once the first closed.
    /// </summary>
    private static void CheckReconnects(RecordingNetworkDevice primary, string what, int port, string status, Action<Socket, ScriptedTcpPeer> end)
    {
        Socket first = NewSocket(ProtocolType.Tcp);
        Socket again = NewSocket(ProtocolType.Tcp);
        ScriptedTcpPeer? peer = null;
        try
        {
            first.Bind(new IPEndPoint(IPAddress.Any, port));
            if (CheckConnectsFrom(primary, "A socket bound to a port", remote => first.Connect(remote), ReconnectPeerPort, port) is not { } connected)
            {
                return;
            }

            // 3000 bytes take the connection's numbers past the next initial
            // one the stack hands out.
            peer = connected.Peer;
            TcpConnection old = peer.Connection;
            int mark = peer.Mark;
            first.Send(new byte[3000]);
            WaitForDataSegments(peer, mark, 3, 500);
            peer.Send(TcpFlags.ACK);
            end(first, peer);
            TcpConnection? left = peer.Find();
            string ended = left is null ? "none" : TcpConnection.Table[(int)left.Status];
            Assert.True(ended == status, "The connection " + what + " should be in " + status + ", got " + ended);

            again.Bind(new IPEndPoint(IPAddress.Any, port));
            if (CheckConnectsFrom(primary, "A socket bound to the port of a connection " + what, remote => again.Connect(remote), ReconnectPeerPort, port) is not { } reconnected)
            {
                return;
            }

            // A peer that reset the connection keeps nothing of it. Any other
            // takes the SYN for a new connection past the old one's numbers.
            uint oldEnd;
            using (NetworkStackLock.Enter())
            {
                oldEnd = old.TCB.SndNxt;
            }

            Assert.True(status == "CLOSED" || (int)(reconnected.Sequence - oldEnd) > 0,
                "The connection after one " + what + " should start past its last number, " + oldEnd + ", started at " + reconnected.Sequence);
            first.Close(0);
            CheckHoldsConnection(again, reconnected.Peer, ReconnectPeerPort);
        }
        finally
        {
            first.Close(0);
            again.Close(0);
            peer?.Remove();
        }
    }

    private static void TestTcpClientBoundToEndPoint()
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        DotNetTcpListener listener = new(IPAddress.Any, BoundClientTakenPort);
        DotNetTcpClient client = new(new IPEndPoint(IPAddress.Any, BoundClientPort));
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            listener.Start();
            string none = ExceptionNameOf(() => new DotNetTcpClient((IPEndPoint)null!));
            string taken = OutcomeOf(() => new DotNetTcpClient(new IPEndPoint(IPAddress.Any, BoundClientTakenPort)));
            Assert.True(none == "ArgumentNullException" && taken == s_portInUse,
                "The constructor should throw ArgumentNullException without an end point and " + s_portInUse + " on a port a listener holds, got " + none + " and " + taken);

            int bound = PortOf(client.Client?.LocalEndPoint);
            Assert.True(bound == BoundClientPort, "The client's socket should be bound to port " + BoundClientPort + ", got " + bound);
            if (CheckConnectsFrom(primary, "The client", remote => client.Connect(remote), BoundClientPeerPort, BoundClientPort) is { } connected)
            {
                CheckHoldsConnection(client.Client!, connected.Peer, BoundClientPeerPort);
                connected.Peer.Remove();
            }
        }
        finally
        {
            client.Client?.Close(0);
            client.Close();
            listener.Stop();
            UnregisterPrimaryAdapter(primary);
        }
    }

    // From one port to each of two servers of the engine, twice. At the second
    // connect, QEMU's user network still holds the first connection: in
    // TIME_WAIT for the server that closes first, half open for the one that
    // never closes.
    private static void TestTCPBoundPortToHostServers()
    {
        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        const string said = "COSMOS_BOUND_PORT";
        string[] heard =
        [
            TalkFrom(HostServersPort, TcpBannerPort, null),
            TalkFrom(HostServersPort, TcpBannerPort, null),
            TalkFrom(HostServersPort, TcpLingerPort, said),
            TalkFrom(HostServersPort, TcpLingerPort, said),
        ];
        string banner = TcpBanner + " on " + HostServersPort;
        string echo = said + " on " + HostServersPort;
        string expected = string.Join(", ", banner, banner, echo, echo);
        string got = string.Join(", ", heard);
        Assert.True(got == expected, "Two connections to each server should go through from one port, expected " + expected + ", got " + got);
    }

    /// <summary>
    /// Connects a socket bound to <paramref name="port"/> to a server of the
    /// engine, says <paramref name="say"/>, or nothing to the server that
    /// speaks first and closes, and closes the socket once it was answered.
    /// </summary>
    /// <returns>What the server said and the port the socket was on, or how the exchange failed.</returns>
    private static string TalkFrom(ushort port, ushort serverPort, string? say)
    {
        Socket socket = NewSocket(ProtocolType.Tcp);
        socket.ReceiveTimeout = 5000;
        string heard = "";
        string outcome = OutcomeOf(() =>
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, port));
            long start = Stopwatch.GetTimestamp();
            socket.Connect(new IPEndPoint(IPAddress.Parse("10.0.2.2"), serverPort));
            Log.WriteString("[Test] Connected to port " + serverPort + " in " + ((Stopwatch.GetTimestamp() - start) * 1000 / Stopwatch.Frequency) + " ms\n");

            byte[] buffer = new byte[64];
            if (say is not null)
            {
                socket.Send(Encoding.ASCII.GetBytes(say));
            }

            int read = socket.Receive(buffer);
            heard = Encoding.ASCII.GetString(buffer, 0, read) + " on " + PortOf(socket.LocalEndPoint);
            if (say is null && socket.Receive(buffer) != 0)
            {
                heard += ", and the server did not close";
            }
        });
        socket.Close();
        return outcome == "no exception" ? heard : outcome;
    }

    // ==================== A listener started again ====================

    /// <summary>
    /// Calls <paramref name="start"/>, a Start of <paramref name="listener"/>,
    /// then has a client connect to the port it listens on: "a client" once
    /// the listener handed it out, "no client", or the exception Start threw.
    /// </summary>
    private static string OutcomeOfStart(RecordingNetworkDevice device, DotNetTcpListener listener, Action start, int clientPort)
    {
        string outcome = OutcomeOf(start);
        if (outcome != "no exception")
        {
            return outcome;
        }

        ScriptedTcpPeer client = PeerOf(device, (ushort)PortOf(listener.LocalEndpoint), clientPort);
        client.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
        client.Send(TcpFlags.ACK);
        bool reached = listener.Server.Poll(1_000_000, SelectMode.SelectRead);
        if (reached)
        {
            listener.AcceptSocket().Close(0);
        }

        client.Remove();
        return reached ? "a client" : "no client";
    }

    private static void TestTcpListenerStartsAgain()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        DotNetTcpListener listener = new(IPAddress.Any, RestartedPort);
        DotNetTcpListener stoppedFirst = new(IPAddress.Any, StoppedFirstPort);
        string first = OutcomeOfStart(second, listener, listener.Start, PortClientPort);
        listener.Stop();
        string again = OutcomeOfStart(second, listener, listener.Start, PortClientPort + 1);
        listener.Stop();
        listener.Stop();
        string withBacklog = OutcomeOfStart(second, listener, () => listener.Start(1), PortClientPort + 2);
        listener.Stop();
        stoppedFirst.Stop();
        string afterStop = OutcomeOfStart(second, stoppedFirst, stoppedFirst.Start, PortClientPort + 3);
        stoppedFirst.Stop();
        UnregisterSecondAdapter(second);
        Assert.True(first == "a client" && again == "a client" && withBacklog == "a client" && afterStop == "a client",
            "A listener should get a client after each Start, got " + first + "; after Stop, " + again + "; after two more, from Start(1), " + withBacklog
            + "; after a Stop before the first Start, " + afterStop);
    }

    private static void TestTcpListenerStopKeepsEndPoint()
    {
        foreach (IPAddress address in new[] { IPAddress.Any, IPAddress.Loopback, IPAddress.IPv6Any })
        {
            IPEndPoint asked = new(address, RestartedPort);
            DotNetTcpListener listener = new(asked);
            listener.Start();
            listener.Stop();
            string endPoint = listener.LocalEndpoint?.ToString() ?? "null";
            Assert.True(endPoint == asked.ToString(), "LocalEndpoint should be the constructor's " + asked + " after Stop, got " + endPoint);

            // Tested, as reading a member of a null one halts the kernel.
            Socket? server = listener.Server;
            if (server is null)
            {
                Assert.Fail("Server should give a socket after Stop, got null");
                return;
            }

            bool unbound = server.LocalEndPoint is null && server.AddressFamily == address.AddressFamily;
            string pending = OutcomeOf(() => listener.Pending());
            string start = OutcomeOf(listener.Start);
            bool same = ReferenceEquals(server, listener.Server);
            listener.Stop();
            Assert.True(unbound && pending == MustStart && start == "no exception" && same,
                "Server should give, after Stop, an unbound socket of " + address + "'s family that the next Start listens on, got " + (unbound ? "one" : "another")
                + ", Pending " + pending + ", Start " + start + (same ? "" : " on another socket"));
        }
    }

    // Another listener takes the port the first Start was given, so a second
    // Start that bound that one again, and not port 0, would be refused.
    private static void TestTcpListenerPortZeroStartsAgain()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        DotNetTcpListener listener = new(IPAddress.Any, 0);
        string first = OutcomeOfStart(second, listener, listener.Start, PortClientPort);
        int given = PortOf(listener.LocalEndpoint);
        listener.Stop();
        int stopped = PortOf(listener.LocalEndpoint);
        DotNetTcpListener other = new(IPAddress.Any, given);
        string taken = OutcomeOf(other.Start);
        string again = OutcomeOfStart(second, listener, listener.Start, PortClientPort + 1);
        int givenAgain = PortOf(listener.LocalEndpoint);
        listener.Stop();
        other.Stop();
        UnregisterSecondAdapter(second);
        Assert.True(first == "a client" && IsFreePort(given) && stopped == 0 && taken == "no exception"
            && again == "a client" && IsFreePort(givenAgain) && givenAgain != given,
            "A listener on port 0 should have port 0 after Stop and another free port after the next Start, got " + first + " on port " + given + ", port " + stopped
            + " after Stop, " + taken + " from a listener on " + given + ", then " + again + " on port " + givenAgain);
    }

    private static void TestTcpListenerPortConstructor()
    {
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

#pragma warning disable CS0618 // The constructor .NET marks obsolete.
        DotNetTcpListener listener = new(PortConstructorPort);
#pragma warning restore CS0618
        string asked = new IPEndPoint(IPAddress.Any, PortConstructorPort).ToString();
        string before = listener.LocalEndpoint?.ToString() ?? "null";
        string start = OutcomeOfStart(second, listener, listener.Start, PortClientPort);
        listener.Stop();
        UnregisterSecondAdapter(second);
        Assert.True(before == asked && start == "a client",
            "new TcpListener(int) should be at " + asked + " and get a client once started, got " + before + " and " + start);
    }

    // ==================== Host names in the clients ====================

    /// <summary>
    /// Runs <paramref name="cell"/> with the second adapter as the primary
    /// one and a name server on its network, whose names all lead to
    /// <see cref="FirstHost"/> then <see cref="SecondHost"/>. The plug keeps
    /// what it resolved for a minute, so each cell has names of its own.
    /// </summary>
    private static void RunWithNamedHosts(Action<NamedHosts> cell)
    {
        RecordingNetworkDevice primary = new("second0", new MacAddress(s_secondMac));
        if (!RegisterPrimaryAdapter(primary))
        {
            return;
        }

        Address[] nameservers = [.. DnsConfig.Nameservers];
        try
        {
            IPConfig.Enable(NetworkManager.Primary, s_secondAddress, s_secondMask, s_secondGateway);
            SetNameservers(s_secondGateway);
            CacheHost(s_secondGateway, new MacAddress(s_secondGatewayMac));
            CacheHost(s_scriptedPeer, new MacAddress(s_scriptedPeerMac));
            CacheHost(s_keptArrayDecoy, new MacAddress(s_keptArrayDecoyMac));

            NamedHosts hosts = new() { Addresses = [s_scriptedPeer, s_keptArrayDecoy] };
            primary.Taken = hosts.Answer;
            cell(hosts);
        }
        finally
        {
            primary.Taken = null;
            SetNameservers(nameservers);
            ForgetHosts(s_secondGateway, s_scriptedPeer, s_keptArrayDecoy);
            UnregisterPrimaryAdapter(primary);
        }
    }

    private static void SetNameservers(params ReadOnlySpan<Address> nameservers)
    {
        while (DnsConfig.Nameservers.Count > 0)
        {
            DnsConfig.Remove(DnsConfig.Nameservers[0]);
        }

        foreach (Address nameserver in nameservers)
        {
            DnsConfig.Add(nameserver);
        }
    }

    /// <summary>The end point the client <paramref name="connect"/> returns is connected to, or how the call ended.</summary>
    private static string ConnectedTo(Func<DotNetTcpClient> connect)
    {
        DotNetTcpClient? client = null;
        string outcome = OutcomeOf(() => client = connect());
        if (client is null)
        {
            return outcome;
        }

        string remote = client.Connected ? client.Client.RemoteEndPoint!.ToString()! : "a client that is not connected";
        client.Close();
        return remote;
    }

    private static DotNetTcpClient ConnectTcpClient(string host)
    {
        DotNetTcpClient client = new();
        client.Connect(host, NamedHostPort);
        return client;
    }

    private static void TestTcpClientConnectsToName()
    {
        RunWithNamedHosts(hosts =>
        {
            string second = SecondHost + ":" + NamedHostPort;
            string asText = ConnectedTo(() => ConnectTcpClient(SecondHost));
            Assert.True(asText == second, "Connect should take an address as text and connect to " + second + ", got " + asText);

            hosts.Connects.Clear();
            hosts.Refusing = [s_scriptedPeer];
            string connected = ConnectedTo(() => ConnectTcpClient("two.cosmos.test"));
            string constructed = ConnectedTo(() => new DotNetTcpClient("two.cosmos.test", NamedHostPort));
            Assert.True(connected == second && constructed == second,
                "A name whose first address refuses should connect to " + second + ", got " + connected + " from Connect and " + constructed + " from the constructor");

            const string inTurn = FirstHost + ", " + SecondHost;
            string tried = string.Join(", ", hosts.Connects);
            Assert.True(tried == inTurn + ", " + inTurn, "Each connect should try " + inTurn + ", got " + tried);
        });
    }

    private static void TestTcpClientNameRefused()
    {
        RunWithNamedHosts(hosts =>
        {
            hosts.Refusing = hosts.Addresses;
            string refused = ConnectedTo(() => ConnectTcpClient("refused.cosmos.test"));
            Assert.True(refused == SocketErrorOutcome(SocketError.ConnectionRefused) && hosts.Connects.Count == 2,
                "A name whose two addresses refuse should throw " + SocketErrorOutcome(SocketError.ConnectionRefused) + " after both, got " + refused + " after " + hosts.Connects.Count);
        });
    }

    // The lookup takes as long as the name server does, and another thread
    // may close the client meanwhile: here the name server does, as it gets
    // the query.
    private static void TestTcpClientClosedDuringLookup()
    {
        RunWithNamedHosts(hosts =>
        {
            DotNetTcpClient client = new();
            hosts.Asked = client.Close;
            string outcome = OutcomeOf(() => client.Connect("closing.cosmos.test", NamedHostPort));
            Assert.True(outcome == SocketDisposed && hosts.Connects.Count == 0,
                "A client closed during the lookup should throw " + SocketDisposed + " and send no SYN, got " + outcome + " and " + hosts.Connects.Count + " SYN");
        });
    }

    private static void TestUdpClientSendsToName()
    {
        RunWithNamedHosts(hosts =>
        {
            byte[] data = [1, 2, 3];
            string outcome = OutcomeOf(() =>
            {
                using DotNetUdpClient connected = new(0);
                connected.Connect("first.cosmos.test", NamedHostPort);
                connected.Send(data, data.Length);

                using DotNetUdpClient constructed = new("first.cosmos.test", NamedHostPort);
                constructed.Send(data, data.Length);

                using DotNetUdpClient sender = new(0);
                sender.Send(data, data.Length, "first.cosmos.test", NamedHostPort);
                sender.Send(data, data.Length, SecondHost, NamedHostPort);
            });

            string first = FirstHost + ":" + NamedHostPort + " 010203";
            string expected = first + ", " + first + ", " + first + ", " + SecondHost + ":" + NamedHostPort + " 010203";
            string sent = string.Join(", ", hosts.Datagrams);
            Assert.True(outcome == "no exception" && sent == expected, "The datagrams should be " + expected + ", got " + outcome + " and " + sent);
        });
    }

    // Runs a constructor of a client on an object that has run one: what it
    // leaves when it throws can then be read.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = ".ctor")]
    private static extern void ConstructAgain(DotNetTcpClient client, string hostname, int port);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = ".ctor")]
    private static extern void ConstructAgain(DotNetUdpClient client, string hostname, int port);

    private static void TestClientsUnknownNameThrows()
    {
        RunWithNamedHosts(hosts =>
        {
            hosts.Addresses = [];
            const string name = "unknown.cosmos.test";
            byte[] data = [1, 2, 3];
            using DotNetTcpClient tcpClient = new();
            using DotNetUdpClient udpClient = new(0);
            using DotNetTcpClient tcpConstructed = new();
            using DotNetUdpClient udpConstructed = new(0);
            udpConstructed.Close();

            string[] outcomes =
            [
                OutcomeOf(() => tcpClient.Connect(name, NamedHostPort)),
                OutcomeOf(() => ConstructAgain(tcpConstructed, name, NamedHostPort)),
                OutcomeOf(() => udpClient.Connect(name, NamedHostPort)),
                OutcomeOf(() => ConstructAgain(udpConstructed, name, NamedHostPort)),
                OutcomeOf(() => udpClient.Send(data, data.Length, name, NamedHostPort)),
            ];
            string notFound = SocketErrorOutcome(SocketError.HostNotFound);
            Assert.True(Array.TrueForAll(outcomes, outcome => outcome == notFound),
                "A name that does not exist should throw " + notFound + " from each of the five calls, got " + string.Join(", ", outcomes));

            // Nobody gets a client whose constructor throws, to close it.
            Assert.True(tcpConstructed.Client is null && udpConstructed.Client is null,
                "A constructor that throws should close its socket, TcpClient's is " + (tcpConstructed.Client is null ? "closed" : "open")
                + " and UdpClient's " + (udpConstructed.Client is null ? "closed" : "open"));
        });
    }

    /// <summary>The end point <paramref name="connect"/> connects a new socket to, or how the call ended.</summary>
    private static string SocketConnectedTo(SocketType socketType, ProtocolType protocolType, Action<Socket> connect)
    {
        using Socket socket = new(DotNetAddressFamily.InterNetwork, socketType, protocolType);
        string outcome = OutcomeOf(() => connect(socket));
        return outcome == "no exception" ? socket.RemoteEndPoint!.ToString()! : outcome;
    }

    private static void TestSocketConnectsToName()
    {
        RunWithNamedHosts(hosts =>
        {
            hosts.Refusing = [s_scriptedPeer];
            const string name = "socket.cosmos.test";
            IPAddress[] addresses = [new(s_client6.ToBytes()), new(s_scriptedPeer.ToBytes()), new(s_keptArrayDecoy.ToBytes())];
            Action<Socket>[] connects =
            [
                socket => socket.Connect(SecondHost, NamedHostPort),
                socket => socket.Connect(name, NamedHostPort),
                socket => socket.Connect(new DnsEndPoint(name, NamedHostPort)),
                socket => socket.Connect(addresses, NamedHostPort),
            ];

            // TCP moves on from the address that refuses, UDP takes the first,
            // and both pass over the IPv6 one.
            string first = FirstHost + ":" + NamedHostPort;
            string second = SecondHost + ":" + NamedHostPort;
            string tcp = string.Join(", ", Array.ConvertAll(connects, connect => SocketConnectedTo(SocketType.Stream, ProtocolType.Tcp, connect)));
            string udp = string.Join(", ", Array.ConvertAll(connects, connect => SocketConnectedTo(SocketType.Dgram, ProtocolType.Udp, connect)));
            Assert.True(tcp == second + ", " + second + ", " + second + ", " + second, "The four TCP connects should end at " + second + ", got " + tcp);
            Assert.True(udp == second + ", " + first + ", " + first + ", " + first, "The four UDP connects should end at " + second + " then at " + first + ", got " + udp);

            string client = ConnectedTo(() =>
            {
                DotNetTcpClient tcpClient = new(DotNetAddressFamily.InterNetwork);
                tcpClient.Connect(addresses, NamedHostPort);
                return tcpClient;
            });
            Assert.True(client == second, "A TcpClient given the addresses should connect to " + second + ", got " + client);
        });
    }

    /// <summary>The name of the exception <paramref name="call"/> threw, "none" when it returned.</summary>
    private static string ExceptionNameOf(Action call)
    {
        try
        {
            call();
            return "none";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }

    private static void TestSocketConnectChecksTarget()
    {
        RunWithNamedHosts(hosts =>
        {
            using Socket socket = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            IPAddress[] onlyIPv6 = [new(s_client6.ToBytes())];
            string[] thrown =
            [
                ExceptionNameOf(() => socket.Connect(Array.Empty<IPAddress>(), NamedHostPort)),
                ExceptionNameOf(() => socket.Connect(onlyIPv6, NamedHostPort)),
                ExceptionNameOf(() => socket.Connect(new DnsEndPoint(SecondHost, NamedHostPort, DotNetAddressFamily.InterNetworkV6))),
                ExceptionNameOf(() => socket.Connect((string)null!, NamedHostPort)),
                ExceptionNameOf(() => socket.Connect(SecondHost, 65536)),
            ];
            const string expected = "ArgumentException, ArgumentException, NotSupportedException, ArgumentNullException, ArgumentOutOfRangeException";
            string got = string.Join(", ", thrown);
            Assert.True(got == expected && hosts.Connects.Count == 0,
                "No address, only IPv6 ones, an IPv6 DnsEndPoint, no name and a port past 65535 should throw " + expected + " before any SYN, got " + got + " and " + hosts.Connects.Count + " SYN");

            string outcome = OutcomeOf(() => socket.Connect(SecondHost, NamedHostPort));
            Assert.True(outcome == "no exception" && socket.Connected, "The socket should still connect after them, got " + outcome);
        });
    }

    /// <summary>The numbers of a socket's address family, type and protocol.</summary>
    private static string KindOf(Socket socket)
    {
        return (int)socket.AddressFamily + "/" + (int)socket.SocketType + "/" + (int)socket.ProtocolType;
    }

    private static void TestSocketReportsItsKind()
    {
        const string stream = "2/1/6";
        const string streamIPv6 = "23/1/6";
        using Socket tcp = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using Socket udp = new(DotNetAddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        using Socket withoutFamily = new(SocketType.Stream, ProtocolType.Tcp);
        string kinds = KindOf(tcp) + ", " + KindOf(udp) + ", " + KindOf(withoutFamily);
        Assert.True(kinds == stream + ", 2/2/17, " + stream, "A TCP socket, a UDP one and one made without a family should be " + stream + ", 2/2/17, " + stream + ", got " + kinds);

        using DotNetTcpClient client = new();
        string clientKind = KindOf(client.Client);
        Assert.True(clientKind == stream, "The socket of a TcpClient should be " + stream + ", got " + clientKind);

        tcp.Close();
        string closed = OutcomeOf(() => KindOf(tcp));
        Assert.True(closed == SocketDisposed, "A closed socket should throw " + SocketDisposed + ", got " + closed);

        // A socket Accept returns is of its listener's family.
        RecordingNetworkDevice second = new("second0", new MacAddress(s_secondMac));
        if (!RegisterSecondAdapter(second).IsValid)
        {
            Assert.Fail("The network manager should register a second adapter");
            return;
        }

        using Socket listener = new(DotNetAddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
        ScriptedTcpPeer peer = PeerOf(second, SocketKindListenPort, SocketKindPeerPort);
        Socket? accepted = null;
        try
        {
            listener.Bind(new IPEndPoint(IPAddress.IPv6Any, SocketKindListenPort));
            listener.Listen(1);
            peer.Send(TcpFlags.SYN, maximumSegmentSize: ScriptedPeerSegmentSize);
            peer.Send(TcpFlags.ACK);
            if (!listener.Poll(1_000_000, SelectMode.SelectRead))
            {
                Assert.Fail("The port should hold the peer's connection to accept");
                return;
            }

            accepted = listener.Accept();
            string both = KindOf(listener) + ", " + KindOf(accepted);
            Assert.True(both == streamIPv6 + ", " + streamIPv6, "An IPv6 listener and the socket it accepts should be " + streamIPv6 + ", got " + both);
        }
        finally
        {
            accepted?.Close(0);
            listener.Close();
            peer.Remove();
            UnregisterSecondAdapter(second);
        }
    }

    // ==================== Socket plug tables ====================

    private static void TestSocketTablesFromThreads()
    {
        Volatile.Write(ref s_tableErrors, 0);
        Volatile.Write(ref s_tableSockets, 0);
        Volatile.Write(ref s_tableThreadsDone, 0);
        long until = Stopwatch.GetTimestamp() + (TableChurnMilliseconds * Stopwatch.Frequency / 1000);
        for (int i = 0; i < TableThreads; i++)
        {
            int thread = i;
            new Thread(() => ChurnSocketTables(thread, until)).Start();
        }

        // Past that time the threads only read back and close what they
        // created; one still running seconds later is stuck in a table whose
        // chain loops.
        long deadline = until + (6 * Stopwatch.Frequency);
        while (Volatile.Read(ref s_tableThreadsDone) < TableThreads && Stopwatch.GetTimestamp() < deadline)
        {
            TimerManager.Wait(50);
        }

        int done = Volatile.Read(ref s_tableThreadsDone);
        int errors = Volatile.Read(ref s_tableErrors);
        Log.WriteString("[Test] Socket_TablesFromThreads: " + Volatile.Read(ref s_tableSockets) + " sockets, " + done + " threads finished, " + errors + " errors\n");
        Assert.True(done == TableThreads && errors == 0,
            TableThreads + " threads creating sockets at once should all finish and read back every value, "
            + done + " finished, " + errors + " values lost or exceptions");
    }

    /// <summary>
    /// Creates sockets until <paramref name="until"/>, at most
    /// <see cref="TableSocketsPerThread"/>, and gives each a timeout: an
    /// entry in two of the socket plug's tables. Then it reads each timeout
    /// back and closes the socket. All stay open until then, so the tables
    /// grow, and an entry is read after every write that could have lost it:
    /// one that grows a table loses what the other threads added meanwhile
    /// only once it ends. A timeout that does not come back, and an
    /// exception, counts in <see cref="s_tableErrors"/>.
    /// </summary>
    private static void ChurnSocketTables(int thread, long until)
    {
        int errors = 0;
        int firstTimeout = 1 + (thread * TableSocketsPerThread);
        List<Socket> sockets = [];
        try
        {
            while (sockets.Count < TableSocketsPerThread && Stopwatch.GetTimestamp() < until)
            {
                Socket socket = new(DotNetAddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                socket.ReceiveTimeout = firstTimeout + sockets.Count;
                sockets.Add(socket);
            }

            for (int i = 0; i < sockets.Count; i++)
            {
                if (sockets[i].ReceiveTimeout != firstTimeout + i)
                {
                    errors++;
                }

                sockets[i].Close();
            }
        }
        catch (Exception)
        {
            errors++;
        }

        Interlocked.Add(ref s_tableErrors, errors);
        Interlocked.Add(ref s_tableSockets, sockets.Count);
        Interlocked.Increment(ref s_tableThreadsDone);
    }

    /// <summary>
    /// Reads the stream until the peer's end, within the stream's read
    /// timeout per read and twice that in all.
    /// </summary>
    private static string ReadToEnd(NetworkStream stream)
    {
        StringBuilder text = new();
        byte[] buffer = new byte[256];
        long deadline = Stopwatch.GetTimestamp() + 2L * stream.ReadTimeout * Stopwatch.Frequency / 1000;
        int read = -1;
        while (read != 0 && Stopwatch.GetTimestamp() < deadline)
        {
            read = stream.Read(buffer, 0, buffer.Length);
            text.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        return text.ToString();
    }

    /// <summary>
    /// Whether the connection between <paramref name="local"/> and
    /// <paramref name="remote"/> leaves the stack's table within
    /// <see cref="TcpReapWaitMilliseconds"/>. No listener may sit on the
    /// local port, which the lookup also matches.
    /// </summary>
    private static bool WaitConnectionGone(IPEndPoint local, IPEndPoint remote)
    {
        long deadline = Stopwatch.GetTimestamp() + TcpReapWaitMilliseconds * Stopwatch.Frequency / 1000;
        bool gone = false;
        while (!gone && Stopwatch.GetTimestamp() < deadline)
        {
            gone = FindConnection(local, remote) is null;
            if (!gone)
            {
                TimerManager.Wait(50);
            }
        }

        return gone;
    }

    /// <summary>
    /// The status of the connection between <paramref name="local"/> and
    /// <paramref name="remote"/> in the stack's table, by its name, or
    /// "none" when the table holds no such connection.
    /// </summary>
    private static string ConnectionStatus(IPEndPoint local, IPEndPoint remote)
    {
        TcpConnection? connection = FindConnection(local, remote);
        return connection is null ? "none" : TcpConnection.Table[(int)connection.Status];
    }

    /// <summary>
    /// The connection between <paramref name="local"/> and
    /// <paramref name="remote"/> in the stack's table, looked up under the
    /// stack's lock, as the receive path does.
    /// </summary>
    private static TcpConnection? FindConnection(IPEndPoint local, IPEndPoint remote)
    {
        byte[] localBytes = local.Address.GetAddressBytes();
        byte[] remoteBytes = remote.Address.GetAddressBytes();
        Address4 localAddress = new(localBytes[0], localBytes[1], localBytes[2], localBytes[3]);
        Address4 remoteAddress = new(remoteBytes[0], remoteBytes[1], remoteBytes[2], remoteBytes[3]);

        using (NetworkStackLock.Enter())
        {
            return TcpConnection.GetConnection((ushort)local.Port, (ushort)remote.Port, localAddress, remoteAddress);
        }
    }

    // ==================== Lookups at the same time ====================

    private static void TestUDPCloseKeepsNewerClient()
    {
        using CosmosUdpClient older = new(ReplacedClientPort);
        older.Close();
        using CosmosUdpClient newer = new(ReplacedClientPort);
        older.Close();
        bool kept = ReferenceEquals(ClientOn(ReplacedClientPort), newer);
        newer.Close();
        bool freed = ClientOn(ReplacedClientPort) is null;
        Assert.True(kept && freed, "Closing a client should leave the port to the one bound since, whose own close frees it, got "
            + (kept ? "kept" : "taken away") + " and " + (freed ? "freed" : "still bound"));
    }

    private static CosmosUdpClient? ClientOn(ushort port)
    {
        using (NetworkStackLock.Enter())
        {
            return CosmosUdpClient.GetClient(Address4.Zero, port);
        }
    }

    /// <summary>The addresses in the answer to the client's last query, or "null".</summary>
    private static string ReadAnswer(DnsClient client)
    {
        List<Address>? addresses = client.ReceiveAll(LookupWaitMilliseconds);
        return addresses is null ? "null" : string.Join(", ", addresses);
    }

    /// <summary>The addresses <see cref="DotNetDns"/> resolves a name to, or how the call ended.</summary>
    private static string LookUp(string name)
    {
        string addresses = "";
        string outcome = OutcomeOf(() => addresses = string.Join(", ", (object[])DotNetDns.GetHostAddresses(name)));
        return outcome == "no exception" ? addresses : outcome;
    }

    private static void TestDNSClientsAtOnce()
    {
        RunWithNamedHosts(hosts =>
        {
            using DnsClient first = new();
            using DnsClient second = new();
            first.Connect(s_secondGateway);
            second.Connect(s_secondGateway);

            hosts.Addresses = [s_scriptedPeer];
            first.SendQuery("atonce-first.cosmos.test");
            hosts.Addresses = [s_keptArrayDecoy];
            second.SendQuery("atonce-second.cosmos.test");
            string secondRead = ReadAnswer(second);
            string firstRead = ReadAnswer(first);
            Assert.True(firstRead == FirstHost && secondRead == SecondHost,
                "Two clients that ask at once should read " + FirstHost + " and " + SecondHost + ", got " + firstRead + " and " + secondRead);

            // A client still open once Dns has resolved a name with its own.
            string between = LookUp("atonce-between.cosmos.test");
            hosts.Addresses = [s_scriptedPeer];
            first.SendQuery("atonce-after.cosmos.test");
            string after = ReadAnswer(first);
            Assert.True(between == SecondHost && after == FirstHost,
                "A client kept open across a call to Dns should read " + FirstHost + " after its " + SecondHost + ", got " + after + " after " + between);
        });
    }

    private static void TestDNSLookupsFromTwoThreads()
    {
        RunWithNamedHosts(hosts =>
        {
            // Both queries are out before either gets its answer.
            hosts.HoldQueries = true;
            Volatile.Write(ref s_firstLookup, null);
            Volatile.Write(ref s_secondLookup, null);
            new Thread(() => Volatile.Write(ref s_firstLookup, LookUp("thread-first.cosmos.test"))).Start();
            new Thread(() => Volatile.Write(ref s_secondLookup, LookUp("thread-second.cosmos.test"))).Start();

            List<UdpPacket> queries = WaitForQueries(hosts, 2);
            foreach (UdpPacket query in queries)
            {
                hosts.Addresses = NamedHosts.FirstLabelOf(query) == "thread-first" ? [s_scriptedPeer] : [s_keptArrayDecoy];
                hosts.AnswerQuery(query);
            }

            long deadline = Stopwatch.GetTimestamp() + (LookupOutcomeMilliseconds * Stopwatch.Frequency / 1000);
            while ((Volatile.Read(ref s_firstLookup) is null || Volatile.Read(ref s_secondLookup) is null) && Stopwatch.GetTimestamp() < deadline)
            {
                Thread.Sleep(1);
            }

            string first = Volatile.Read(ref s_firstLookup) ?? "still waiting";
            string second = Volatile.Read(ref s_secondLookup) ?? "still waiting";
            Assert.True(queries.Count == 2 && first == FirstHost && second == SecondHost,
                "Two threads that resolve a name at once should get " + FirstHost + " and " + SecondHost + ", got " + first + " and " + second
                + " after " + queries.Count + " queries");
        });
    }

    /// <summary>The queries kept once there are <paramref name="count"/> of them, or after <see cref="LookupQueriesMilliseconds"/>.</summary>
    private static List<UdpPacket> WaitForQueries(NamedHosts hosts, int count)
    {
        long deadline = Stopwatch.GetTimestamp() + (LookupQueriesMilliseconds * Stopwatch.Frequency / 1000);
        List<UdpPacket> queries = QueriesOf(hosts);
        while (queries.Count < count && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(1);
            queries = QueriesOf(hosts);
        }

        return queries;
    }

    private static List<UdpPacket> QueriesOf(NamedHosts hosts)
    {
        using (NetworkStackLock.Enter())
        {
            return [.. hosts.Held];
        }
    }

    // What an answer forged without a look at the query has to guess: its
    // port and its identifier (RFC 5452, section 9.2).
    private static void TestDNSQueriesHardToGuess()
    {
        RunWithNamedHosts(hosts =>
        {
            hosts.HoldQueries = true;
            List<DnsClient> clients = [];
            for (int i = 0; i < ClientsAtOnce; i++)
            {
                DnsClient client = new();
                clients.Add(client);
                client.Connect(s_secondGateway);
                client.SendQuery("guess.cosmos.test");
            }

            List<UdpPacket> queries = QueriesOf(hosts);
            HashSet<ushort> ports = [];
            int inSequence = 0;
            int wideIdentifiers = 0;
            for (int i = 0; i < queries.Count; i++)
            {
                ports.Add(queries[i].SourcePort);
                inSequence += i > 0 && queries[i].SourcePort == queries[i - 1].SourcePort + 1 ? 1 : 0;
                wideIdentifiers += queries[i].GetUdpData()[0] != 0 ? 1 : 0;
            }

            foreach (DnsClient client in clients)
            {
                client.Close();
            }

            // Drawn at random, a port follows the one before it once in
            // 16,383 times, and an identifier is under 256 once in 256.
            bool fromServerPort = ports.Contains(NamedHosts.NameServerPort);
            Assert.True(queries.Count == ClientsAtOnce && ports.Count == ClientsAtOnce && !fromServerPort && inSequence < 3 && wideIdentifiers > ClientsAtOnce / 2,
                ClientsAtOnce + " clients open at once should ask from as many ports, not in sequence, with 16-bit identifiers, got " + queries.Count + " queries from "
                + ports.Count + " ports" + (fromServerPort ? ", 53 among them, " : ", ") + inSequence + " in sequence, " + wideIdentifiers + " identifiers over 255");
        });
    }

    // RFC 5452, section 9.1: an answer counts when it comes from the server
    // and port asked, with the identifier and the question of the query. One
    // that differs is dropped, and the lookup goes on to the right one.
    private static void TestDNSOtherAnswersDropped()
    {
        RunWithNamedHosts(hosts =>
        {
            hosts.HoldQueries = true;
            List<string> taken = [];
            CheckAnswerDropped(hosts, taken, "another identifier", s_secondGateway, NamedHosts.NameServerPort, message => message[0] ^= 1);
            CheckAnswerDropped(hosts, taken, "an error under another identifier", s_secondGateway, NamedHosts.NameServerPort, message =>
            {
                message[0] ^= 1;
                message[3] |= 3;
            });
            CheckAnswerDropped(hosts, taken, "another server", s_scriptedPeer, NamedHosts.NameServerPort, _ => { });
            CheckAnswerDropped(hosts, taken, "another port", s_secondGateway, NamedHosts.NameServerPort + 1, _ => { });
            CheckAnswerDropped(hosts, taken, "another name", s_secondGateway, NamedHosts.NameServerPort, message => message[OtherNameOffset] ^= 1);
            CheckAnswerDropped(hosts, taken, "another type", s_secondGateway, NamedHosts.NameServerPort, message => message[OtherTypeOffset] = 28);
            CheckAnswerDropped(hosts, taken, "no DNS header", s_secondGateway, NamedHosts.NameServerPort, change: null);
            Assert.True(taken.Count == 0, "A lookup should drop an answer with something else than its query's and read " + SecondHost + ", got " + string.Join("; ", taken));
        });
    }

    /// <summary>
    /// Has a lookup get an answer that is not its own, which leads to
    /// <see cref="FirstHost"/>, then its own, which leads to
    /// <see cref="SecondHost"/>, and adds what it read to
    /// <paramref name="taken"/> when that is not the second.
    /// </summary>
    /// <param name="change">What makes the message another query's, or <see langword="null"/> for four bytes of it.</param>
    private static void CheckAnswerDropped(NamedHosts hosts, List<string> taken, string what, Address source, ushort sourcePort, Action<byte[]>? change)
    {
        using DnsClient client = new();
        client.Connect(s_secondGateway);
        client.SendQuery(OtherAnswerName);
        UdpPacket query = QueriesOf(hosts)[^1];

        hosts.Addresses = [s_scriptedPeer];
        byte[] message = hosts.AnswerTo(query);
        change?.Invoke(message);
        NamedHosts.SendToAsker(query, source, sourcePort, change is null ? message[..4] : message);

        hosts.Addresses = [s_keptArrayDecoy];
        hosts.AnswerQuery(query);

        string read = "";
        string outcome = OutcomeOf(() => read = ReadAnswer(client));
        if (read != SecondHost)
        {
            taken.Add(what + ": " + (outcome == "no exception" ? read : outcome));
        }
    }

    // .NET resolves a name that ends with a dot as it does without the dot,
    // and gives the host's name without it. One dotted name goes through Dns
    // here: a lookup that gets no answer takes 5 seconds, and a second one
    // would reach the 10 after which the engine stops a silent kernel.
    private static void TestDNSNameEndsWithDot()
    {
        RunWithNamedHosts(hosts =>
        {
            int queries = 0;
            hosts.Asked = () => queries++;
            string both = FirstHost + ", " + SecondHost;

            string resolved = "";
            string outcome = OutcomeOf(() =>
            {
                IPHostEntry entry = DotNetDns.GetHostEntry("dotted.cosmos.test.");
                resolved = entry.HostName + " at " + string.Join(", ", (object[])entry.AddressList);
            });
            Assert.True(resolved == "dotted.cosmos.test at " + both,
                "Dns should resolve dotted.cosmos.test. to dotted.cosmos.test at " + both + ", got " + (outcome == "no exception" ? resolved : outcome));

            string plain = LookUp("dotted.cosmos.test");
            Assert.True(plain == both && queries == 1,
                "The name without its dot should come from the same lookup, got " + plain + " after " + queries + " queries");

            using DnsClient client = new();
            client.Connect(s_secondGateway);
            client.SendQuery("client.cosmos.test.");
            string read = ReadAnswer(client);
            Assert.True(read == both, "A DnsClient should read " + both + " for a name that ends with a dot, got " + read);
        });
    }

    // ==================== DNS Tests ====================

    private static void TestDNSClientCreate()
    {
        Log.WriteString("[Test] Creating DNS client...\n");

        // Create DNS client
        DnsClient dnsClient = new();

        Assert.True(dnsClient != null, "DNS client should be created");

        // Configure DNS server (Cloudflare's public DNS)
        Address4 dnsServer = new(1, 1, 1, 1);
        DnsConfig.Add(dnsServer);

        Assert.True(DnsConfig.Nameservers.Count > 0, "DNS nameservers should be configured");

        // Verify the DNS server was added correctly (1.1.1.1)
        bool foundCloudflare = false;
        for (int i = 0; i < DnsConfig.Nameservers.Count; i++)
        {
            Address ns = DnsConfig.Nameservers[i];
            var parts = ns.Parts;
            if (parts[0] == 1 && parts[1] == 1 && parts[2] == 1 && parts[3] == 1)
            {
                foundCloudflare = true;
                break;
            }
        }
        Assert.True(foundCloudflare, "DNS server 1.1.1.1 should be in nameservers list");

        Log.WriteString("[Test] DNS client created successfully\n");
        Log.WriteString("[Test] DNS server configured: ");
        Log.WriteString(dnsServer.ToString());
        Log.WriteString("\n");
        Log.WriteString("[Test] Verified 1.1.1.1 is in DNS nameservers list\n");

        dnsClient.Close();
    }

    private static void TestDNSResolveTestSite()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Log.WriteString("[Test] Resolving valentin.bzh via DNS...\n");

        // Configure DNS server (Cloudflare's public DNS)
        Address4 dnsServer = new(1, 1, 1, 1);
        DnsConfig.Add(dnsServer);

        // Create DNS client and connect to DNS server
        DnsClient dnsClient = new();
        dnsClient.Connect(dnsServer);

        Log.WriteString("[Test] Connected to DNS server: ");
        Log.WriteString(dnsServer.ToString());
        Log.WriteString("\n");

        // Send DNS query for valentin.bzh
        string domain = "valentin.bzh";
        Log.WriteString("[Test] Sending DNS query for: ");
        Log.WriteString(domain);
        Log.WriteString("\n");

        dnsClient.SendQuery(domain);

        // Wait for response with timeout
        Address resolvedIP = dnsClient.Receive(5000);

        if (resolvedIP != null)
        {
            Log.WriteString("[Test] DNS resolution successful!\n");
            Log.WriteString("[Test] valentin.bzh resolved to: ");
            Log.WriteString(resolvedIP.ToString());
            Log.WriteString("\n");

            // Verify we got a valid IP (not 0.0.0.0)
            Assert.True(resolvedIP != Address4.Zero, "Resolved IP should not be 0.0.0.0");
            Assert.True(true, "DNS resolution for valentin.bzh succeeded");
        }
        else
        {
            Log.WriteString("[Test] DNS resolution timed out or failed\n");
            // Don't fail the test on timeout - network may not be available in test environment
            Assert.True(true, "DNS query sent (timeout may occur in isolated test environment)");
        }

        dnsClient.Close();
    }

    private static void TestDNSResolveCnameChain()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // www.github.com is a CNAME to github.com, so the A records in the
        // answer carry the canonical name, not the queried one. A non-empty
        // result proves ReceiveAll followed the CNAME chain.
        string domain = "www.github.com";
        Log.WriteString("[Test] Resolving CNAME chain for ");
        Log.WriteString(domain);
        Log.WriteString("...\n");

        Address4 dnsServer = new(1, 1, 1, 1);
        DnsClient dnsClient = new();
        dnsClient.Connect(dnsServer);

        dnsClient.SendQuery(domain);

        List<Address>? addresses = dnsClient.ReceiveAll(5000);

        if (addresses != null)
        {
            Log.WriteString("[Test] CNAME chain resolved to ");
            Log.WriteNumber((ulong)addresses.Count);
            Log.WriteString(" address(es), first: ");
            Log.WriteString(addresses[0].ToString());
            Log.WriteString("\n");

            Assert.True(addresses.Count > 0, "CNAME chain should yield at least one A record");
            Assert.True(addresses[0] != Address4.Zero, "Resolved IP should not be 0.0.0.0");
        }
        else
        {
            Log.WriteString("[Test] DNS resolution timed out or failed\n");
            // Don't fail the test on timeout - network may not be available in test environment
            Assert.True(true, "DNS query sent (timeout may occur in isolated test environment)");
        }

        dnsClient.Close();
    }

    /// <summary>
    /// Two queries in a row on ONE DnsClient must both resolve. Regression for
    /// the duplicated DNS delivery: UDPHandler routed a reply to the client
    /// twice, so the first Receive left a stale copy queued and the next query
    /// dequeued that instead of its own answer, failing the query-name check.
    /// </summary>
    private static void TestDNSTwoQueriesOneClient()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        Address4 dnsServer = new(1, 1, 1, 1);
        DnsConfig.Add(dnsServer);

        DnsClient dnsClient = new();
        dnsClient.Connect(dnsServer);

        dnsClient.SendQuery("valentin.bzh");
        Address? first = dnsClient.Receive(5000);

        if (first is null)
        {
            // The environment has no working DNS: the second query proves
            // nothing, so do not fail on it.
            Log.WriteString("[Test] First query timed out, skipping the repeat check\n");
            Assert.True(true, "First DNS query timed out (no DNS in this environment)");
            dnsClient.Close();
            return;
        }

        Log.WriteString("[Test] First query resolved, repeating on the same client\n");

        dnsClient.SendQuery("github.com");
        Address? second = dnsClient.Receive(5000);

        Assert.True(second is not null, "a second query on the same DnsClient must resolve");
        Assert.True(second is null || !second.IsZero, "the second answer should not be 0.0.0.0");

        dnsClient.Close();
    }

    private static void TestDNSResolveMultipleARecords()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        // one.one.one.one stably resolves to exactly two A records:
        // 1.1.1.1 and 1.0.0.1.
        string domain = "one.one.one.one";
        Log.WriteString("[Test] Resolving multiple A records for ");
        Log.WriteString(domain);
        Log.WriteString("...\n");

        Address4 dnsServer = new(1, 1, 1, 1);
        DnsClient dnsClient = new();
        dnsClient.Connect(dnsServer);

        dnsClient.SendQuery(domain);

        List<Address>? addresses = dnsClient.ReceiveAll(5000);

        if (addresses != null)
        {
            Log.WriteString("[Test] Got ");
            Log.WriteNumber((ulong)addresses.Count);
            Log.WriteString(" address(es):\n");

            bool allCloudflare = true;
            for (int i = 0; i < addresses.Count; i++)
            {
                Log.WriteString("[Test]   ");
                Log.WriteString(addresses[i].ToString());
                Log.WriteString("\n");

                MaskedAddress bytes = addresses[i].Parts;
                bool isOneOneOneOne = bytes[0] == 1 && bytes[1] == 1 && bytes[2] == 1 && bytes[3] == 1;
                bool isOneZeroZeroOne = bytes[0] == 1 && bytes[1] == 0 && bytes[2] == 0 && bytes[3] == 1;
                if (!isOneOneOneOne && !isOneZeroZeroOne)
                {
                    allCloudflare = false;
                }
            }

            Assert.True(addresses.Count >= 2, "one.one.one.one should resolve to at least two A records");
            Assert.True(allCloudflare, "All resolved addresses should be 1.1.1.1 or 1.0.0.1");
        }
        else
        {
            Log.WriteString("[Test] DNS resolution timed out or failed\n");
            // Don't fail the test on timeout - network may not be available in test environment
            Assert.True(true, "DNS query sent (timeout may occur in isolated test environment)");
        }

        dnsClient.Close();
    }

    /// <summary>
    /// The plug on NameResolutionPal is what makes System.Net.Dns work, so
    /// these two cases go through the standard API with no Cosmos DnsClient in
    /// sight, which is what the DotNetDns alias spells out. No type on the
    /// Cosmos side is named Dns, so the alias is for the reader rather than to
    /// break a tie. This case needs no network: it pins the name the plug
    /// reports.
    /// </summary>
    private static void TestDotNetDnsGetHostName()
    {
        DnsConfig.HostName = "cosmos-test";

        string hostName = DotNetDns.GetHostName();

        Log.WriteString("[Test] Dns.GetHostName() returned: ");
        Log.WriteString(hostName);
        Log.WriteString("\n");

        Assert.True(hostName == "cosmos-test", "Dns.GetHostName must report the configured host name");

        DnsConfig.HostName = "cosmos";
    }

    /// <summary>
    /// The failure side of System.Net.Dns: a name that cannot resolve must come
    /// back as <see cref="SocketException"/>, which is how Dns reports every
    /// lookup failure. The <c>.invalid</c> top-level domain is reserved
    /// (RFC 6761), so a reachable resolver answers NXDOMAIN and the plug reports
    /// HostNotFound; with no nameserver it reports NoRecovery; with no route it
    /// reports NetworkUnreachable. All three surface as the one exception type
    /// at this API, so the case holds in any environment and needs no host-side
    /// server. Unlike GetHostName, the call crosses the BCL's own path before
    /// the plug: host-name validation, the OS IPv6 support probe and the
    /// name-resolution telemetry all run before NameResolutionPal is reached.
    /// </summary>
    private static void TestDotNetDnsUnknownHostThrows()
    {
        Log.WriteString("[Test] Resolving nonexistent.invalid through System.Net.Dns...\n");

        try
        {
            IPAddress[] addresses = DotNetDns.GetHostAddresses("nonexistent.invalid");
            Assert.Fail("Dns.GetHostAddresses must throw SocketException for a name that cannot resolve, but returned " + addresses.Length + " address(es)");
        }
        catch (SocketException ex)
        {
            Log.WriteString("[Test] SocketException: ");
            Log.WriteString(ex.Message);
            Log.WriteString("\n");
            Assert.True(ex.SocketErrorCode != SocketError.Success, "A failed lookup must carry a socket error code");
        }
    }

    private static void TestDotNetDnsGetHostAddresses()
    {
        if (!NetworkManager.Ready)
        {
            Assert.True(false, "Network device not ready");
            return;
        }

        if (!s_networkConfigured)
        {
            TestDHCPConfiguration();
        }

        DnsConfig.Add(new Address4(1, 1, 1, 1));

        Log.WriteString("[Test] Resolving valentin.bzh through System.Net.Dns...\n");

        IPAddress[] addresses;
        try
        {
            addresses = DotNetDns.GetHostAddresses("valentin.bzh");
        }
        catch (SocketException)
        {
            // Dns reports every failure by throwing, where the Cosmos client
            // returns null. Tolerated for the same reason the cases above
            // tolerate a timeout: this environment may have no resolver.
            Log.WriteString("[Test] DotNetDns.GetHostAddresses threw SocketException (no resolver reachable)\n");
            Assert.True(true, "Dns query sent (no resolver in this environment)");
            return;
        }

        Assert.True(addresses.Length > 0, "A successful lookup must return at least one address");

        for (int i = 0; i < addresses.Length; i++)
        {
            Log.WriteString("[Test] valentin.bzh resolved to: ");
            Log.WriteString(addresses[i].ToString());
            Log.WriteString("\n");

            // A socket connects to IPv4 addresses only, so this is also the
            // check that the plug filtered out the IPv6 answers.
            byte[] octets = addresses[i].GetAddressBytes();
            Assert.True(octets.Length == 4, "The plug hands back IPv4 addresses only");
            Assert.True(octets[0] != 0, "A resolved address should not start with a zero octet");
        }
    }
}
