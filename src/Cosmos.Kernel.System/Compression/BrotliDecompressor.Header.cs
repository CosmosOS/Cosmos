// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Ported from the brotli decoder (c/dec in google/brotli), MIT license: see
// src/Cosmos.Kernel.System/ThirdParty/Brotli/LICENSE.

using System;

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// The stream header and the meta-block headers: window size, lengths, block
/// types, context modes and maps, and the prefix codes (RFC 7932, sections 3,
/// 6, 7 and 9).
/// </summary>
internal sealed partial class BrotliDecompressor
{
    private const int WindowGap = 16;
    private const int MinRingSize = 1024;
    private const int BlockSizeCap = 1 << 24;
    private const int NumLiteralSymbols = 256;
    private const int NumCommandSymbols = 704;
    private const int NumBlockLengthSymbols = 26;
    private const int MaxBlockTypeSymbols = 258;
    private const int MaxContextMapSymbols = 272;
    private const int MaxBlockTypes = 256;
    private const int LiteralContextBits = 6;
    private const int DistanceContextBits = 2;
    private const int MaxDistanceBits = 24;
    private const int NumDistanceShortCodes = 16;
    private const int MaxDirectDistanceCodes = 120;
    private const int MaxDistanceSymbols = NumDistanceShortCodes + MaxDirectDistanceCodes + (MaxDistanceBits << 4);
    private const int InitialRepeatedCodeLength = 8;
    private const int RepeatPreviousCodeLength = 16;
    // The code space of a complete code, in units of the longest code: the
    // library counts it unsigned, so a space that goes below zero wraps and
    // fails the final check.
    private const uint CodeLengthSpace = 32;
    private const uint SymbolSpace = 32768;

    // The order the code lengths of the code length code come in, and the
    // fixed code they are read with (RFC 7932, section 3.5).
    private static readonly byte[] s_codeLengthCodeOrder = [1, 2, 3, 4, 0, 5, 17, 6, 16, 7, 8, 9, 10, 11, 12, 13, 14, 15];
    private static readonly byte[] s_codeLengthPrefixLength = [2, 2, 2, 3, 2, 2, 2, 4, 2, 2, 2, 3, 2, 2, 2, 4];
    private static readonly byte[] s_codeLengthPrefixValue = [0, 4, 3, 2, 0, 4, 3, 1, 0, 4, 3, 2, 0, 4, 3, 5];

    // The block length codes (RFC 7932, section 6): first length, extra bits.
    private static readonly int[] s_blockLengthOffset =
    [
        1, 5, 9, 13, 17, 25, 33, 41, 49, 65, 81, 97, 113, 145, 177, 209, 241, 305, 369, 497, 753, 1265, 2289, 4337,
        8433, 16625,
    ];

    private static readonly byte[] s_blockLengthBits = [2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 7, 8, 9, 10, 11, 12, 13, 24];

    private readonly int[] _table = new int[NumCommandSymbols + BrotliHuffman.TableSlack];
    private readonly int[] _codeLengthTable = new int[1 << BrotliHuffman.MaxCodeLengthCodeLength];
    private readonly int[] _contextMapTable = new int[MaxContextMapSymbols + BrotliHuffman.TableSlack];
    private readonly byte[] _symbolLengths = new byte[NumCommandSymbols];
    private readonly int[] _sortedSymbols = new int[NumCommandSymbols];

    private readonly int[][] _blockTypeTrees =
    [
        new int[MaxBlockTypeSymbols + BrotliHuffman.TableSlack],
        new int[MaxBlockTypeSymbols + BrotliHuffman.TableSlack],
        new int[MaxBlockTypeSymbols + BrotliHuffman.TableSlack],
    ];

    private readonly int[][] _blockLengthTrees =
    [
        new int[NumBlockLengthSymbols + BrotliHuffman.TableSlack],
        new int[NumBlockLengthSymbols + BrotliHuffman.TableSlack],
        new int[NumBlockLengthSymbols + BrotliHuffman.TableSlack],
    ];

