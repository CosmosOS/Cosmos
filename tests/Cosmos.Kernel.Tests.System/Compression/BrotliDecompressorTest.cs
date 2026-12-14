// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Cosmos.Kernel.System.Compression;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Compression;

/// <summary>
/// Checks <see cref="BrotliDecompressor"/> against the host's native Brotli
/// library, the one .NET ships in System.IO.Compression.Native. Every stream
/// comes from the host's encoder, called directly to reach the settings
/// <c>BrotliEncoder</c> does not expose (the mode and the distance
/// parameters), is a host stream with bytes changed here, or is written bit
/// by bit here; none comes from the code under test. The decoding loop is
/// <c>BrotliDecoder.Decompress</c>'s, which <c>BrotliStream</c> runs over the
/// plug, so the library's contract .NET depends on is checked at every call.
/// The host's decoder gives the expected result of every damaged or cut
/// stream.
/// </summary>
[TestFixture]
public partial class BrotliDecompressorTest
{
    private const int MaxCalls = 50_000_000;

    // Damaged streams can claim up to 16 MiB per meta-block: the comparison
    // stops both decoders at the same output size.
    private const int OutputLimit = 1 << 22;

    private const int ModeGeneric = 0;
    private const int ModeText = 1;
    private const int ModeFont = 2;

    private static readonly (int Input, int Output)[] s_chunkings =
    [
        (1, 1),
        (1, 65536),
        (7, 13),
        (8192, 8192),
        (int.MaxValue, 1),
        (int.MaxValue, 1 << 20),
    ];

    private static readonly string[] s_payloadNames =
        ["empty", "byte", "short", "text", "prose", "utf8", "random", "far-matches", "font-like"];

    // Quality, window bits, mode, NPOSTFIX, NDIRECT. Below quality 10 the
    // encoder codes distances with the NPOSTFIX and NDIRECT it is given, or
    // with 1 and 12 in font mode; at 10 and 11 it picks the cheapest for each
    // meta-block, which gives 0/1, 0/2, 0/15, 1/6 and 3/120 on these payloads.
    private static readonly (int Quality, int Window, int Mode, int Postfix, int Direct)[] s_settings =
    [
        (0, 22, ModeGeneric, 0, 0),
        (1, 16, ModeGeneric, 0, 0),
        (4, 18, ModeGeneric, 0, 0),
        (6, 22, ModeText, 0, 0),
        (9, 22, ModeGeneric, 0, 0),
        (11, 22, ModeGeneric, 0, 0),
        (11, 10, ModeGeneric, 0, 0),
        (11, 24, ModeGeneric, 0, 0),
        (11, 22, ModeFont, 0, 0),
        (9, 22, ModeFont, 0, 0),
        (9, 22, ModeGeneric, 3, 120),
        (5, 20, ModeGeneric, 2, 4),
    ];

    private static readonly Dictionary<string, byte[]> s_streams = [];

    public class Decompress : BrotliDecompressorTest
    {
        private static IEnumerable<TestCaseData> HostCompressedCases()
        {
            foreach (string payload in s_payloadNames)
            {
                foreach ((int quality, int window, int mode, int postfix, int direct) in s_settings)
                {
                    foreach ((int input, int output) in s_chunkings)
                    {
                        yield return new TestCaseData(payload, quality, window, mode, postfix, direct, input, output);
                    }
                }
            }
        }

        private static IEnumerable<TestCaseData> BaseStreams()
        {
            yield return new TestCaseData("text-font");
            yield return new TestCaseData("prose-q5");
            yield return new TestCaseData("utf8-q9");
            yield return new TestCaseData("random-q1");
            yield return new TestCaseData("flushed");
        }

