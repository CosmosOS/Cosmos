Cosmos OS incremental source update 0.0.35
==========================================
Base update: Cosmos-0-0-34.zip
Branch: Multi-Kernel-Development

The current Cosmos.Kernel.System.Diagnostics.Log facade deliberately sends
serial output to Cosmos.Kernel.Core.IO.Serial. The System project already has
an explicit Core project reference. Its early-boot logging behavior should
not be changed merely to remove an analyzer warning.

Added: src/Cosmos.Kernel.System/Diagnostics/.editorconfig
  NAOT0007 is exempted for Log.cs ONLY. The layer analyzer remains active
  for all other files in Cosmos.Kernel.System. This is a scoped diagnostic
  exception, NOT an architectural separation of Core and System.

No source code or NativeAOT ABI signatures were changed in this release.
Version 0.0.34's IDE0060 and CA2201 editorconfig files are retained from
previous incremental updates and are not shipped again here.

Unverified: No local Windows NativeAOT build or QEMU run was possible here.
Use UpdateAndRun.bat; it must not launch QEMU when compilation fails.
