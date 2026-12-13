// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.Compression;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Compression;

[TestFixture]
public class Crc32Test
{
    public class Update : Crc32Test
    {
        // The check value of the CRC-32 that gzip uses (ISO 3309 and
        // ITU-T V.42), over the ASCII digits 1 to 9.
        [Test]
        public void WhenGivenTheStandardCheckInput_ReturnsTheCheckValue()
        {
            Assert.That(Crc32.Update(0, "123456789"u8), Is.EqualTo(0xCBF43926u));
        }

        [Test]
        public void WhenTheInputComesInTwoParts_ReturnsTheChecksumOfTheWhole()
        {
            ReadOnlySpan<byte> check = "123456789"u8;

            Assert.That(Crc32.Update(Crc32.Update(0, check[..4]), check[4..]), Is.EqualTo(0xCBF43926u));
        }

        [TestCase(0u)]
        [TestCase(0xCBF43926u)]
        public void WhenTheInputIsEmpty_ReturnsTheChecksumItWasGiven(uint crc)
        {
            Assert.That(Crc32.Update(crc, []), Is.EqualTo(crc));
        }
    }
}