    private readonly TreeGroup _literalTrees = new();
    private readonly TreeGroup _commandTrees = new();
    private readonly TreeGroup _distanceTrees = new();

    private readonly byte[] _contextModes = new byte[MaxBlockTypes];
    private byte[] _contextMap = [];
    private byte[] _distanceContextMap = [];
    private readonly int[] _distanceExtraBits = new int[MaxDistanceSymbols];
    private readonly int[] _distanceOffset = new int[MaxDistanceSymbols];

    private int _windowBits;
    private int _maxBackwardDistance;

    private bool _isLast;
    private int _metaRemaining;

    /// <summary>Which of the three block categories, or which tree group,
    /// the header reads next.</summary>
    private int _headerIndex;

    private int _distancePostfixBits;
    private int _directDistanceCodes;

    /// <summary>Per category (literals, commands, distances), the number of
    /// block types.</summary>
    private readonly int[] _blockTypes = new int[3];

    /// <summary>Per category, how many symbols the current block has
    /// left.</summary>
    private readonly int[] _blockLength = new int[3];

    /// <summary>Per category, the block type before the current one, then the
    /// current one.</summary>
    private readonly int[] _blockTypeRing = new int[6];

    private BrotliStatus? ReadStreamHeader(ref BrotliBitReader reader)
    {
        BrotliBitReader.Mark mark = reader.Save();
        int windowBits = ReadWindowBits(ref reader);
        if (Check(ref reader, mark, windowBits != 0) is BrotliStatus stop)
        {
            return stop;
        }

        _windowBits = windowBits;
        _maxBackwardDistance = (1 << windowBits) - WindowGap;
        _stage = Stage.MetaBlockHeader;
        return null;
    }

    /// <summary>
    /// Reads WBITS, 10 to 24, or returns 0 for the large-window marker, which
    /// .NET never enables.
    /// </summary>
    private static int ReadWindowBits(ref BrotliBitReader reader)
    {
        if (reader.Read(1) == 0)
        {
            return 16;
        }

        int bits = (int)reader.Read(3);
        if (bits != 0)
        {
            return 17 + bits;
        }

        bits = (int)reader.Read(3);
        if (bits == 1)
        {
            return 0;
        }

        return bits != 0 ? 8 + bits : 17;
    }

    private BrotliStatus? ReadMetaBlockHeader(ref BrotliBitReader reader)
    {
        // As in the library, an invalid field fails at once, before the
        // fields after it are read.
        BrotliBitReader.Mark mark = reader.Save();
        bool isLast = reader.Read(1) == 1;
        bool isEmpty = isLast && reader.Read(1) == 1;
        bool isMetadata = false;
        bool isUncompressed = false;
        int length = 0;
        if (!isEmpty)
        {
            int nibbles = (int)reader.Read(2) + 4;
            if (nibbles == 7)
            {
                isMetadata = true;
                if (reader.Read(1) != 0)
                {
                    return Check(ref reader, mark, false);
                }

                int bytes = (int)reader.Read(2);
                for (int i = 0; i < bytes; i++)
                {
                    int value = (int)reader.Read(8);
                    if (i + 1 == bytes && bytes > 1 && value == 0)
                    {
                        return Check(ref reader, mark, false);
                    }

                    length |= value << (8 * i);
                }

                if (bytes > 0)
                {
                    length++;
                }
            }
            else
            {
                for (int i = 0; i < nibbles; i++)
                {
                    int value = (int)reader.Read(4);
                    if (i + 1 == nibbles && nibbles > 4 && value == 0)
                    {
                        return Check(ref reader, mark, false);
                    }

                    length |= value << (4 * i);
                }

                length++;
                isUncompressed = !isLast && reader.Read(1) == 1;
            }
        }

        bool padded = !(isMetadata || isUncompressed) || reader.AlignToByte();
        if (Check(ref reader, mark, padded) is BrotliStatus stop)
        {
            return stop;
        }

        BeginMetaBlock();
        _isLast = isLast;
        _metaRemaining = length;
        if (isEmpty)
        {
            _stage = Stage.MetaBlockEnd;
        }
        else if (isMetadata)
        {
            _stage = Stage.Metadata;
        }
        else
        {
            GrowRing();
            _headerIndex = 0;
            _stage = isUncompressed ? Stage.Uncompressed : Stage.BlockTypes;
        }

        return null;
    }

