Cosmos 0.0.6 — measured warning and packaging cleanup

Changes:
- InternetPacket's protected constructors now match the advertised extension point for deriving custom IPv4 packet types. Its PublicAPI.Unshipped.txt contract is updated in the same ZIP. Intended to resolve two RS0022 diagnostics; requires a real Windows build to verify.
- Validate the destination address on FindRoute before selecting the current default gateway. Intended to resolve its IDE0060 diagnostic without changing the existing simple route policy.
- Include one factual NuGet readme in each package, eliminating the repeated "missing a readme" packaging notices without hiding them.
- Record independent MSBuild diagnostic events in Logs\BuildMSBuildOutput.txt, as well as Logs\BuildOutput.txt and Logs\BuildNativeOutput.txt. Report distinct diagnostic lines and explicitly mark incomplete capture. This addresses the false zero-warning counter seen in 0.0.5.

Not changed:
- No blanket NoWarn, pragma, or analyzer disabling.
- Fixed NativeAOT runtime signatures and plug interfaces are preserved.
- The System-to-Core architectural warning remains open: the strict adjacent-layer rule is intentional and needs a deliberate architecture refactor, not an analyzer workaround.
- Updater run/commit options and 0.0.z naming are retained.

This ZIP is an incremental update, not a full source tree. It has been statically checked but NOT compiled on Windows or boot-tested in QEMU. Zero warnings are not claimed.
