// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.IO.Compression;
using System.Text;
using Cosmos.Kernel.System.Compression;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Compression;

/// <summary>
/// Checks <see cref="ZLibInflater"/> against the host's own System.IO.Compression,
/// which runs the native zlib: every compressed input comes from the host, or is
/// built byte by byte here, never from the code under test. The decoding loop is
/// the one .NET runs over the plug (<c>DeflateStream.ReadCore</c> and
/// <c>Inflater.ReadOutput</c>), so the zlib contract the BCL depends on is
/// checked at every call. The formats are passed by name: a public test method
/// cannot take the internal <see cref="InflateFormat"/>.
/// </summary>
[TestFixture]
public class ZLibInflaterTest
{
    private const byte GZipFlagText = 0x01;
    private const byte GZipFlagHeaderCrc = 0x02;
    private const byte GZipFlagExtra = 0x04;
    private const byte GZipFlagName = 0x08;
    private const byte GZipFlagComment = 0x10;

    private static readonly InflateFormat[] s_formats = [InflateFormat.Raw, InflateFormat.ZLib, InflateFormat.GZip];

    private static readonly (int Input, int Output)[] s_chunkings =
    [
        (1, 1),
        (1, 65536),
        (7, 13),
        (8192, 8192),
        (int.MaxValue, 1),
        (int.MaxValue, 1 << 20),
    ];

    // An empty payload is absent: the host's DeflateStream writes nothing at
    // all for it, so there is no stream to decode. The empty streams zlib
    // writes are below, byte by byte.
    private static readonly string[] s_payloadNames = ["byte", "short", "text", "random", "far-matches"];

    // What zlib writes for no data: a final fixed-Huffman block holding only
    // its end code, in each wrapper (the Adler-32 of nothing is 1, the CRC-32 0).
    private static readonly byte[] s_emptyRaw = [0x03, 0x00];
    private static readonly byte[] s_emptyZLib = [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01];
    private static readonly byte[] s_emptyGZip =
    [
        0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03,
        0x03, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    ];

    public class Inflate : ZLibInflaterTest
    {
        private static IEnumerable<TestCaseData> HostCompressedCases()
        {
            foreach (InflateFormat format in s_formats)
            {
                foreach (string payload in s_payloadNames)
                {
                    foreach (CompressionLevel level in new[] { CompressionLevel.Optimal, CompressionLevel.NoCompression })
                    {
                        foreach ((int input, int output) in s_chunkings)
                        {
                            yield return new TestCaseData(format.ToString(), payload, level, input, output);
                        }
                    }
                }
            }
        }

        [TestCaseSource(nameof(HostCompressedCases))]
        public void WhenTheHostCompressedIt_AndChunksVary_DecodesThePayloadToTheEnd(string formatName, string payloadName,
            CompressionLevel level, int inputChunk, int outputChunk)
        {
            InflateFormat format = Enum.Parse<InflateFormat>(formatName);
            byte[] payload = Payload(payloadName);
            byte[] compressed = Compress(format, payload, level);

            Decoded result = Decompress(format, compressed, inputChunk, outputChunk);

            Assert.That(result.Status, Is.EqualTo(InflateStatus.StreamEnd));
            Assert.That(result.Output, Is.EqualTo(payload));
            Assert.That(result.End, Is.EqualTo(compressed.Length));
        }

        [TestCase(1, 1)]
        [TestCase(3, 7)]
        [TestCase(5, 4096)]
        [TestCase(8192, 8192)]
        [TestCase(int.MaxValue, 100)]
        [TestCase(int.MaxValue, 1 << 20)]
        public void WhenGZipMembersFollowEachOther_DecodesThemInOrder(int inputChunk, int outputChunk)
        {
            byte[] first = Payload("text");
            byte[] second = Payload("random").AsSpan(0, 3000).ToArray();
            byte[] third = Encoding.ASCII.GetBytes("third member\n");
            byte[] data =
            [
                .. Compress(InflateFormat.GZip, first, CompressionLevel.Optimal),
                .. Compress(InflateFormat.GZip, second, CompressionLevel.Fastest),
                .. s_emptyGZip,
                .. Compress(InflateFormat.GZip, third, CompressionLevel.NoCompression),
            ];

            Decoded result = Decompress(InflateFormat.GZip, data, inputChunk, outputChunk);

            Assert.That(result.Status, Is.EqualTo(InflateStatus.StreamEnd));
            Assert.That(result.Output, Is.EqualTo((byte[])[.. first, .. second, .. third]));
            Assert.That(result.End, Is.EqualTo(data.Length));
        }

