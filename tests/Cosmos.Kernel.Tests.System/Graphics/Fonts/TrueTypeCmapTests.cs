// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
using System.Buffers.Binary;
using Cosmos.Kernel.System.Graphics.Fonts;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Graphics.Fonts;

[TestFixture]
public sealed class TrueTypeCmapTests
{
    private static string FixturePath => Path.Combine(
        TestContext.CurrentContext.TestDirectory, "Graphics", "Fonts", "Fixtures", "DejaVuSans-Test.ttf");

    private static ushort U16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));

    private static int U32(byte[] data, int offset) =>
        checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4)));

    // Keep the format-4 record but disable the format-12 Windows encoding.
    // The unchanged font contains both; the renderer selects the last supported
    // Windows record, so this exercises both paths with identical glyphs.
    private static byte[] BmpOnly(byte[] original)
    {
        byte[] data = (byte[])original.Clone();
        for (int i = 0; i < U16(data, 4); i++)
        {
            int entry = 12 + 16 * i;
            if (!data.AsSpan(entry, 4).SequenceEqual("cmap"u8))
            {
                continue;
            }
            int cmap = U32(data, entry + 8);
            for (int j = 0; j < U16(data, cmap + 2); j++)
            {
                int record = cmap + 4 + 8 * j;
                if (U16(data, record) == 3 && U16(data, record + 2) == 10)
                {
                    data[record + 2] = 0;
                    data[record + 3] = 0;
                    return data;
                }
            }
        }
        throw new InvalidOperationException("Fixture does not contain a Windows Unicode full cmap.");
    }

    // Deliberately construct a cmap segment using a nonzero idRangeOffset
    // AND idDelta. A zero glyph in the array must remain zero.
    private static byte[] IndirectBmp(byte[] original)
    {
        byte[] data = BmpOnly(original);
        int cmap = 0, windowsRecord = 0;
        for (int i = 0; i < U16(data, 4); i++)
        {
            int entry = 12 + 16 * i;
            if (data.AsSpan(entry, 4).SequenceEqual("cmap"u8))
            {
                cmap = U32(data, entry + 8);
            }
        }
        for (int i = 0; i < U16(data, cmap + 2); i++)
        {
            int record = cmap + 4 + 8 * i;
            if (U16(data, record) == 3 && U16(data, record + 2) == 1)
            {
                windowsRecord = record;
            }
        }
        if (windowsRecord == 0)
        {
            throw new InvalidOperationException("No BMP record.");
        }
        int old = cmap + U32(data, windowsRecord + 4);
        // ASCII is the first direct segment in this deterministic fixture.
        int n = U16(data, old + 6) / 2;
        int delta = unchecked((short)U16(data, old + 14 + 4 * n + 2));
        ushort a = checked((ushort)('A' + delta - 1));
        ushort c = checked((ushort)('C' + delta - 1));

        int table = data.Length;
        Array.Resize(ref data, table + 38);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(windowsRecord + 4, 4), (uint)(table - cmap));
        // format, length, language, segCountX2, searchRange, entrySelector,
        // rangeShift, endCode[2], reservedPad, startCode[2], idDelta[2],
        // idRangeOffset[2], glyphIdArray[3].
        ushort[] words = [4, 38, 0, 4, 4, 1, 0, 'C', 0xFFFF, 0, 'A', 0xFFFF,
            1, 1, 4, 0, a, 0, c];
        for (int i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(table + i * 2, 2), words[i]);
        }
        return data;
    }

    [TestCase('A')]
    [TestCase('V')]
    [TestCase('W')]
    [TestCase('i')]
    [TestCase('\u00E9')]
    [TestCase('\u00E8')]
    [TestCase('\u00F6')]
    [TestCase('\u03A9')]
    [TestCase('\u20AC')]
    [TestCase('\u0416')]
    public void Formats4And12ProduceIdenticalGlyphs(char character)
    {
        byte[] bytes = File.ReadAllBytes(FixturePath);
        var full = new TrueTypeFont(FixturePath, 24);
        using var stream = new MemoryStream(BmpOnly(bytes));
        var bmp = new TrueTypeFont(stream, 24);

        Assert.That(full.HasGlyph(character), Is.True);
        Assert.That(bmp.HasGlyph(character), Is.True);
        var a = full.GetGlyph(character, 24);
        var b = bmp.GetGlyph(character, 24);
        Assert.That(a, Is.Not.Null);
        Assert.That(b, Is.Not.Null);
        Assert.That(a!.Width, Is.EqualTo(b!.Width));
        Assert.That(a.Height, Is.EqualTo(b.Height));
        Assert.That(a.Advance, Is.EqualTo(b.Advance));
        Assert.That(a.Coverage, Is.Not.Null);
        Assert.That(b.Coverage, Is.Not.Null);
        Assert.That(a.Coverage!.Any(value => value != 0), Is.True);
        Assert.That(a.Coverage, Is.EqualTo(b.Coverage));
    }

    [Test]
    public void Format4AppliesDeltaAndPreservesMissingGlyph()
    {
        byte[] bytes = File.ReadAllBytes(FixturePath);
        var bmp = new TrueTypeFont(BmpOnly(bytes), 24);
        var indirect = new TrueTypeFont(IndirectBmp(bytes), 24);
        foreach (char character in "AC")
        {
            Assert.That(indirect.HasGlyph(character), Is.True);
            Assert.That(indirect.GetGlyph(character, 24)!.Coverage,
                Is.EqualTo(bmp.GetGlyph(character, 24)!.Coverage));
        }

        Assert.That(indirect.HasGlyph('B'), Is.False);
    }

    [Test]
    public void BothFormatsRejectUnmappedCharacters()
    {
        byte[] bytes = File.ReadAllBytes(FixturePath);
        Assert.That(new TrueTypeFont(bytes).HasGlyph('\uFFFF'), Is.False);
        Assert.That(new TrueTypeFont(BmpOnly(bytes)).HasGlyph('\uFFFF'), Is.False);
    }

    [Test]
    public void AdvancesAndKerningAreProportional()
    {
        var font = new TrueTypeFont(FixturePath, 24);
        Assert.That(font.GetAdvance('W', 24), Is.GreaterThan(font.GetAdvance('i', 24)));
        Assert.That(font.GetAdvance(' ', 24), Is.GreaterThan(0));
        var space = font.GetGlyph(' ', 24);
        Assert.That(space, Is.Not.Null);
        Assert.That(space!.Coverage, Is.Null);
        Assert.That(font.GetKerning('A', 'V', 48), Is.LessThan(0));
        Assert.That(font.MeasureString("AV", 48), Is.EqualTo(font.GetAdvance('A', 48) +
            font.GetAdvance('V', 48) + font.GetKerning('A', 'V', 48)));
    }

    [Test]
    public void LineMetricsAndTextScaleWithSize()
    {
        var font = new TrueTypeFont(FixturePath, 24);
        Assert.That(font.MeasureString("Cosmos", 48), Is.GreaterThan(font.MeasureString("Cosmos", 24)));
        font.GetLineMetrics(24, out int ascent, out int descent, out int gap);
        Assert.That(ascent, Is.GreaterThan(0));
        Assert.That(descent, Is.LessThan(0));
        Assert.That(font.GetLineHeight(24), Is.EqualTo(ascent - descent + gap));
    }

    [Test]
    public void RasterizationProducesPartialCoverageAndCachesBySize()
    {
        var font = new TrueTypeFont(FixturePath, 24);
        var glyph = font.GetGlyph('A', 32);
        Assert.That(glyph, Is.Not.Null);
        Assert.That(glyph!.Coverage, Is.Not.Null);
        Assert.That(glyph.Coverage!.Any(value => value > 0 && value < 255), Is.True);
        Assert.That(font.GetGlyph('A', 32), Is.SameAs(glyph));
        Assert.That(font.GetGlyph('A', 48), Is.Not.SameAs(glyph));
    }
}
