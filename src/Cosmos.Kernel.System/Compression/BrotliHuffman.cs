// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Ported from the brotli decoder (c/dec in google/brotli), MIT license: see
// src/Cosmos.Kernel.System/ThirdParty/Brotli/LICENSE.

using System;

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// The prefix code tables of the Brotli decoder (RFC 7932, section 3): how
/// they are built from code lengths and how a symbol is read with one.
/// </summary>
/// <remarks>
/// <para>The tables follow the Brotli library's own layout, so the building
/// code mirrors <c>huffman.c</c>. A table starts with a root of 256 entries
/// indexed by the next 8 bits of input. An entry holds a code length in its
/// low byte and a symbol above it. A root entry for a code longer than 8 bits
/// holds, instead, 8 plus the bit count of a second-level table, and that
/// table's offset from the entry.</para>
/// <para>Codes are packed starting with their most significant bit, as in
/// DEFLATE, so a table index is the code's bits reversed.</para>
/// </remarks>
internal static class BrotliHuffman
{
    /// <summary>The longest code a prefix code can have.</summary>
    internal const int MaxCodeLength = 15;

    /// <summary>The number of symbols of the code that codes code lengths.</summary>
    internal const int CodeLengthCodes = 18;

    /// <summary>The longest code of the code that codes code lengths.</summary>
    internal const int MaxCodeLengthCodeLength = 5;

    /// <summary>Entries beyond the alphabet size a table can need, in the
    /// worst case, with an 8-bit root (the library's bound).</summary>
    internal const int TableSlack = 376;

    private const int RootBits = 8;
    private const int RootMask = (1 << RootBits) - 1;
    private const int ReverseBitsLowest = 1 << (RootBits - 1);

    /// <summary>
    /// Reads one symbol with <paramref name="table"/>.
    /// </summary>
    internal static int ReadSymbol(ref BrotliBitReader reader, ReadOnlySpan<int> table)
    {
        uint bits = reader.Peek(MaxCodeLength);
        int index = (int)(bits & RootMask);
        int entry = table[index];
        int length = entry & 0xFF;
        if (length > RootBits)
        {
            int subBits = length - RootBits;
            index += (entry >> 8) + (int)((bits >> RootBits) & ((1u << subBits) - 1));
            entry = table[index];
            length = RootBits + (entry & 0xFF);
        }

        reader.Drop(length);
        return entry >> 8;
    }

    /// <summary>
    /// Builds the table of a simple prefix code (RFC 7932, section 3.4) into
    /// <paramref name="table"/>, as <c>BrotliBuildSimpleHuffmanTable</c> does.
    /// </summary>
    /// <param name="table">Where the table goes, at least 256 entries.</param>
    /// <param name="symbols">The symbols in stream order; sorted in place
    /// where the code needs it.</param>
    /// <param name="shape">The number of symbols less one (0 to 3), or 4 for
    /// four symbols with code lengths 1, 2, 3 and 3.</param>
    /// <returns>The size of the table.</returns>
    internal static int BuildSimple(Span<int> table, Span<int> symbols, int shape)
    {
        int size = 1;
        switch (shape)
        {
            case 0:
                table[0] = Entry(0, symbols[0]);
                break;

            case 1:
                table[0] = Entry(1, Math.Min(symbols[0], symbols[1]));
                table[1] = Entry(1, Math.Max(symbols[0], symbols[1]));
                size = 2;
                break;

            case 2:
                table[0] = Entry(1, symbols[0]);
                table[2] = Entry(1, symbols[0]);
                table[1] = Entry(2, Math.Min(symbols[1], symbols[2]));
                table[3] = Entry(2, Math.Max(symbols[1], symbols[2]));
                size = 4;
                break;

            case 3:
                SortFour(symbols);
                table[0] = Entry(2, symbols[0]);
                table[2] = Entry(2, symbols[1]);
                table[1] = Entry(2, symbols[2]);
                table[3] = Entry(2, symbols[3]);
                size = 4;
                break;

            default:
                table[0] = Entry(1, symbols[0]);
                table[1] = Entry(2, symbols[1]);
                table[2] = Entry(1, symbols[0]);
                table[3] = Entry(3, Math.Min(symbols[2], symbols[3]));
                table[4] = Entry(1, symbols[0]);
                table[5] = Entry(2, symbols[1]);
                table[6] = Entry(1, symbols[0]);
                table[7] = Entry(3, Math.Max(symbols[2], symbols[3]));
                size = 8;
                break;
        }

        for (; size < 1 << RootBits; size <<= 1)
        {
            table.Slice(0, size).CopyTo(table.Slice(size));
        }

        return size;
    }

