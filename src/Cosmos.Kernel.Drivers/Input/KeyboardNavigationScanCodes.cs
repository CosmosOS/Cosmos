// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Drivers.Input;

/// <summary>
/// Virtual set-1 make codes reserved for the dedicated navigation cluster.
/// They must match KeyboardLayout's reserved navigation codes. As with
/// right Alt (0x60) and keypad divide (0x61), these codes preserve a
/// physical-key distinction across the existing byte-valued keyboard sink.
/// </summary>
internal static class KeyboardNavigationScanCodes
{
    internal const byte Home = 0x62;
    internal const byte Up = 0x63;
    internal const byte PageUp = 0x64;
    internal const byte Left = 0x65;
    internal const byte Right = 0x66;
    internal const byte End = 0x67;
    internal const byte Down = 0x68;
    internal const byte PageDown = 0x69;
    internal const byte Insert = 0x6A;
    internal const byte Delete = 0x6B;
}