    /// <summary>
    /// Resets what a meta-block header sets, as the library's
    /// <c>BrotliDecoderStateMetablockBegin</c> does. The last distances
    /// carry over from one meta-block to the next.
    /// </summary>
    private void BeginMetaBlock()
    {
        for (int category = 0; category < 3; category++)
        {
            _blockTypes[category] = 1;
            _blockLength[category] = BlockSizeCap;
            _blockTypeRing[2 * category] = 1;
            _blockTypeRing[(2 * category) + 1] = 0;
        }
    }

    /// <summary>
    /// Grows the window buffer to hold all the output so far and the
    /// meta-block that starts, up to the window size, as the library's
    /// <c>BrotliCalculateRingBufferSize</c> does. Until the buffer reaches the
    /// window size no byte is overwritten, so a copy keeps its place.
    /// </summary>
    private void GrowRing()
    {
        int windowSize = 1 << _windowBits;
        if (_ring.Length == windowSize)
        {
            return;
        }

        long needed = Math.Max(_ring.Length != 0 ? _ring.Length : MinRingSize, _pos + _metaRemaining);
        int size = windowSize;
        while (size >> 1 >= needed)
        {
            size >>= 1;
        }

        if (size <= _ring.Length)
        {
            return;
        }

        byte[] ring = new byte[size];
        _ring.AsSpan(0, (int)_pos).CopyTo(ring);
        _ring = ring;
        _ringMask = size - 1;
    }

    private BrotliStatus? ReadBlockTypes(ref BrotliBitReader reader)
    {
        int category = _headerIndex;
        BrotliBitReader.Mark mark = reader.Save();
        int types = ReadVarLenUint8(ref reader) + 1;
        int length = BlockSizeCap;
        bool valid = true;
        if (types >= 2)
        {
            valid = ReadPrefixCode(ref reader, types + 2, _blockTypeTrees[category]) > 0
                && ReadPrefixCode(ref reader, NumBlockLengthSymbols, _blockLengthTrees[category]) > 0;
            if (valid)
            {
                length = ReadBlockLength(ref reader, _blockLengthTrees[category]);
            }
        }

        if (Check(ref reader, mark, valid) is BrotliStatus stop)
        {
            return stop;
        }

        _blockTypes[category] = types;
        _blockLength[category] = length;
        _headerIndex++;
        if (_headerIndex == 3)
        {
            _stage = Stage.ContextModes;
        }

        return null;
    }

    /// <summary>
    /// Reads the distance parameters, then the context mode of each literal
    /// block type.
    /// </summary>
    private BrotliStatus? ReadContextModes(ref BrotliBitReader reader)
    {
        BrotliBitReader.Mark mark = reader.Save();
        int bits = (int)reader.Read(6);
        for (int i = 0; i < _blockTypes[0]; i++)
        {
            _contextModes[i] = (byte)reader.Read(2);
        }

        if (Check(ref reader, mark, true) is BrotliStatus stop)
        {
            return stop;
        }

        _distancePostfixBits = bits & 3;
        _directDistanceCodes = (bits >> 2) << _distancePostfixBits;
        _stage = Stage.LiteralContextMap;
        return null;
    }