        [TestCaseSource(nameof(HostCompressedCases))]
        public void WhenTheHostCompressedIt_AndChunksVary_DecodesThePayloadToTheEnd(string payloadName, int quality,
            int window, int mode, int postfix, int direct, int inputChunk, int outputChunk)
        {
            byte[] payload = Payload(payloadName);
            byte[] compressed = HostStream(payloadName, quality, window, mode, postfix, direct);

            Decoded result = DecompressInChunks(compressed, inputChunk, outputChunk);

            Assert.That(result.Status, Is.EqualTo(OperationStatus.Done));
            Assert.That(result.Output, Is.EqualTo(payload));
            Assert.That(result.End, Is.EqualTo(compressed.Length));
        }

        [TestCase(1, 1)]
        [TestCase(3, 7)]
        [TestCase(5, 4096)]
        [TestCase(8192, 8192)]
        [TestCase(int.MaxValue, 100)]
        [TestCase(int.MaxValue, 1 << 20)]
        public void WhenTheEncoderFlushesAndWritesMetadata_DecodesEveryPart(int inputChunk, int outputChunk)
        {
            byte[] first = Payload("text");
            byte[] second = Payload("random").AsSpan(0, 3000).ToArray();
            byte[] third = Payload("prose");
            byte[] compressed = FlushedStream();

            Decoded result = DecompressInChunks(compressed, inputChunk, outputChunk);

            Assert.That(result.Status, Is.EqualTo(OperationStatus.Done));
            Assert.That(result.Output, Is.EqualTo((byte[])[.. first, .. second, .. third]));
            Assert.That(result.End, Is.EqualTo(compressed.Length));
        }

        [Test]
        public void WhenDataFollowsTheStream_StopsAtItsEnd()
        {
            byte[] payload = Payload("prose");
            byte[] compressed = HostStream("prose", 11, 22, ModeText, 0, 0);
            byte[] data = [.. compressed, .. "TRAILING DATA"u8];

            foreach ((int input, int output) in s_chunkings)
            {
                Decoded result = DecompressInChunks(data, input, output);

                Assert.That(result.Status, Is.EqualTo(OperationStatus.Done), $"chunks {input}/{output}");
                Assert.That(result.Output, Is.EqualTo(payload), $"chunks {input}/{output}");
                Assert.That(result.End, Is.EqualTo(compressed.Length), $"chunks {input}/{output}");
            }
        }

        [Test]
        public void WhenThereIsNoInput_AsksForInputWithoutProgress()
        {
            BrotliDecompressor decompressor = new();
            byte[] output = new byte[16];

            BrotliStatus status = decompressor.Decompress([], output, out int consumed, out int written);

            Assert.That(status, Is.EqualTo(BrotliStatus.NeedsMoreInput));
            Assert.That(consumed, Is.Zero);
            Assert.That(written, Is.Zero);
            Assert.That(decompressor.IsFinished, Is.False);
        }

        [Test]
        public void WhenTheOutputIsOneByteShort_FinishesOnlyOnceTheLastByteIsWritten()
        {
            byte[] payload = Payload("text");
            byte[] compressed = HostStream("text", 11, 22, ModeGeneric, 0, 0);
            BrotliDecompressor decompressor = new();
            byte[] output = new byte[payload.Length];

            BrotliStatus first = decompressor.Decompress(compressed, output.AsSpan(0, payload.Length - 1),
                out int consumed, out int written);

            Assert.That(first, Is.EqualTo(BrotliStatus.NeedsMoreOutput));
            Assert.That(written, Is.EqualTo(payload.Length - 1));
            Assert.That(decompressor.IsFinished, Is.False);

            BrotliStatus second = decompressor.Decompress(compressed.AsSpan(consumed), output.AsSpan(written),
                out int consumedAfter, out int writtenAfter);

            Assert.That(second, Is.EqualTo(BrotliStatus.Success));
            Assert.That(writtenAfter, Is.EqualTo(1));
            Assert.That(consumed + consumedAfter, Is.EqualTo(compressed.Length));
            Assert.That(output, Is.EqualTo(payload));
            Assert.That(decompressor.IsFinished, Is.True);
            Assert.That(decompressor.TotalOut, Is.EqualTo(payload.Length));
        }

