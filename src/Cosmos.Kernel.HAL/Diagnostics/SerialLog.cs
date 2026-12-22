// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.IO;

namespace Cosmos.Kernel.HAL.Diagnostics;

/// <summary>
/// Internal HAL boundary for the System logging facade. The underlying
/// Core serial driver owns formatting, locking and hardware access.
/// </summary>
internal static class SerialLog
{
    internal static void WriteString(string text) => Serial.WriteString(text);
    internal static void WriteNumber(ulong number) => Serial.WriteNumber(number);
    internal static void WriteNumber(uint number) => Serial.WriteNumber(number);
    internal static void WriteNumber(int number) => Serial.WriteNumber(number);
    internal static void WriteNumber(long number) => Serial.WriteNumber(number);
    internal static void WriteHex(ulong number) => Serial.WriteHex(number);
    internal static void WriteHex(uint number) => Serial.WriteHex(number);
    internal static void WriteHexWithPrefix(ulong number) => Serial.WriteHexWithPrefix(number);
    internal static void WriteHexWithPrefix(uint number) => Serial.WriteHexWithPrefix(number);
    internal static void Write(ReadOnlySpan<object?> args) => Serial.Write(args);
    internal static void WriteBytes(ReadOnlySpan<byte> bytes) => Serial.WriteBytes(bytes);
}
