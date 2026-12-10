Cosmos OS incremental source update 0.0.32
==========================================
Base update: Cosmos-0-0-31.zip
Branch: Multi-Kernel-Development

This is a changed-files ZIP intended to be installed with the existing
UpdateAndRun.bat updater. It is not a full repository or a compiled ISO.

Change:
  src/Cosmos.Kernel.System/Network/NativeTcpSocketBackend.cs
  Fix IDE0019 in Connect by matching Address4 directly. This preserves
  nonblocking TCP connect behaviour and return values.

IMPORTANT: This update does not implement TCP Listen/Accept and does not
resolve the NAOT0007 logging-layer warning or the IDE0060/CA2201 warnings.
Those areas need further source changes and build validation.

Testing: Source substitution reviewed against the named GitHub branch.
A successful Windows NativeAOT build, runtime boot and zero-warning result
have NOT been verified in this environment.