        [Test]
        public void WhenTheDataIsInvalid_FailsOnEveryLaterCall()
        {
            // 0x11: WBITS of the large-window extension, which .NET never
            // enables and the library rejects.
            BrotliDecompressor decompressor = new();
            byte[] output = new byte[16];

            BrotliStatus first = decompressor.Decompress([0x11, 0x00], output, out _, out _);
            BrotliStatus second = decompressor.Decompress(HostStream("short", 5, 22, ModeGeneric, 0, 0), output,
                out int consumed, out int written);

            Assert.That(first, Is.EqualTo(BrotliStatus.Error));
            Assert.That(second, Is.EqualTo(BrotliStatus.Error));
            Assert.That(consumed, Is.Zero);
            Assert.That(written, Is.Zero);
        }

        [TestCaseSource(nameof(BaseStreams))]
        public void WhenTheStreamIsCutShort_DecodesWhatTheNativeDecoderDecodes(string baseName)
        {
            byte[] compressed = BaseStream(baseName);
            int step = Math.Max(1, compressed.Length / 400);
            byte[] expectedBuffer = new byte[OutputLimit];
            byte[] actualBuffer = new byte[OutputLimit];

            for (int length = 0; length < compressed.Length; length += step)
            {
                byte[] cut = compressed[..length];

                (OperationStatus expected, byte[] expectedOutput) = NativeDecompress(cut, expectedBuffer);
                Decoded actual = DecompressAtOnce(cut, actualBuffer);

                Assert.That(actual.Status, Is.EqualTo(expected), $"cut at {length}");
                Assert.That(actual.Output, Is.EqualTo(expectedOutput), $"cut at {length}");
                Assert.That(actual.End, Is.EqualTo(length), $"cut at {length}");
            }
        }

        [TestCaseSource(nameof(BaseStreams))]
        public void WhenBytesAreDamaged_AgreesWithTheNativeDecoder(string baseName)
        {
            byte[] compressed = BaseStream(baseName);
            Random random = new(baseName.Length * 7919);
            byte[] expectedBuffer = new byte[OutputLimit];
            byte[] actualBuffer = new byte[OutputLimit];

            for (int round = 0; round < 600; round++)
            {
                byte[] damaged = Damage(compressed, random, out string change);

                (OperationStatus expected, byte[] expectedOutput) = NativeDecompress(damaged, expectedBuffer);
                Decoded actual = DecompressAtOnce(damaged, actualBuffer);
                bool expectedOneShot = BrotliDecoder.TryDecompress(damaged, expectedBuffer, out _);
                bool actualOneShot = new BrotliDecompressor().Decompress(damaged, actualBuffer, out _, out _)
                    == BrotliStatus.Success;

                Assert.That(actual.Status, Is.EqualTo(expected), $"round {round}: {change}");
                if (expected is OperationStatus.Done or OperationStatus.NeedMoreData)
                {
                    Assert.That(actual.Output, Is.EqualTo(expectedOutput), $"round {round}: {change}");
                }

                Assert.That(actualOneShot, Is.EqualTo(expectedOneShot), $"round {round}: {change}");
            }
        }

        [Test]
        public void WhenACommandInsertsPastItsMetaBlock_FailsEvenIfTheInputEndsInItsLiterals()
        {
            // The library takes a command's inserts off the meta-block before
            // it reads the literals, and refuses to write or to ask for input
            // with a meta-block below zero: cut before the last literal or
            // whole, the stream is invalid.
            byte[] stream = InsertPastMetaBlockStream();
            byte[] buffer = new byte[OutputLimit];

            foreach (int length in new[] { stream.Length - 1, stream.Length })
            {
                (OperationStatus expected, _) = NativeDecompress(stream[..length], buffer);
                Decoded actual = DecompressAtOnce(stream[..length], buffer);

                Assert.That(expected, Is.EqualTo(OperationStatus.InvalidData), $"the host's decoder, {length} bytes");
                Assert.That(actual.Status, Is.EqualTo(expected), $"{length} bytes");
                Assert.That(actual.Output, Is.Empty, $"{length} bytes");
            }
        }

