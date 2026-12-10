Cosmos OS 0.0.29 — NativeAOT socket ABI completeness and TCP-state mapping
===============================================================================

Apply after Cosmos-0-0-28.zip using the existing UpdateAndRun.bat.
The updater is unchanged, and existing QEMU disk data is not altered.

Changes
-------
* Add these eight missing exports from the bundled .NET Unix System.Native PAL:
    SystemNative_Bind
    SystemNative_Listen
    SystemNative_Accept
    SystemNative_Shutdown
    SystemNative_Disconnect
    SystemNative_GetControlMessageBufferSize
    SystemNative_TryGetIPPacketInformation
    SystemNative_MapTcpState
* Validate the socket bind protocol/address size and reject malformed pointers.
* Reject negative listen backlog and invalid socket shutdown modes.
* For failed accept calls, initialise the accepted descriptor to -1 and the
  peer address length to zero, without exposing uninitialised native values.
* Clearly distinguish negative invalid descriptors (EBADF) from nonnegative
  descriptors that this kernel cannot service as native sockets (ENOTSUP).
  Native socket operations do NOT falsely report success.
* Implement Linux IPv4/IPv6 packet-info CMSG_SPACE lengths for 64-bit Linux
  (32 and 40 bytes; both enabled = 72 bytes).
* Report no packet-info result while NativeAOT ReceiveMessage remains unsupported.
* Implement Linux TCP state translation to managed TcpState values, including
  TCP_NEW_SYN_RECV and the Unknown fallback.
* Add 10 static regression tests based on the in-tree .NET runtime P/Invokes.

Warnings and limitations
------------------------
* New native entry points preserve the required managed ABI shapes.
* No new diagnostic suppressions, removal of mandatory arguments, or fake
  success return codes are introduced.
* Native BSD sockets do not yet exist; the separate managed Cosmos socket
  plug is not wired to the native System.Native descriptor ABI. Connecting
  them safely needs a native descriptor table and lifecycle management.
* Previous IDE0060, CA1819, NU5100 and NU5128 issues have NOT been claimed fixed.
* No Windows compiler/QEMU is available in the packaging environment. A
  successful Windows compilation and boot are NOT verified by these tests.

Validation
----------
184 release source regression checks pass, 10 runtime-audit checks pass, and
static foundation checks pass. ZIP paths and SHA256 manifest checked.

Installation
------------
Put Cosmos-0-0-29.zip in Windows Downloads and run UpdateAndRun.bat.
The same boot disk, persistent Users partition and four-vCPU QEMU settings apply.