        [TestCase("Raw")]
        [TestCase("ZLib")]
        [TestCase("GZip")]
        public void WhenTheStreamHoldsNoData_EndsWithNoOutput(string formatName)
        {
            InflateFormat format = Enum.Parse<InflateFormat>(formatName);
            byte[] stream = format switch
            {
                InflateFormat.Raw => s_emptyRaw,
                InflateFormat.ZLib => s_emptyZLib,
                _ => s_emptyGZip,
            };

            foreach ((int input, int output) in s_chunkings)
            {
                Decoded result = Decompress(format, [.. stream, .. "TRAILING DATA"u8], input, output);

                Assert.That(result.Status, Is.EqualTo(InflateStatus.StreamEnd), $"chunks {input}/{output}");
                Assert.That(result.Output, Is.Empty, $"chunks {input}/{output}");
                Assert.That(result.End, Is.EqualTo(stream.Length), $"chunks {input}/{output}");
            }
        }

        [Test]
        public void WhenThereIsNoInput_ReportsNoProgress()
        {
            ZLibInflater inflater = new(InflateFormat.GZip);

            Assert.That(inflater.Inflate([], new byte[16], out int consumed, out int written), Is.EqualTo(InflateStatus.BufferError));
            Assert.That(consumed, Is.Zero);
            Assert.That(written, Is.Zero);
        }

        [TestCase(1, 1)]
        [TestCase(2, 5)]
        [TestCase(int.MaxValue, 1 << 20)]
        public void WhenTheGZipHeaderHasEveryOptionalField_SkipsThemAndDecodes(int inputChunk, int outputChunk)
        {
            byte[] payload = Payload("text");
            byte[] data = BuildGZip(payload, corruptHeaderCrc: false);

            Decoded result = Decompress(InflateFormat.GZip, data, inputChunk, outputChunk);

            Assert.That(result.Status, Is.EqualTo(InflateStatus.StreamEnd));
            Assert.That(result.Output, Is.EqualTo(payload));
        }

        [Test]
        public void WhenTheGZipHeaderCrcIsWrong_ReportsADataError()
        {
            byte[] data = BuildGZip(Payload("short"), corruptHeaderCrc: true);

            Assert.That(Decompress(InflateFormat.GZip, data, int.MaxValue, 1 << 20).Status, Is.EqualTo(InflateStatus.DataError));
        }

        [TestCase("Raw", 1, 1)]
        [TestCase("Raw", 7, 13)]
        [TestCase("Raw", int.MaxValue, 1 << 20)]
        [TestCase("ZLib", 1, 1)]
        [TestCase("ZLib", 7, 13)]
        [TestCase("ZLib", int.MaxValue, 1 << 20)]
        [TestCase("GZip", 1, 1)]
        [TestCase("GZip", 7, 13)]
        [TestCase("GZip", int.MaxValue, 1 << 20)]
        public void WhenBytesFollowTheStream_LeavesThemUnconsumed(string formatName, int inputChunk, int outputChunk)
        {
            InflateFormat format = Enum.Parse<InflateFormat>(formatName);
            foreach (string payloadName in s_payloadNames)
            {
                byte[] payload = Payload(payloadName);
                byte[] compressed = Compress(format, payload, CompressionLevel.Optimal);
                byte[] data = [.. compressed, .. "TRAILING DATA"u8];

                Decoded result = Decompress(format, data, inputChunk, outputChunk);

                Assert.That(result.Status, Is.EqualTo(InflateStatus.StreamEnd), payloadName);
                Assert.That(result.Output, Is.EqualTo(payload), payloadName);
                Assert.That(result.End, Is.EqualTo(compressed.Length), payloadName);
            }
        }