        /// <summary>
        /// A stream written bit by bit: a meta-block of one byte, one block
        /// type and one prefix code of each kind, a literal code of one bit
        /// per literal ('A' and 'B'), and a command that inserts two literals
        /// with the last distance. The header takes 79 bits, so ten bytes
        /// hold the first literal and the eleventh the second.
        /// </summary>
        private static byte[] InsertPastMetaBlockStream()
        {
            BitWriter writer = new();
            writer.Write(1, 0);         // WBITS 16
            writer.Write(1, 0);         // ISLAST
            writer.Write(2, 0);         // four nibbles of MLEN - 1
            writer.Write(16, 0);        // MLEN 1
            writer.Write(1, 0);         // compressed
            writer.Write(3, 0);         // one block type for each category
            writer.Write(6, 15 << 2);   // NPOSTFIX 0, NDIRECT 15: 79 distance symbols
            writer.Write(2, 0);         // context mode LSB6
            writer.Write(2, 0);         // one literal tree, one distance tree
            writer.Write(2, 1);         // literal code: simple
            writer.Write(2, 1);         // two symbols
            writer.Write(8, 'A');
            writer.Write(8, 'B');
            writer.Write(2, 1);         // command code: simple
            writer.Write(2, 0);         // one symbol
            writer.Write(10, 16);       // insert code 2 (two literals), copy code 0, last distance
            writer.Write(2, 1);         // distance code: simple
            writer.Write(2, 0);         // one symbol
            writer.Write(7, 0);
            writer.Write(1, 0);         // the first literal, 'A'
            writer.Write(1, 1);         // the second, 'B', in the eleventh byte
            return writer.ToArray();
        }

        private static byte[] Damage(byte[] data, Random random, out string change)
        {
            int at = random.Next(data.Length);
            byte[] damaged = (byte[])data.Clone();
            switch (random.Next(5))
            {
                case 0:
                {
                    int bit = random.Next(8);
                    damaged[at] ^= (byte)(1 << bit);
                    change = $"bit {bit} of byte {at} flipped";
                    return damaged;
                }

                case 1:
                {
                    byte value = (byte)random.Next(256);
                    damaged[at] = value;
                    change = $"byte {at} set to {value}";
                    return damaged;
                }

                case 2:
                    change = $"byte {at} removed";
                    return [.. data.AsSpan(0, at), .. data.AsSpan(at + 1)];

                case 3:
                {
                    // Damaged, then cut: the decoder may meet the damage or
                    // the end of the input first, and must stop as the
                    // library does.
                    int bit = random.Next(8);
                    int end = random.Next(at + 1, data.Length + 1);
                    damaged[at] ^= (byte)(1 << bit);
                    change = $"bit {bit} of byte {at} flipped, cut at {end}";
                    return damaged[..end];
                }

                default:
                {
                    byte value = (byte)random.Next(256);
                    change = $"byte {value} inserted at {at}";
                    return [.. data.AsSpan(0, at), value, .. data.AsSpan(at)];
                }
            }
        }
    }

    private sealed record Decoded(byte[] Output, OperationStatus Status, int End);