    /// <summary>
    /// Builds the 32-entry table of the code that codes code lengths, as
    /// <c>BrotliBuildCodeLengthsHuffmanTable</c> does. A code with one used
    /// symbol takes no bits.
    /// </summary>
    /// <param name="table">Where the table goes, 32 entries.</param>
    /// <param name="codeLengths">The code length of each of the 18
    /// symbols.</param>
    /// <param name="count">How many symbols have each code length, 1 to
    /// 5.</param>
    internal static void BuildCodeLengthTable(Span<int> table, ReadOnlySpan<byte> codeLengths, ReadOnlySpan<int> count)
    {
        const int tableSize = 1 << MaxCodeLengthCodeLength;
        Span<int> offset = stackalloc int[MaxCodeLengthCodeLength + 1];
        Span<int> sorted = stackalloc int[CodeLengthCodes];

        int symbol = -1;
        for (int bits = 1; bits <= MaxCodeLengthCodeLength; bits++)
        {
            symbol += count[bits];
            offset[bits] = symbol;
        }

        // Symbols with no code go after all the others.
        offset[0] = CodeLengthCodes - 1;
        for (symbol = CodeLengthCodes - 1; symbol >= 0; symbol--)
        {
            sorted[offset[codeLengths[symbol]]--] = symbol;
        }

        if (offset[0] == 0)
        {
            table.Slice(0, tableSize).Fill(Entry(0, sorted[0]));
            return;
        }

        int key = 0;
        int keyStep = ReverseBitsLowest;
        int step = 2;
        symbol = 0;
        for (int bits = 1; bits <= MaxCodeLengthCodeLength; bits++)
        {
            for (int left = count[bits]; left != 0; left--)
            {
                Replicate(table.Slice(ReverseBits(key)), step, tableSize, Entry(bits, sorted[symbol++]));
                key += keyStep;
            }

            step <<= 1;
            keyStep >>= 1;
        }
    }

    /// <summary>
    /// Builds the table of a complex prefix code, as
    /// <c>BrotliBuildHuffmanTable</c> does.
    /// </summary>
    /// <param name="rootTable">Where the table goes, at least the alphabet
    /// size plus <see cref="TableSlack"/> entries.</param>
    /// <param name="sorted">The symbols that have a code, by code length,
    /// then by symbol.</param>
    /// <param name="count">How many symbols have each code length, 1 to 15;
    /// used up by the build.</param>
    /// <returns>The size of the table.</returns>
    internal static int BuildTable(Span<int> rootTable, ReadOnlySpan<int> sorted, Span<int> count)
    {
        int maxLength = MaxCodeLength;
        while (maxLength > 0 && count[maxLength] == 0)
        {
            maxLength--;
        }

        int tableBits = Math.Min(RootBits, maxLength);
        int tableSize = 1 << tableBits;
        int totalSize = 1 << RootBits;
        int symbol = 0;

        // The root, shrunk when every code is shorter than its bits, then
        // repeated to its full size.
        int key = 0;
        int keyStep = ReverseBitsLowest;
        int step = 2;
        for (int bits = 1; bits <= tableBits; bits++)
        {
            for (int left = count[bits]; left != 0; left--)
            {
                Replicate(rootTable.Slice(ReverseBits(key)), step, tableSize, Entry(bits, sorted[symbol++]));
                key += keyStep;
            }

            step <<= 1;
            keyStep >>= 1;
        }

        for (; tableSize != totalSize; tableSize <<= 1)
        {
            rootTable.Slice(0, tableSize).CopyTo(rootTable.Slice(tableSize));
        }

        // The second-level tables, each pointed to by its root entry.
        int table = 0;
        keyStep = ReverseBitsLowest >> (RootBits - 1);
        int subKey = ReverseBitsLowest << 1;
        int subKeyStep = ReverseBitsLowest;
        step = 2;
        for (int length = RootBits + 1; length <= maxLength; length++)
        {
            for (; count[length] != 0; count[length]--)
            {
                if (subKey == ReverseBitsLowest << 1)
                {
                    table += tableSize;
                    tableBits = NextTableBitSize(count, length);
                    tableSize = 1 << tableBits;
                    totalSize += tableSize;
                    subKey = ReverseBits(key);
                    key += keyStep;
                    rootTable[subKey] = Entry(tableBits + RootBits, table - subKey);
                    subKey = 0;
                }

                Replicate(rootTable.Slice(table + ReverseBits(subKey)), step, tableSize,
                    Entry(length - RootBits, sorted[symbol++]));
                subKey += subKeyStep;
            }

            step <<= 1;
            subKeyStep >>= 1;
        }

        return totalSize;
    }

    private static int Entry(int bits, int value)
    {
        return bits | (value << 8);
    }

    /// <summary>
    /// Sorts the first four values of <paramref name="values"/> in place, as
    /// the library's selection sort does.
    /// </summary>
    private static void SortFour(Span<int> values)
    {
        for (int i = 0; i < 3; i++)
        {
            for (int k = i + 1; k < 4; k++)
            {
                if (values[k] < values[i])
                {
                    (values[i], values[k]) = (values[k], values[i]);
                }
            }
        }
    }

    /// <summary>
    /// Writes <paramref name="entry"/> at every <paramref name="step"/>-th
    /// index of <paramref name="table"/> below <paramref name="end"/>, the
    /// first one included.
    /// </summary>
    private static void Replicate(Span<int> table, int step, int end, int entry)
    {
        for (end -= step; end >= 0; end -= step)
        {
            table[end] = entry;
        }
    }

    /// <summary>
    /// The bit count of the second-level table that starts with a code of
    /// <paramref name="length"/> bits: the fewest bits that hold the codes
    /// left of that length and the longer ones that share its prefix.
    /// </summary>
    private static int NextTableBitSize(ReadOnlySpan<int> count, int length)
    {
        int left = 1 << (length - RootBits);
        for (; length < MaxCodeLength; length++)
        {
            left -= count[length];
            if (left <= 0)
            {
                break;
            }

            left <<= 1;
        }

        return length - RootBits;
    }

    /// <summary>
    /// Reverses the order of the 8 low bits of <paramref name="value"/>.
    /// </summary>
    private static int ReverseBits(int value)
    {
        value = ((value & 0x55) << 1) | ((value >> 1) & 0x55);
        value = ((value & 0x33) << 2) | ((value >> 2) & 0x33);
        return ((value & 0x0F) << 4) | ((value >> 4) & 0x0F);
    }
}