        [TestCase("Raw")]
        [TestCase("ZLib")]
        [TestCase("GZip")]
        public void WhenTheDataIsCutShort_StopsWithoutAnEnd(string formatName)
        {
            InflateFormat format = Enum.Parse<InflateFormat>(formatName);
            byte[] payload = Payload("text");
            byte[] compressed = Compress(format, payload, CompressionLevel.Optimal);
            foreach (int length in new[] { 0, 1, 2, compressed.Length / 2, compressed.Length - 1 })
            {
                foreach ((int input, int output) in s_chunkings)
                {
                    Decoded result = Decompress(format, compressed.AsSpan(0, length).ToArray(), input, output);

                    Assert.That(result.Status, Is.EqualTo(InflateStatus.Ok).Or.EqualTo(InflateStatus.BufferError),
                        $"length {length}, chunks {input}/{output}");
                    Assert.That(payload.AsSpan().StartsWith(result.Output), Is.True, $"length {length}, chunks {input}/{output}");
                }
            }
        }

        [TestCase("GZip", -8, "the CRC-32")]
        [TestCase("GZip", -1, "the size")]
        [TestCase("GZip", 0, "the first magic byte")]
        [TestCase("GZip", 2, "the method")]
        [TestCase("ZLib", -1, "the Adler-32")]
        [TestCase("ZLib", 1, "the header check")]
        public void WhenACheckOrAHeaderFieldIsCorrupted_ReportsADataError(string formatName, int index, string what)
        {
            InflateFormat format = Enum.Parse<InflateFormat>(formatName);
            byte[] data = Compress(format, Payload("text"), CompressionLevel.Optimal);
            int at = index < 0 ? data.Length + index : index;
            data[at] ^= 0x01;

            Assert.That(Decompress(format, data, int.MaxValue, 1 << 20).Status, Is.EqualTo(InflateStatus.DataError), what);
        }

        [Test]
        public void WhenTheBlockTypeIsReserved_ReportsADataError()
        {
            Assert.That(Decompress(InflateFormat.Raw, [0x07], int.MaxValue, 1 << 20).Status, Is.EqualTo(InflateStatus.DataError));
        }

        [Test]
        public void WhenAStoredBlockLengthDisagreesWithItsComplement_ReportsADataError()
        {
            byte[] data = [0x01, 0x05, 0x00, 0x00, 0x00];

            Assert.That(Decompress(InflateFormat.Raw, data, int.MaxValue, 1 << 20).Status, Is.EqualTo(InflateStatus.DataError));
        }

        [Test]
        public void WhenTheZLibWindowIsAbove32K_ReportsADataError()
        {
            Assert.That(InflateWithZLibHeader(0x88, presetDictionary: false), Is.EqualTo(InflateStatus.DataError));
        }

        [Test]
        public void WhenTheZLibMethodIsNotDeflate_ReportsADataError()
        {
            Assert.That(InflateWithZLibHeader(0x77, presetDictionary: false), Is.EqualTo(InflateStatus.DataError));
        }

        [Test]
        public void WhenTheZLibHeaderAsksForADictionary_ReportsNeedDictionary()
        {
            Assert.That(InflateWithZLibHeader(0x78, presetDictionary: true), Is.EqualTo(InflateStatus.NeedDictionary));
        }

        [Test]
        public void WhenReservedGZipFlagsAreSet_ReportsADataError()
        {
            byte[] data = Compress(InflateFormat.GZip, Payload("short"), CompressionLevel.Optimal);
            data[3] |= 0x20;

            Assert.That(Decompress(InflateFormat.GZip, data, int.MaxValue, 1 << 20).Status, Is.EqualTo(InflateStatus.DataError));
        }