    /// <summary>
    /// <c>BrotliDecoder.Decompress</c>, line for line, with the decompressor
    /// in place of the native calls and the library's contract asserted at
    /// every call.
    /// </summary>
    private static OperationStatus BclDecompress(BrotliDecompressor decompressor, ReadOnlySpan<byte> source,
        Span<byte> destination, out int bytesConsumed, out int bytesWritten)
    {
        bytesConsumed = 0;
        bytesWritten = 0;
        if (decompressor.IsFinished)
        {
            return OperationStatus.Done;
        }

        for (int calls = 0; destination.Length > 0 && calls < MaxCalls; calls++)
        {
            BrotliStatus status = decompressor.Decompress(source, destination, out int consumed, out int written);
            if (status == BrotliStatus.Error)
            {
                return OperationStatus.InvalidData;
            }

            Assert.That(consumed, Is.InRange(0, source.Length));
            Assert.That(written, Is.InRange(0, destination.Length));
            if (status == BrotliStatus.NeedsMoreInput)
            {
                // The library's rule, without which BrotliDecoder calls again
                // with the same input.
                Assert.That(consumed, Is.EqualTo(source.Length), "asked for input with input left");
            }

            if (status == BrotliStatus.NeedsMoreOutput)
            {
                Assert.That(written, Is.EqualTo(destination.Length), "asked for room with room left");
            }

            bytesConsumed += consumed;
            bytesWritten += written;
            switch (status)
            {
                case BrotliStatus.Success:
                    return OperationStatus.Done;
                case BrotliStatus.NeedsMoreOutput:
                    return OperationStatus.DestinationTooSmall;
                default:
                    source = source.Slice(consumed);
                    destination = destination.Slice(written);
                    if (source.Length == 0)
                    {
                        return OperationStatus.NeedMoreData;
                    }

                    break;
            }
        }

        return OperationStatus.DestinationTooSmall;
    }

    /// <summary>
    /// Decodes <paramref name="data"/> the way <c>BrotliStream.Read</c> does,
    /// with reads of the underlying stream that return at most
    /// <paramref name="inputChunk"/> bytes and a destination of
    /// <paramref name="outputChunk"/> bytes.
    /// </summary>
    private static Decoded DecompressInChunks(byte[] data, int inputChunk, int outputChunk)
    {
        BrotliDecompressor decompressor = new();
        List<byte> output = [];
        byte[] buffer = new byte[Math.Min(outputChunk, 1 << 20)];
        int position = 0;
        int end = 0;
        for (int reads = 0; reads < MaxCalls; reads++)
        {
            OperationStatus status = BclDecompress(decompressor, data.AsSpan(position, end - position), buffer,
                out int consumed, out int written);
            position += consumed;
            output.AddRange(buffer.AsSpan(0, written));
            if (status is OperationStatus.InvalidData or OperationStatus.Done)
            {
                return new Decoded([.. output], status, position);
            }

            if (written != 0)
            {
                continue;
            }

            // BrotliStream asserts this before it reads more input.
            Assert.That(status, Is.EqualTo(OperationStatus.NeedMoreData));
            if (end == data.Length)
            {
                return new Decoded([.. output], status, position);
            }

            end += Math.Min(inputChunk, data.Length - end);
        }

        Assert.Fail($"no end after {MaxCalls} reads");
        return new Decoded([], OperationStatus.InvalidData, 0);
    }

    private static Decoded DecompressAtOnce(byte[] data, byte[] destination)
    {
        OperationStatus status = BclDecompress(new BrotliDecompressor(), data, destination, out int consumed,
            out int written);
        return new Decoded(destination[..written], status, consumed);
    }

    private static (OperationStatus Status, byte[] Output) NativeDecompress(byte[] data, byte[] destination)
    {
        using BrotliDecoder decoder = new();
        OperationStatus status = decoder.Decompress(data, destination, out _, out int written);
        return (status, destination[..written]);
    }

    private static byte[] BaseStream(string name)
    {
        return name switch
        {
            "text-font" => HostStream("text", 11, 22, ModeFont, 0, 0),
            "prose-q5" => HostStream("prose", 5, 18, ModeText, 0, 0),
            "utf8-q9" => HostStream("utf8", 9, 20, ModeGeneric, 2, 4),
            "random-q1" => HostStream("random", 1, 16, ModeGeneric, 0, 0),
            "flushed" => FlushedStream(),
            _ => throw new ArgumentException($"no base stream named {name}", nameof(name)),
        };
    }

