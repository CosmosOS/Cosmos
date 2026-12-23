using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Cosmos.TestRunner.Engine.Hosts;

/// <summary>
/// TCP test server for network testing with QEMU guests.
/// Handles five test scenarios:
/// 1. ClientConnectTest: Listens for kernel's TCP connection, receives data and echoes it back
/// 2. ServerConnectTest: Connects to the kernel's TCP server when the kernel asks for it
///    (<see cref="ConnectRequest"/>), sends data, expects echo
/// 3. CloseNoPeerFinTest: Listens for kernel's TCP connection, echoes, then deliberately
///    keeps its side of the connection open — the kernel's Close() must still succeed (issue #369)
/// 4. ClientPeerClosesFirst: Listens for kernel's TCP connection, sends a banner and closes
///    at once, so the data and the FIN follow the handshake before the kernel's Connect returns
/// 5. ServerHalfClose: Connects to the kernel's TCP server when the kernel asks for it
///    (<see cref="HalfCloseRequest"/>), sends a request, shuts down its sending side and reads
///    the answer until the kernel's FIN
/// </summary>
public class TcpTestServer : IDisposable
{
    /// <summary>
    /// The host request a kernel test sends once its listener is up: the
    /// server then connects to the kernel's TCP server and runs the echo
    /// exchange. Port 5558 is a QEMU <c>hostfwd</c>, so a connect from this
    /// side is accepted by slirp whether or not the guest listens yet, and
    /// what reaches the guest is slirp's SYN on its own retransmit schedule
    /// (6 s, then 12 s apart); a connect on a clock therefore misses a
    /// listener that comes up late, as it does on an arm64 runner without
    /// KVM (CosmosOS/Cosmos#3361). The request makes the SYN leave while
    /// the listener is up, by construction.
    /// </summary>
    public const string ConnectRequest = "tcp-connect";

    /// <summary>
    /// The host request a kernel test sends once its listener is up for a
    /// half-closing client: the server connects to the kernel's TCP server,
    /// sends <see cref="HalfCloseQuestion"/>, shuts down its sending side and
    /// reads the answer until the kernel closes. Sent for the same reason as
    /// <see cref="ConnectRequest"/>.
    /// </summary>
    public const string HalfCloseRequest = "tcp-halfclose";

    /// <summary>What the half-closing client sends before it shuts down its sending side.</summary>
    public const string HalfCloseQuestion = "HALF_CLOSE_REQUEST";

    /// <summary>What the banner server sends to each connection before it closes it.</summary>
    public const string Banner = "COSMOS_BANNER";

    private readonly int _listenPort;
    private readonly int _connectPort;
    private readonly int _lingerPort;
    private readonly int _bannerPort;
    private TcpListener? _listener;
    private TcpListener? _lingerListener;
    private TcpListener? _bannerListener;
    private CancellationTokenSource? _cts;
    private Task? _listenerTask;
    private Task? _connectTask;
    private Task? _lingerTask;
    private Task? _bannerTask;
    private bool _disposed;

    /// <summary>
    /// Number of connections accepted.
    /// </summary>
    public int ConnectionsAccepted { get; private set; }

    /// <summary>
    /// Number of echo responses sent.
    /// </summary>
    public int EchosSent { get; private set; }

    /// <summary>
    /// Last data received from kernel.
    /// </summary>
    public string? LastReceivedFromKernel { get; private set; }

    /// <summary>
    /// What the kernel's TCP server echoed back on the last <see cref="ConnectRequest"/>, null until it did.
    /// </summary>
    public string? LastEchoFromKernel { get; private set; }

    /// <summary>
    /// What the kernel's TCP server answered the half-closing client on the
    /// last <see cref="HalfCloseRequest"/>, null until it did.
    /// </summary>
    public string? LastHalfCloseAnswer { get; private set; }

