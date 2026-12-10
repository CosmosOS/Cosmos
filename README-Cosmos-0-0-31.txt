Cosmos OS 0.0.31 — NativeAOT IPv4 TCP client bridge (first phase)
=================================================================

Apply after Cosmos-0-0-30.zip using UpdateAndRun.bat. This incremental
patch changes source only; no virtual disk or QEMU configuration is bundled.
Your persistent Users partition, protected Boot partition and boot-time
history are not modified or reformatted.

What changed
------------
* Add optional Core-owned native IPv4 TCP descriptor registry and System-owned
  TCP backend, independent from the working NativeAOT UDP descriptor registry.
* Register TCP factory only when the OS developer enables networking.
* Implement native AF_INET / SOCK_STREAM / IPPROTO_TCP socket creation;
  support the existing protocol=0 option.
* Bind native TCP client endpoints to valid IPv4 local address and reserved
  local port, including bounded ephemeral-port selection and release on close.
* Connect by initiating a real SYN with the Cosmos TCP state machine. Return
  EINPROGRESS while the handshake is unfinished; do not busy-wait or pretend
  an immediate connection occurred.
* Nonblocking TCP send queues a single segment per call (up to 536 bytes),
  honors the advertised TCP send window, and returns a partial byte count.
* Nonblocking TCP receive consumes the Cosmos stream receive queue, returns
  EAGAIN with no data, and returns 0 bytes on graceful peer shutdown.
* Wire GetBytesAvailable, GetSockName, GetPeerName, GetSocketType and
  GetSocketErrorOption for live TCP handles. During pending connection,
  SO_ERROR reflects EINPROGRESS; refused/closed connections are distinguished.
* Extend fcntl descriptor flags and Close to TCP. Close sends FIN where
  appropriate, detaches in-progress closing state machines, or tears down
  an unfinished handshake. Existing UDP behavior is preserved.
* Reserve separate ranges for UDP and TCP native descriptors and reject
  namespace exhaustion rather than aliasing a live descriptor.

Explicit limitations
--------------------
* This is the FIRST TCP client transport phase. TCP Listen, Accept, Shutdown,
  IPv6, socket event ports, blocking I/O, and the full socket option surface
  are NOT implemented. These must keep returning unsupported rather than
  fabricating success. Ordinary .NET Socket asynchronous I/O still needs an
  event/readiness backend; a nonblocking connect may return EINPROGRESS and
  cannot yet be awaited by the standard native Socket event path.
* This is a separate native System.Native backend. The existing managed
  SocketPlug TCP implementation remains intact.
* The descriptor table is kernel-global; process-specific resource ownership,
  robust TCP listener binding conflict checks, backpressure wakeups and
  concurrency stress testing are future work.
* The TCP state machine's preexisting protocol limitations (e.g. simple
  initial sequence generation, retry policy) are not corrected here.
* This update does not fix NuGet task packaging or CA1819 warnings. It adds
  no compiler-warning suppressions and does not alter NativeAOT entry-point
  signatures, updater scripts, disk files or partitions.
* Compiled binaries and QEMU networking have NOT been tested here. The checks
  are source-level and cannot establish runtime correctness.

Verification
------------
210 release source regression tests across 23 suites (including 13 new TCP
bridge checks), 10 runtime audit tests and foundation tests pass. ZIP manifest
and SHA-256 checks are verified separately. Windows build and QEMU tests are
still necessary to confirm NativeAOT linking and TCP communication.

Installation
------------
Place Cosmos-0-0-31.zip in Windows Downloads and run UpdateAndRun.bat.
Retain build logs if any compile or native-link errors occur.