    private static byte[] HostStream(string payloadName, int quality, int window, int mode, int postfix, int direct)
    {
        string key = $"{payloadName}/{quality}/{window}/{mode}/{postfix}/{direct}";
        lock (s_streams)
        {
            if (!s_streams.TryGetValue(key, out byte[]? stream))
            {
                byte[] payload = Payload(payloadName);
                stream = NativeEncoder.Encode([quality, window, mode, postfix, direct],
                    [(payload, NativeEncoder.OperationFinish)]);
                AssertHostDecodes(stream, payload);
                s_streams[key] = stream;
            }

            return stream;
        }
    }

    /// <summary>
    /// Three parts, each flushed, with a metadata block between the first
    /// two: an empty meta-block marks each flush, and the metadata is skipped.
    /// </summary>
    private static byte[] FlushedStream()
    {
        lock (s_streams)
        {
            if (!s_streams.TryGetValue("flushed", out byte[]? stream))
            {
                byte[] first = Payload("text");
                byte[] second = Payload("random").AsSpan(0, 3000).ToArray();
                byte[] third = Payload("prose");
                stream = NativeEncoder.Encode([9, 18, ModeGeneric, 0, 0],
                [
                    (first, NativeEncoder.OperationFlush),
                    ("metadata the decoder skips"u8.ToArray(), NativeEncoder.OperationEmitMetadata),
                    (second, NativeEncoder.OperationFlush),
                    (third, NativeEncoder.OperationFinish),
                ]);
                AssertHostDecodes(stream, [.. first, .. second, .. third]);
                s_streams["flushed"] = stream;
            }

            return stream;
        }
    }

    private static void AssertHostDecodes(byte[] stream, byte[] payload)
    {
        byte[] check = new byte[payload.Length + 1];
        Assert.That(BrotliDecoder.TryDecompress(stream, check, out int length), Is.True, "the host's own stream");
        Assert.That(check[..length], Is.EqualTo(payload), "the host's own stream");
    }

    private static byte[] Payload(string name)
    {
        switch (name)
        {
            case "empty":
                return [];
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

            case "prose":
            {
                // Common words, capitalized and punctuated at random: the
                // encoder codes many as static dictionary words through their
                // transforms.
                string[] words =
                [
                    "the", "of", "and", "information", "people", "between", "government", "university",
                    "development", "experience", "available", "community", "international", "together",
                    "something", "important", "however", "particular", "according", "relationship",
                ];
                string[] marks = [" ", " ", " ", ", ", ". ", "; ", " (", ") ", "\n", "\" "];
                Random random = new(7);
                StringBuilder text = new();
                for (int i = 0; i < 6000; i++)
                {
                    string word = words[random.Next(words.Length)];
                    word = random.Next(6) switch
                    {
                        0 => $"{char.ToUpperInvariant(word[0])}{word[1..]}",
                        1 => word.ToUpperInvariant(),
                        _ => word,
                    };
                    text.Append(word).Append(marks[random.Next(marks.Length)]);
                }

                return Encoding.ASCII.GetBytes(text.ToString());
            }

            case "utf8":
            {
                string[] phrases =
                [
                    "Grüße aus Köln, ", "日本語のテキストです。", "Привет, мир! ", "مرحبا بالعالم ",
                    "Ελληνικά γράμματα ", "한국어 문장 ", "emoji 🎵🎶 ", "naïve café ",
                ];
                Random random = new(11);
                StringBuilder text = new();
                for (int i = 0; i < 3000; i++)
                {
                    text.Append(phrases[random.Next(phrases.Length)]);
                }

                return Encoding.UTF8.GetBytes(text.ToString());
            }

            case "random":
            {
                byte[] random = new byte[70000];
                new Random(1234).NextBytes(random);
                return random;
            }

            case "far-matches":
            {
                // A random block repeated 250000 bytes later: a match only a
                // window of 2^18 or more reaches, across meta-blocks.
                byte[] block = new byte[50000];
                byte[] gap = new byte[200000];
                Random random = new(99);
                random.NextBytes(block);
                random.NextBytes(gap);
                return [.. block, .. gap, .. block];
            }

            case "font-like":
            {
                // Big-endian 16-bit coordinates with small deltas, as in the
                // glyph tables of a font.
                Random random = new(5);
                byte[] data = new byte[40000];
                int value = 0;
                for (int i = 0; i < data.Length; i += 2)
                {
                    value += random.Next(-40, 41);
                    data[i] = (byte)(value >> 8);
                    data[i + 1] = (byte)value;
                }

                return data;
            }

            default:
                throw new ArgumentException($"no payload named {name}", nameof(name));
        }
    }