        [Test]
        public void WhenItFailedOnce_AndValidDataFollows_KeepsReportingTheError()
        {
            ZLibInflater inflater = new(InflateFormat.Raw);
            byte[] output = new byte[16];

            Assert.That(inflater.Inflate([0x07], output, out _, out _), Is.EqualTo(InflateStatus.DataError));
            Assert.That(inflater.Inflate(Compress(InflateFormat.Raw, [1, 2, 3], CompressionLevel.Optimal), output, out _, out _),
                Is.EqualTo(InflateStatus.DataError));
        }

        [Test]
        public void WhenTheInputDropsWhatItLeftUnconsumed_ReportsAStreamError()
        {
            // A megabyte of zeros fills the decoder's 32 KiB window from the
            // first few input bytes, so it stops holding most of the input.
            byte[] data = Compress(InflateFormat.Raw, new byte[1 << 20], CompressionLevel.Optimal);
            ZLibInflater inflater = new(InflateFormat.Raw);
            byte[] output = new byte[1];

            Assert.That(inflater.Inflate(data, output, out int consumed, out int written), Is.EqualTo(InflateStatus.Ok));
            Assert.That(written, Is.EqualTo(1));
            Assert.That(consumed, Is.LessThan(data.Length / 2), "the decoder must leave what it has not decoded");
            Assert.That(inflater.Inflate([], output, out _, out _), Is.EqualTo(InflateStatus.StreamError));
        }

        [Test]
        public void WhenThereIsNoRoom_ReportsNoProgress()
        {
            byte[] data = Compress(InflateFormat.Raw, Payload("text"), CompressionLevel.Optimal);
            ZLibInflater inflater = new(InflateFormat.Raw);

            Assert.That(inflater.Inflate(data, [], out int consumed, out int written), Is.EqualTo(InflateStatus.BufferError));
            Assert.That(consumed, Is.Zero);
            Assert.That(written, Is.Zero);
        }

        /// <summary>
        /// Decodes a zlib stream whose header is <paramref name="cmf"/> and a
        /// flag byte made valid for it, around the host's raw DEFLATE.
        /// </summary>
        private static InflateStatus InflateWithZLibHeader(int cmf, bool presetDictionary)
        {
            int flags = presetDictionary ? 0x20 : 0;
            flags += 31 - (((cmf << 8) | flags) % 31);
            byte[] body = Compress(InflateFormat.Raw, Payload("short"), CompressionLevel.Optimal);
            byte[] data = [(byte)cmf, (byte)flags, .. body, 0, 0, 0, 0];

            return Decompress(InflateFormat.ZLib, data, int.MaxValue, 1 << 20).Status;
        }
    }

    private sealed record Decoded(byte[] Output, InflateStatus Status, int End);

    /// <summary>
    /// Runs <see cref="ZLibInflater"/> the way .NET runs zlib: it hands input
    /// over in chunks only once the last chunk is used up, reads output in
    /// chunks, and at the end of a gzip member starts the next one when the
    /// bytes left begin with the gzip magic.
    /// </summary>
    /// <returns>The output, the last status, and the offset of the first byte
    /// the inflater left unconsumed.</returns>
    private static Decoded Decompress(InflateFormat format, byte[] data, int inputChunk, int outputChunk)
    {
        ZLibInflater inflater = new(format);
        MemoryStream result = new();
        byte[] buffer = new byte[outputChunk];
        int next = 0;
        int position = 0;
        int available = 0;
        bool finished = false;
        InflateStatus status = InflateStatus.BufferError;

        // Every call consumes input or writes output, so this bounds a correct run.
        int maxCalls = (4 * data.Length) + (4 * 1024 * 1024) + 16;
        for (int call = 0; call < maxCalls; call++)
        {
            status = inflater.Inflate(data.AsSpan(position, available), buffer, out int consumed, out int written);
            Assert.That(consumed, Is.InRange(0, available));
            Assert.That(written, Is.InRange(0, outputChunk));
            position += consumed;
            available -= consumed;
            result.Write(buffer, 0, written);

            if (status is not (InflateStatus.Ok or InflateStatus.BufferError or InflateStatus.StreamEnd))
            {
                return new Decoded(result.ToArray(), status, position);
            }

            if (status != InflateStatus.StreamEnd)
            {
                // zlib's rule, without which DeflateStream calls again forever.
                Assert.That(available == 0 || written == outputChunk, Is.True,
                    $"returned {status} with {available} bytes of input and room for output left");
            }
            else
            {
                finished = true;
                bool nextMember = format == InflateFormat.GZip && available > 0 && data[position] == 0x1F
                    && (available == 1 || data[position + 1] == 0x8B);
                if (nextMember)
                {
                    inflater.Reset(InflateFormat.GZip);
                    finished = false;
                }
            }

            bool done = finished && (format != InflateFormat.GZip || available > 0);
            if (done)
            {
                return new Decoded(result.ToArray(), status, position);
            }

            if (written == 0 && available == 0)
            {
                int count = Math.Min(inputChunk, data.Length - next);
                if (count == 0)
                {
                    return new Decoded(result.ToArray(), finished ? InflateStatus.StreamEnd : status, next);
                }

                position = next;
                available = count;
                next += count;
            }
        }

        Assert.Fail($"no end after {maxCalls} calls");
        return new Decoded([], status, 0);
    }