    private BrotliStatus? ReadLiteralContextMap(ref BrotliBitReader reader)
    {
        BrotliBitReader.Mark mark = reader.Save();
        bool valid = ReadContextMap(ref reader, _blockTypes[0] << LiteralContextBits, ref _contextMap, out int trees);
        if (Check(ref reader, mark, valid) is BrotliStatus stop)
        {
            return stop;
        }

        _literalTrees.Reset(NumLiteralSymbols, trees);
        _stage = Stage.DistanceContextMap;
        return null;
    }

    private BrotliStatus? ReadDistanceContextMap(ref BrotliBitReader reader)
    {
        BrotliBitReader.Mark mark = reader.Save();
        bool valid = ReadContextMap(ref reader, _blockTypes[2] << DistanceContextBits, ref _distanceContextMap,
            out int trees);
        if (Check(ref reader, mark, valid) is BrotliStatus stop)
        {
            return stop;
        }

        int distanceSymbols = NumDistanceShortCodes + _directDistanceCodes
            + (MaxDistanceBits << (_distancePostfixBits + 1));
        _commandTrees.Reset(NumCommandSymbols, _blockTypes[1]);
        _distanceTrees.Reset(distanceSymbols, trees);
        _headerIndex = 0;
        _stage = Stage.Trees;
        return null;
    }

    /// <summary>
    /// Reads the next prefix code of the literal, command and distance tree
    /// groups, in that order, and starts the meta-block's data after the last.
    /// </summary>
    private BrotliStatus? ReadTree(ref BrotliBitReader reader)
    {
        TreeGroup group = _headerIndex switch
        {
            0 => _literalTrees,
            1 => _commandTrees,
            _ => _distanceTrees,
        };

        BrotliBitReader.Mark mark = reader.Save();
        int size = ReadPrefixCode(ref reader, group.AlphabetSize, _table);
        if (Check(ref reader, mark, size > 0) is BrotliStatus stop)
        {
            return stop;
        }

        group.Add(_table.AsSpan(0, size));
        if (group.IsComplete)
        {
            _headerIndex++;
        }

        if (_headerIndex == 3)
        {
            BeginData();
        }

        return null;
    }

    /// <summary>
    /// Reads a number from 0 to 255 in 1 to 11 bits (RFC 7932, section 9.2).
    /// </summary>
    private static int ReadVarLenUint8(ref BrotliBitReader reader)
    {
        if (reader.Read(1) == 0)
        {
            return 0;
        }

        int bits = (int)reader.Read(3);
        return bits == 0 ? 1 : (1 << bits) + (int)reader.Read(bits);
    }

    private static int ReadBlockLength(ref BrotliBitReader reader, ReadOnlySpan<int> table)
    {
        int code = BrotliHuffman.ReadSymbol(ref reader, table);
        return s_blockLengthOffset[code] + (int)reader.Read(s_blockLengthBits[code]);
    }

    /// <summary>
    /// Reads a context map of <paramref name="size"/> entries (RFC 7932,
    /// section 7.3), as the library's <c>DecodeContextMap</c> does.
    /// </summary>
    /// <returns><see langword="false"/> when the map is invalid.</returns>
    private bool ReadContextMap(ref BrotliBitReader reader, int size, ref byte[] map, out int trees)
    {
        trees = ReadVarLenUint8(ref reader) + 1;
        if (map.Length < size)
        {
            map = new byte[size];
        }

        Span<byte> values = map.AsSpan(0, size);
        if (trees <= 1)
        {
            values.Clear();
            return true;
        }

        uint flags = reader.Peek(5);
        int maxRunLengthPrefix = 0;
        if ((flags & 1) != 0)
        {
            maxRunLengthPrefix = (int)(flags >> 1) + 1;
            reader.Drop(5);
        }
        else
        {
            reader.Drop(1);
        }

        if (ReadPrefixCode(ref reader, trees + maxRunLengthPrefix, _contextMapTable) == 0)
        {
            return false;
        }

        int index = 0;
        while (index < size && !reader.Starved)
        {
            int code = BrotliHuffman.ReadSymbol(ref reader, _contextMapTable);
            if (code == 0)
            {
                values[index++] = 0;
            }
            else if (code > maxRunLengthPrefix)
            {
                values[index++] = (byte)(code - maxRunLengthPrefix);
            }
            else
            {
                int repeat = (1 << code) + (int)reader.Read(code);
                if (index + repeat > size)
                {
                    return false;
                }

                values.Slice(index, repeat).Clear();
                index += repeat;
            }
        }

        if (reader.Read(1) == 1)
        {
            InverseMoveToFront(values);
        }

        return true;
    }

