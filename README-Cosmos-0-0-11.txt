COSMOS GEN3 MULTI-KERNEL — UPDATE 0.0.11
=========================================

Install: Place Cosmos-0-0-11.zip in the Downloads folder and run the existing
UpdateAndRun.bat. The updater applies this incremental patch, builds x64 and
ARM64, and starts QEMU only after a successful build.

The UpdateAndRun.bat commands "run" (launch existing ISO) and "commit"
(commit/push the source to ProjectLithos/Cosmos via local git) are preserved.

CHANGES
-------
* Corrected missing-method-instantiation nullability in imported .NET 10
  MethodNameFormatter, with a guarded lookup when no generic context exists.
* Replaced seven publicly exposed array-valued properties with explicit
  access APIs, preserving live writable buffers for images and Ethernet,
  TCP and UDP packets rather than copying their data.
* DNS answer data and DHCP/TCP option payloads now use read-only memory
  views, preserving copies and the existing no-payload/null distinctions.
* Updated corresponding PublicAPI.Unshipped declarations, the VMware SVGA
  driver and affected graphics/network tests to compile against the new APIs.
* New static regression tests at tools/test_release_0_0_11.py.

API MIGRATION (intentional pre-1.0 breaking change)
--------------------------------------------------
  image.RawData         -> image.GetRawData()
  ethernet.RawData      -> ethernet.GetRawData()
  udpPacket.RawData     -> udpPacket.GetRawData()
  tcpPacket.RawData     -> tcpPacket.GetRawData()
  dnsAnswer.Address     -> ReadOnlyMemory<byte>? (read with .Value.Span)
  dhcpOption.Data       -> ReadOnlyMemory<byte>  (read with .Span)
  tcpOption.Data        -> ReadOnlyMemory<byte>? (read with .Value.Span)

The GetRawData() methods return the original mutable array, not a new copy.
The existing internal RawData properties are retained for intra-assembly
packet serialization, checksums and image decoding.

KNOWN ISSUES / VERIFICATION
---------------------------
Your last (0.0.10) Windows build succeeded with 205 distinct warning
locations and 0 reported compiler errors. 0.0.11 targets nine warning
locations (2 nullable + 7 array-property warnings). Further work remains:
188 IDE0060 unused-parameter warnings are concentrated in NativeAOT ABI
shims and other fixed interfaces; seven CA2201 exception warnings and one
NAOT0007 architectural dependency warning also remain. None was disabled.

Package SHA256 integrity, source checks, foundational checks and runtime audit
checks pass locally. Windows .NET compilation, both-architecture warning
counts, image generation and QEMU boot MUST be checked on your machine.
This update is not certified warning-free.

Debug messages continue to Log\BuildDebugOutput.txt and remain separate
from normal console progress, warnings and errors.