    private static byte[] Compress(InflateFormat format, byte[] payload, CompressionLevel level)
    {
        MemoryStream output = new();
        using (Stream stream = format switch
        {
            InflateFormat.Raw => new DeflateStream(output, level, leaveOpen: true),
            InflateFormat.ZLib => new ZLibStream(output, level, leaveOpen: true),
            _ => new GZipStream(output, level, leaveOpen: true),
        })
        {
            stream.Write(payload);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Builds a gzip member with every optional header field, around the host's
    /// raw DEFLATE of <paramref name="payload"/>.
    /// </summary>
    private static byte[] BuildGZip(byte[] payload, bool corruptHeaderCrc)
    {
        byte flags = GZipFlagText | GZipFlagHeaderCrc | GZipFlagExtra | GZipFlagName | GZipFlagComment;
        List<byte> header = [0x1F, 0x8B, 8, flags, 0x78, 0x56, 0x34, 0x12, 0, 3];

        // FEXTRA: XLEN 6, one subfield "Co" of two data bytes.
        header.AddRange([6, 0, (byte)'C', (byte)'o', 2, 0, 0xAA, 0xBB]);
        header.AddRange("payload.txt\0"u8.ToArray());
        header.AddRange("built byte by byte\0"u8.ToArray());
        uint check = ReferenceCrc32([.. header]) & 0xFFFF;
        if (corruptHeaderCrc)
        {
            check ^= 1;
        }

        header.AddRange([(byte)check, (byte)(check >> 8)]);

        uint crc = ReferenceCrc32(payload);
        uint size = (uint)payload.Length;
        return
        [
            .. header,
            .. Compress(InflateFormat.Raw, payload, CompressionLevel.Optimal),
            (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24),
            (byte)size, (byte)(size >> 8), (byte)(size >> 16), (byte)(size >> 24),
        ];
    }

    /// <summary>A bit-at-a-time CRC-32, independent of the table in the code under test.</summary>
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

    private static byte[] Payload(string name)
    {
        switch (name)
        {
            case "byte":
                return [0x42];
            case "short":
                return "hello hello hello, compressed world\n"u8.ToArray();
            case "text":
            {
                StringBuilder text = new();
                for (int i = 0; i < 4000; i++)
                {
                    text.Append(i).Append(" line of text, block ").Append(i % 37).Append(", word ").Append((i * i) % 101).Append('\n');
                }

                return Encoding.ASCII.GetBytes(text.ToString());
            }
            case "random":
            {
                byte[] random = new byte[70000];
                new Random(1234).NextBytes(random);
                return random;
            }
            case "far-matches":
            {
                // A random block repeated 30000 bytes later: matches close to
                // the far end of the 32 KiB window.
                byte[] block = new byte[20000];
                byte[] gap = new byte[10000];
                Random random = new(99);
                random.NextBytes(block);
                random.NextBytes(gap);
                return [.. block, .. gap, .. block];
            }
            default:
                throw new ArgumentException($"no payload named {name}", nameof(name));
        }
    }
}
