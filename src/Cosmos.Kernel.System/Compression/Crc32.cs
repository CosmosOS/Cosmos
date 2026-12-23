// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// CRC-32 as gzip and zip compute it (ISO 3309, the reflected polynomial
/// 0xEDB88320), one buffer at a time.
/// </summary>
internal static class Crc32
{
    private const uint Polynomial = 0xEDB88320;

    private static readonly uint[] s_table = CreateTable();

    /// <summary>
    /// Continues a checksum over <paramref name="data"/>.
    /// </summary>
    /// <param name="crc">The checksum of the bytes before, 0 for none.</param>
    /// <param name="data">The next bytes.</param>
    /// <returns>The checksum of all the bytes so far.</returns>
    internal static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        uint value = ~crc;
        for (int i = 0; i < data.Length; i++)
        {
            value = s_table[(value ^ data[i]) & 0xFF] ^ (value >> 8);
        }

        return ~value;
    }

    private static uint[] CreateTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? (value >> 1) ^ Polynomial : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}