    /// <summary>
    /// Creates a new TCP test server.
    /// </summary>
    /// <param name="listenPort">Port to listen for kernel connections (default 5557)</param>
    /// <param name="connectPort">Port to connect to kernel's server (default 5558)</param>
    /// <param name="lingerPort">Port to listen for kernel connections that are echoed but never closed from this side (default 5559)</param>
    /// <param name="bannerPort">Port to listen for kernel connections that get a banner and are closed at once (default 5561)</param>
    public TcpTestServer(int listenPort = 5557, int connectPort = 5558, int lingerPort = 5559, int bannerPort = 5561)
    {
        _listenPort = listenPort;
        _connectPort = connectPort;
        _lingerPort = lingerPort;
        _bannerPort = bannerPort;
    }

    /// <summary>
    /// Starts the TCP test server tasks.
    /// </summary>
    public void Start()
    {
        if (_cts != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        ConnectionsAccepted = 0;
        EchosSent = 0;
        LastReceivedFromKernel = null;
        LastEchoFromKernel = null;
        LastHalfCloseAnswer = null;

        // Task 1: Listen for kernel's TCP connections (kernel connects to us)
        try
        {
            _listener = new TcpListener(IPAddress.Any, _listenPort);
            _listener.Start();
            _listenerTask = AcceptConnectionsAsync(_cts.Token);
            Console.WriteLine($"[TcpTestServer] Listening for kernel connections on port {_listenPort}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Failed to start listener: {ex.Message}");
        }

        // Task 2, the connect to the kernel's TCP server, starts on the
        // kernel's request (TryDispatch), not here: see ConnectRequest.
        Console.WriteLine($"[TcpTestServer] Will connect to kernel on port {_connectPort} when it asks ({ConnectRequest})");

        // Task 3: Listen for kernel connections that we echo but never close
        // ourselves — validates the kernel's Close() against a lingering peer.
        try
        {
            _lingerListener = new TcpListener(IPAddress.Any, _lingerPort);
            _lingerListener.Start();
            _lingerTask = AcceptLingerConnectionsAsync(_cts.Token);
            Console.WriteLine($"[TcpTestServer] Listening for lingering-close connections on port {_lingerPort}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Failed to start linger listener: {ex.Message}");
        }

        // Task 4: Listen for kernel connections that get a banner and are
        // closed at once, the peer closing first.
        try
        {
            _bannerListener = new TcpListener(IPAddress.Any, _bannerPort);
            _bannerListener.Start();
            _bannerTask = AcceptBannerConnectionsAsync(_cts.Token);
            Console.WriteLine($"[TcpTestServer] Listening for banner connections on port {_bannerPort}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Failed to start banner listener: {ex.Message}");
        }
    }

    /// <summary>
    /// Stops the TCP server.
    /// </summary>
    public async Task StopAsync()
    {
        if (_cts == null)
        {
            return;
        }

        _cts.Cancel();

        _listener?.Stop();
        _lingerListener?.Stop();
        _bannerListener?.Stop();

        try
        {
            if (_listenerTask != null)
            {
                await _listenerTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        try
        {
            if (_connectTask != null)
            {
                await _connectTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        try
        {
            if (_lingerTask != null)
            {
                await _lingerTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        try
        {
            if (_bannerTask is not null)
            {
                await _bannerTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        _cts.Dispose();
        _cts = null;
        _listener = null;
        _lingerListener = null;
        _bannerListener = null;

        Console.WriteLine($"[TcpTestServer] Stopped. Connections: {ConnectionsAccepted}, Echos: {EchosSent}");
        if (LastReceivedFromKernel != null)
        {
            Console.WriteLine($"[TcpTestServer] Last received from kernel: {LastReceivedFromKernel}");
        }
    }

    /// <summary>
    /// Carries out a host request addressed to this server: on
    /// <see cref="ConnectRequest"/>, starts the connect-and-echo exchange
    /// with the kernel's TCP server, and on <see cref="HalfCloseRequest"/>
    /// the half-closing client's exchange, and returns at once, the exchange
    /// running on its own task so the caller's UART scan is not held.
    /// Returns false for any other request, which is not this server's to
    /// handle.
    /// </summary>
    public bool TryDispatch(string request)
    {
        if (request is not (ConnectRequest or HalfCloseRequest))
        {
            return false;
        }

        if (_cts is null)
        {
            Console.WriteLine($"[TcpTestServer] Ignored '{request}': the server is not running");
            return true;
        }

        Console.WriteLine($"[TcpTestServer] {request}: connecting to kernel on port {_connectPort}");
        _connectTask = request == ConnectRequest
            ? ConnectToKernelAsync(_cts.Token)
            : HalfCloseToKernelAsync(_cts.Token);
        return true;
    }

    /// <summary>
    /// Accepts incoming TCP connections from kernel and echoes received data.
    /// Kernel sends "COSMOS_TCP_TEST", we echo it back.
    /// </summary>
    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(cancellationToken);
                ConnectionsAccepted++;
                Console.WriteLine($"[TcpTestServer] Accepted connection from {client.Client.RemoteEndPoint}");

                // Handle client in background
                _ = HandleClientAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TcpTestServer] Accept error: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Handles a client connection - receives data and echoes it back.
    /// </summary>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                var buffer = new byte[1024];

                // Read data from kernel
                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                if (bytesRead > 0)
                {
                    string receivedData = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                    LastReceivedFromKernel = receivedData;
                    Console.WriteLine($"[TcpTestServer] Received from kernel: '{receivedData}'");

                    // Echo back
                    await stream.WriteAsync(buffer, 0, bytesRead, cancellationToken);
                    EchosSent++;
                    Console.WriteLine($"[TcpTestServer] Echoed '{receivedData}' back to kernel");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Client handler error: {ex.Message}");
        }
    }

    /// <summary>
    /// Accepts kernel connections on the linger port. Each connection is
    /// echoed once and then deliberately held open — no FIN from this side —
    /// until the run is torn down. Reproduces a peer that lingers after the
    /// kernel calls Close() (issue #369).
    /// </summary>
    private async Task AcceptLingerConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var client = await _lingerListener!.AcceptTcpClientAsync(cancellationToken);
                Console.WriteLine($"[TcpTestServer] Accepted lingering-close connection from {client.Client.RemoteEndPoint}");

                // Handle client in background
                _ = HandleLingerClientAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TcpTestServer] Linger accept error: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Echoes the kernel's data back, then keeps the connection open without
    /// closing until cancellation. The kernel's FIN is ACKed by the OS stack
    /// but this side never sends its own FIN while the test is running.
    /// </summary>
    private async Task HandleLingerClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            var stream = client.GetStream();
            var buffer = new byte[1024];

            int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
            if (bytesRead > 0)
            {
                string receivedData = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                Console.WriteLine($"[TcpTestServer] Linger peer received: '{receivedData}', echoing and holding the connection open");

                await stream.WriteAsync(buffer, 0, bytesRead, cancellationToken);
            }

            // Hold our half of the connection open until the run ends.
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Linger client handler error: {ex.Message}");
        }
        finally
        {
            client.Dispose();
        }
    }

    /// <summary>
    /// Connects to kernel's TCP server and sends test data.
    /// Kernel listens, we connect and send "TEST_FROM_HOST", expect echo.
    /// Runs when the kernel asks (<see cref="ConnectRequest"/>), so its
    /// listener is up when the SYN leaves; the attempts below cover a
    /// connect the host side refuses, not a guest that is not ready.
    /// </summary>
    private async Task ConnectToKernelAsync(CancellationToken cancellationToken)
    {
        int attempts = 0;
        while (!cancellationToken.IsCancellationRequested && attempts < 10)
        {
            try
            {
                using var client = new TcpClient();
                Console.WriteLine($"[TcpTestServer] Attempting to connect to kernel at localhost:{_connectPort} (attempt {attempts + 1})");

                // Connect to kernel's listening socket via QEMU port forward
                await client.ConnectAsync(IPAddress.Loopback, _connectPort, cancellationToken);
                Console.WriteLine($"[TcpTestServer] Connected to kernel");

                var stream = client.GetStream();

                // Send test data
                byte[] testData = Encoding.ASCII.GetBytes("TEST_FROM_HOST");
                await stream.WriteAsync(testData, 0, testData.Length, cancellationToken);
                Console.WriteLine($"[TcpTestServer] Sent 'TEST_FROM_HOST' to kernel");

                // Wait for echo
                var buffer = new byte[1024];
                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                if (bytesRead > 0)
                {
                    string echoData = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                    LastEchoFromKernel = echoData;
                    Console.WriteLine($"[TcpTestServer] Received echo from kernel: '{echoData}'");
                }

                // Success - exit loop
                break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TcpTestServer] Connect attempt {attempts + 1} failed: {ex.Message}");
                attempts++;
                await Task.Delay(500, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Accepts kernel connections on the banner port. Each gets
    /// <see cref="Banner"/> and is closed right away, so its data and this
    /// side's FIN follow the handshake as a server that speaks first and
    /// hangs up sends them.
    /// </summary>
    private async Task AcceptBannerConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using TcpClient client = await _bannerListener!.AcceptTcpClientAsync(cancellationToken);
                Console.WriteLine($"[TcpTestServer] Accepted banner connection from {client.Client.RemoteEndPoint}, sending the banner and closing");

                byte[] banner = Encoding.ASCII.GetBytes(Banner);
                await client.GetStream().WriteAsync(banner, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TcpTestServer] Banner error: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Connects to the kernel's TCP server, sends <see cref="HalfCloseQuestion"/>,
    /// shuts down this side's sending half and reads the answer until the
    /// kernel's FIN. Runs when the kernel asks (<see cref="HalfCloseRequest"/>).
    /// </summary>
    private async Task HalfCloseToKernelAsync(CancellationToken cancellationToken)
    {
        // Only the connect is tried again, on a new client each time as
        // ConnectToKernelAsync does: an exchange that failed once is the
        // kernel's answer, not a refused connect.
        TcpClient? connected = null;
        for (int attempts = 1; connected is null && attempts <= 10; attempts++)
        {
            TcpClient candidate = new();
            try
            {
                await candidate.ConnectAsync(IPAddress.Loopback, _connectPort, cancellationToken);
                connected = candidate;
            }
            catch (OperationCanceledException)
            {
                candidate.Dispose();
                return;
            }
            catch (Exception ex)
            {
                candidate.Dispose();
                Console.WriteLine($"[TcpTestServer] Half-close connect attempt {attempts} failed: {ex.Message}");
                await Task.Delay(500, cancellationToken);
            }
        }

        if (connected is null)
        {
            return;
        }

        using TcpClient client = connected;
        try
        {
            NetworkStream stream = client.GetStream();
            byte[] question = Encoding.ASCII.GetBytes(HalfCloseQuestion);
            await stream.WriteAsync(question, cancellationToken);
            client.Client.Shutdown(SocketShutdown.Send);
            Console.WriteLine($"[TcpTestServer] Sent '{HalfCloseQuestion}' to kernel and shut down the sending side");

            // The kernel's FIN ends the answer; a kernel that never sends it
            // leaves the read to this bound.
            using CancellationTokenSource readBound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readBound.CancelAfter(TimeSpan.FromSeconds(10));
            StringBuilder answer = new();
            var buffer = new byte[1024];
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, readBound.Token)) > 0)
            {
                answer.Append(Encoding.ASCII.GetString(buffer, 0, bytesRead));
            }

            LastHalfCloseAnswer = answer.ToString();
            Console.WriteLine($"[TcpTestServer] Half-close answer from kernel: '{LastHalfCloseAnswer}'");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("[TcpTestServer] Half-close exchange cut short: no FIN from the kernel");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Half-close exchange failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts?.Cancel();
        _listener?.Stop();
        _lingerListener?.Stop();
        _bannerListener?.Stop();
        _cts?.Dispose();
    }
}
