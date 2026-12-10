Cosmos OS 0.0.30 — optional NativeAOT IPv4 UDP descriptor bridge
====================================================================

Apply after Cosmos-0-0-29.zip using the existing UpdateAndRun.bat.
The updater, QEMU launchers, boot partition and persistent Users disk are
unchanged. No disk image is included and no partition is reformatted.

What changed
------------
* Add Core-owned native socket descriptor registry with unique handle allocation,
  lifetime ownership, thread-safe lookups, Close and descriptor flag queries.
* Define Core-internal provider contracts so Cosmos.Kernel.Core never depends
  on Cosmos.Kernel.System or on a particular network driver.
* When CosmosEnableNetwork enables NetworkManager, System registers an adapter
  to the existing Cosmos UDP client/packet stack.
* Provide real native SystemNative_Socket, Bind, Connect, Send, Receive,
  GetSockName, GetPeerName, GetSocketType, GetBytesAvailable and Close paths
  for registered IPv4 UDP sockets, retaining all bundled NativeAOT signatures.
* Validate native sockaddr_in family and network-byte-order port/addresses;
  check pointer and capacity before native reads/writes.
* Reserve ephemeral local ports for a connected or port-zero UDP bind.
  Reject occupied ports and unsupported explicit interface-address binding.
* Preserve datagram boundaries, filter received datagrams on connected UDP
  sockets by remote address/port, and reject oversize IPv4 UDP messages.
* Fcntl for live descriptors supports querying flags and NONBLOCK=1 only.
  NONBLOCK=0 is rejected: the backend does not yet offer blocking waits.
* Correctly report EAGAIN on an empty receive queue, ENOTCONN before connect,
  ENETUNREACH when no route is configured, and EBADF for stale descriptors.
* Unsupported native TCP, IPv6, multicast, event polling, options and
  send/receive ancillary-message paths remain unsupported. No fake success.

Compatibility and limitations
-----------------------------
* This is native System.Native UDP interoperability. The existing managed
  SocketPlug implementation remains unchanged.
* The registry is currently kernel-global. Per-process descriptor ownership,
  epoll/socket-event readiness, native TCP, blocking waits, and full socket
  option support are not implemented.
* Socket receive is nonblocking. Only socket flags=0 are accepted for the
  native Send/Receive exports. TCP and IPv6 remain unavailable through this
  native descriptor backend, even if other Cosmos networking APIs support them.
* Compiled binaries and QEMU networking could not be tested here: the checks
  below are structural contracts and not proof of native runtime operation.
* None of IDE0060, CA1819, NU5100 or NU5128 is claimed fully resolved.
  No warning suppressions or NativeAOT ABI signature changes were added.

Verification
------------
197 release source regression checks across carried-forward suites and
Cosmos 0.0.30, 10 runtime audit checks, foundation tests, plus archive and
manifest SHA-256 verification all pass. Windows compilation and QEMU boot
remain unverified.

Installation
------------
Put Cosmos-0-0-30.zip in Windows Downloads and run UpdateAndRun.bat.
If the Windows build reports a compiler error or QEMU faults, retain the logs
and use them for a follow-up compatibility repair.