    /// <summary>
    /// Writes bits the way a Brotli stream packs them, lowest bit of each
    /// byte first.
    /// </summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _bitCount;

        internal void Write(int count, int value)
        {
            for (int i = 0; i < count; i++)
            {
                if (_bitCount % 8 == 0)
                {
                    _bytes.Add(0);
                }

                _bytes[^1] |= (byte)(((value >> i) & 1) << (_bitCount % 8));
                _bitCount++;
            }
        }

        internal byte[] ToArray()
        {
            return [.. _bytes];
        }
    }

    /// <summary>
    /// The host's Brotli encoder, called directly: <c>BrotliEncoder</c> sets
    /// only the quality and the window.
    /// </summary>
    private static unsafe partial class NativeEncoder
    {
        internal const int OperationFlush = 1;
        internal const int OperationFinish = 2;
        internal const int OperationEmitMetadata = 3;

        // The BrotliEncoderParameter of each setting, in the settings' order:
        // QUALITY (1), LGWIN (2), MODE (0), NPOSTFIX (7) and NDIRECT (8).
        private static readonly int[] s_parameters = [1, 2, 0, 7, 8];

        private const string Library = "System.IO.Compression.Native";

        /// <param name="settings">Quality, window bits, mode, NPOSTFIX,
        /// NDIRECT.</param>
        /// <param name="parts">Each part's bytes and the operation they go
        /// with.</param>
        internal static byte[] Encode(int[] settings, (byte[] Data, int Operation)[] parts)
        {
            nint state = BrotliEncoderCreateInstance(0, 0, 0);
            Assert.That(state, Is.Not.EqualTo((nint)0));
            try
            {
                for (int i = 0; i < settings.Length; i++)
                {
                    Assert.That(BrotliEncoderSetParameter(state, s_parameters[i], (uint)settings[i]), Is.Not.Zero);
                }

                MemoryStream result = new();
                byte[] chunk = new byte[65536];
                foreach ((byte[] data, int operation) in parts)
                {
                    fixed (byte* input = data)
                    fixed (byte* output = chunk)
                    {
                        nuint availableIn = (nuint)data.Length;
                        byte* nextIn = input;
                        bool done = false;
                        for (int calls = 0; !done && calls < MaxCalls; calls++)
                        {
                            nuint availableOut = (nuint)chunk.Length;
                            byte* nextOut = output;
                            int succeeded = BrotliEncoderCompressStream(state, operation, &availableIn, &nextIn,
                                &availableOut, &nextOut, null);
                            Assert.That(succeeded, Is.Not.Zero);
                            result.Write(chunk, 0, chunk.Length - (int)availableOut);
                            done = availableIn == 0 && BrotliEncoderHasMoreOutput(state) == 0;
                        }
                    }
                }

                return result.ToArray();
            }
            finally
            {
                BrotliEncoderDestroyInstance(state);
            }
        }

        [LibraryImport(Library)]
        private static partial nint BrotliEncoderCreateInstance(nint allocFunc, nint freeFunc, nint opaque);

        [LibraryImport(Library)]
        private static partial int BrotliEncoderSetParameter(nint state, int parameter, uint value);

        [LibraryImport(Library)]
        private static partial int BrotliEncoderCompressStream(nint state, int operation, nuint* availableIn,
            byte** nextIn, nuint* availableOut, byte** nextOut, nuint* totalOut);

        [LibraryImport(Library)]
        private static partial int BrotliEncoderHasMoreOutput(nint state);

        [LibraryImport(Library)]
        private static partial void BrotliEncoderDestroyInstance(nint state);
    }
}
