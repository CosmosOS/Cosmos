// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.ThirdParty.Brotli;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Compression;

/// <summary>
/// Checks the static dictionary that generate.py writes from the Brotli
/// library's C sources against what RFC 7932 states, so a regenerated table
/// cannot drift from the format.
/// </summary>
[TestFixture]
public class BrotliDictionaryDataTest
{
    public class Data : BrotliDictionaryDataTest
    {
        [Test]
        public void WhenRead_HasTheSizeAndCrc32TheRfcStates()
        {
            byte[] dictionary = BrotliDictionaryData.Data.ToArray();

            Assert.That(dictionary.Length, Is.EqualTo(122784));
            Assert.That(ReferenceCrc32(dictionary), Is.EqualTo(0x5136CB04u));
        }
    }

    public class OffsetsByLength : BrotliDictionaryDataTest
    {
        [Test]
        public void WhenTheWordGroupsAreLaidEndToEnd_TheyFillTheDictionaryExactly()
        {
            int end = BrotliDictionaryData.OffsetsByLength[4];
            for (int length = 4; length <= 24; length++)
            {
                Assert.That(BrotliDictionaryData.OffsetsByLength[length], Is.EqualTo(end), $"length {length}");
                end += length << BrotliDictionaryData.SizeBitsByLength[length];
            }

            Assert.That(end, Is.EqualTo(BrotliDictionaryData.Data.Length));
        }
    }

    /// <summary>A bit-at-a-time CRC-32, independent of any table.</summary>
    private static uint ReferenceCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }
}