    private static void InverseMoveToFront(Span<byte> values)
    {
        Span<byte> list = stackalloc byte[256];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = (byte)i;
        }

        for (int i = 0; i < values.Length; i++)
        {
            int index = values[i];
            byte value = list[index];
            values[i] = value;
            list.Slice(0, index).CopyTo(list.Slice(1));
            list[0] = value;
        }
    }

    /// <summary>
    /// Reads a prefix code for an alphabet of <paramref name="alphabetSize"/>
    /// symbols (RFC 7932, sections 3.4 and 3.5) and builds its table into
    /// <paramref name="table"/>, as the library's <c>ReadHuffmanCode</c>
    /// does.
    /// </summary>
    /// <returns>The size of the table, or 0 when the code is invalid.</returns>
    private int ReadPrefixCode(ref BrotliBitReader reader, int alphabetSize, Span<int> table)
    {
        int kind = (int)reader.Read(2);
        return kind == 1
            ? ReadSimplePrefixCode(ref reader, alphabetSize, table)
            : ReadComplexPrefixCode(ref reader, alphabetSize, kind, table);
    }

    private static int ReadSimplePrefixCode(ref BrotliBitReader reader, int alphabetSize, Span<int> table)
    {
        int symbolBits = BitLength(alphabetSize - 1);
        int last = (int)reader.Read(2);
        Span<int> symbols = stackalloc int[4];
        for (int i = 0; i <= last; i++)
        {
            int symbol = (int)reader.Read(symbolBits);
            if (symbol >= alphabetSize)
            {
                return 0;
            }

            symbols[i] = symbol;
        }

        for (int i = 0; i < last; i++)
        {
            for (int k = i + 1; k <= last; k++)
            {
                if (symbols[i] == symbols[k])
                {
                    return 0;
                }
            }
        }

        int shape = last == 3 ? last + (int)reader.Read(1) : last;
        return BrotliHuffman.BuildSimple(table, symbols, shape);
    }

    private int ReadComplexPrefixCode(ref BrotliBitReader reader, int alphabetSize, int skip, Span<int> table)
    {
        // The code length code: up to 18 lengths in a fixed order, until
        // their codes fill the code space.
        Span<byte> codeLengthCodeLengths = stackalloc byte[BrotliHuffman.CodeLengthCodes];
        Span<int> count = stackalloc int[BrotliHuffman.MaxCodeLength + 1];
        codeLengthCodeLengths.Clear();
        count.Clear();
        uint space = CodeLengthSpace;
        int codes = 0;
        for (int i = skip; i < BrotliHuffman.CodeLengthCodes; i++)
        {
            int index = (int)reader.Peek(4);
            int value = s_codeLengthPrefixValue[index];
            reader.Drop(s_codeLengthPrefixLength[index]);
            codeLengthCodeLengths[s_codeLengthCodeOrder[i]] = (byte)value;
            if (value != 0)
            {
                space -= CodeLengthSpace >> value;
                codes++;
                count[value]++;
                if (space - 1 >= CodeLengthSpace)
                {
                    break;
                }
            }
        }

        if (!(codes == 1 || space == 0))
        {
            return 0;
        }

        BrotliHuffman.BuildCodeLengthTable(_codeLengthTable, codeLengthCodeLengths, count);

        // The symbols' code lengths, until their codes fill the code space.
        Span<byte> lengths = _symbolLengths.AsSpan(0, alphabetSize);
        lengths.Clear();
        count.Clear();
        int symbol = 0;
        int previous = InitialRepeatedCodeLength;
        int repeat = 0;
        int repeatLength = 0;
        space = SymbolSpace;
        while (symbol < alphabetSize && space > 0 && !reader.Starved)
        {
            int entry = _codeLengthTable[(int)reader.Peek(BrotliHuffman.MaxCodeLengthCodeLength)];
            reader.Drop(entry & 0xFF);
            int codeLength = entry >> 8;
            if (codeLength < RepeatPreviousCodeLength)
            {
                repeat = 0;
                if (codeLength != 0)
                {
                    lengths[symbol] = (byte)codeLength;
                    previous = codeLength;
                    space -= SymbolSpace >> codeLength;
                    count[codeLength]++;
                }

                symbol++;
                continue;
            }

            // 16 repeats the last non-zero length 3 to 6 times, 17 repeats
            // zero 3 to 10 times; a run of the same code extends the repeat.
            int extraBits = codeLength == RepeatPreviousCodeLength ? 2 : 3;
            int delta = (int)reader.Read(extraBits);
            int newLength = codeLength == RepeatPreviousCodeLength ? previous : 0;
            if (repeatLength != newLength)
            {
                repeat = 0;
                repeatLength = newLength;
            }

            int oldRepeat = repeat;
            if (repeat > 0)
            {
                repeat = (repeat - 2) << extraBits;
            }

            repeat += delta + 3;
            int added = repeat - oldRepeat;
            if (symbol + added > alphabetSize)
            {
                return 0;
            }

            if (repeatLength != 0)
            {
                lengths.Slice(symbol, added).Fill((byte)repeatLength);
                space -= (uint)added << (BrotliHuffman.MaxCodeLength - repeatLength);
                count[repeatLength] += added;
            }

            symbol += added;
        }

        if (space != 0)
        {
            return 0;
        }

        // The symbols by code length, then by value, for the table builder.
        Span<int> next = stackalloc int[BrotliHuffman.MaxCodeLength + 1];
        int position = 0;
        for (int length = 1; length <= BrotliHuffman.MaxCodeLength; length++)
        {
            next[length] = position;
            position += count[length];
        }

        for (int i = 0; i < alphabetSize; i++)
        {
            if (lengths[i] != 0)
            {
                _sortedSymbols[next[lengths[i]]++] = i;
            }
        }

        return BrotliHuffman.BuildTable(table, _sortedSymbols, count);
    }

    /// <summary>
    /// The number of bits <paramref name="value"/> needs: 0 for 0.
    /// </summary>
    private static int BitLength(int value)
    {
        int bits = 0;
        for (; value != 0; value >>= 1)
        {
            bits++;
        }

        return bits;
    }

    /// <summary>
    /// The prefix codes of one kind of symbol in a meta-block, stored one
    /// after the other.
    /// </summary>
    private sealed class TreeGroup
    {
        private int[] _codes = [];
        private int[] _starts = [];
        private int _used;
        private int _count;
        private int _expected;

        internal int AlphabetSize { get; private set; }

        internal bool IsComplete => _count == _expected;

        internal void Reset(int alphabetSize, int trees)
        {
            AlphabetSize = alphabetSize;
            _expected = trees;
            _count = 0;
            _used = 0;
            if (_starts.Length < trees)
            {
                _starts = new int[trees];
            }
        }

        internal void Add(ReadOnlySpan<int> table)
        {
            if (_used + table.Length > _codes.Length)
            {
                Array.Resize(ref _codes, Math.Max(_used + table.Length, 2 * _codes.Length));
            }

            table.CopyTo(_codes.AsSpan(_used));
            _starts[_count++] = _used;
            _used += table.Length;
        }

        internal ReadOnlySpan<int> Tree(int index)
        {
            return _codes.AsSpan(_starts[index]);
        }
    }
}
