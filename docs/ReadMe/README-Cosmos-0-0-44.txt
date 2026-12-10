Cosmos OS 0.0.44 - Test suite build repair

Corrects CS0037 in TestCommands.NetworkState: NetworkManager.Primary is a
NetworkAdapter value type, not a nullable reference. We already guard against
DeviceCount == 0; when one or more adapters exist, return PASS with the count.

This is a single-source-file correction to the 0.0.43 test framework.
It leaves all 50 named tests, dual console/serial reporting, testall,
help tests, and the existing audio implementation unchanged.

The package has not been compiled on the user's Windows machine or booted
in QEMU. Put this ZIP in Downloads and run UpdateAndRun.bat.
