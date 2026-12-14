// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Ported from the brotli decoder (c/dec in google/brotli), MIT license: see
// src/Cosmos.Kernel.System/ThirdParty/Brotli/LICENSE.

using System;
using Cosmos.Kernel.System.ThirdParty.Brotli;

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// The data of a meta-block: commands, literals, distances, copies and
/// static dictionary words (RFC 7932, sections 4, 5, 8 and 9.3), and the
/// uncompressed and metadata blocks.
/// </summary>
internal sealed partial class BrotliDecompressor
{
    private const int MaxAllowedDistance = 0x7FFFFFFC;
    private const int ImplicitDistanceCommands = 128;
    private const int NumTransforms = 121;
    private const int MinWordLength = 4;
    private const int MaxWordLength = 24;

    // The transform types the transform table uses (RFC 7932, appendix B).
    private const int OmitLast9 = 9;
    private const int UppercaseFirst = 10;
    private const int UppercaseAll = 11;
    private const int OmitFirst1 = 12;
    private const int OmitFirst9 = 20;

    // The insert and copy length codes (RFC 7932, section 5): first length
    // and extra bits of each code.
    private static readonly int[] s_insertBase =
    [
        0, 1, 2, 3, 4, 5, 6, 8, 10, 14, 18, 26, 34, 50, 66, 98, 130, 194, 322, 578, 1090, 2114, 6210, 22594,
    ];

    private static readonly byte[] s_insertBits = [0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 7, 8, 9, 10, 12, 14, 24];

    private static readonly int[] s_copyBase =
    [
        2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 18, 22, 30, 38, 54, 70, 102, 134, 198, 326, 582, 1094, 2118,
    ];

    private static readonly byte[] s_copyBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 7, 8, 9, 10, 24];

    // An insert-and-copy symbol is a cell (symbol / 64) and two 3-bit
    // offsets: these give each cell's first insert and copy length code.
    private static readonly byte[] s_cellInsert = [0, 0, 0, 0, 8, 8, 0, 16, 8, 16, 16];
    private static readonly byte[] s_cellCopy = [0, 8, 0, 8, 0, 8, 16, 0, 16, 8, 16];

    /// <summary>The last four distances, newest at
    /// <see cref="_distanceRingIndex"/> less one. They start as the format
    /// says, at 4, 11, 15 and 16.</summary>
    private readonly int[] _distanceRing = [16, 15, 11, 4];
    private int _distanceRingIndex;

    /// <summary>A transformed static dictionary word: a prefix and a suffix of
    /// up to 8 bytes each around a word of up to 24, with room for the
    /// uppercasing to touch up to 2 bytes past it.</summary>
    private readonly byte[] _word = new byte[64];
    private int _wordLength;
    private int _wordWritten;

    private int _insertRemaining;
    private int _copyLength;
    private int _copyRemaining;
    private bool _implicitDistance;
    private int _distance;
    private int _distanceContext;
    private int _distanceTree;
    private int _commandTree;
    private int _literalContextOffset;
    private int _contextLookupOffset;
    private int _distanceContextOffset;

    /// <summary>
    /// Starts the data of a compressed meta-block once its header is read.
    /// </summary>
    private void BeginData()
    {
        PrepareLiterals();
        _commandTree = 0;
        _distanceContextOffset = 0;

        // The distance code table: for each code past the short codes, its
        // extra bits and the distance it starts at (the library's
        // CalculateDistanceLut).
        int postfixCodes = 1 << _distancePostfixBits;
        int code = NumDistanceShortCodes;
        for (int i = 0; i < _directDistanceCodes; i++)
        {
            _distanceExtraBits[code] = 0;
            _distanceOffset[code] = i + 1;
            code++;
        }

        int bits = 1;
        int half = 0;
        while (code < _distanceTrees.AlphabetSize)
        {
            int start = _directDistanceCodes + ((((2 + half) << bits) - 4) << _distancePostfixBits) + 1;
            for (int i = 0; i < postfixCodes; i++)
            {
                _distanceExtraBits[code] = bits;
                _distanceOffset[code] = start + i;
                code++;
            }

            bits += half;
            half ^= 1;
        }

        _stage = Stage.Command;
    }

    /// <summary>
    /// Points the literal decoding at the current literal block type: its
    /// slice of the context map and its context mode.
    /// </summary>
    private void PrepareLiterals()
    {
        int blockType = _blockTypeRing[1];
        _literalContextOffset = blockType << LiteralContextBits;
        _contextLookupOffset = (_contextModes[blockType] & 3) << 9;
    }

    /// <summary>
    /// Reads a block switch of <paramref name="category"/> (RFC 7932,
    /// section 6): the new block type, relative to the last two, and the new
    /// block's length.
    /// </summary>
    private BrotliStatus? ReadBlockSwitch(ref BrotliBitReader reader, int category)
    {
        int types = _blockTypes[category];
        if (types < 2)
        {
            return Fail();
        }

        BrotliBitReader.Mark mark = reader.Save();
        int symbol = BrotliHuffman.ReadSymbol(ref reader, _blockTypeTrees[category]);
        int length = ReadBlockLength(ref reader, _blockLengthTrees[category]);
        if (Check(ref reader, mark, true) is BrotliStatus stop)
        {
            return stop;
        }

        int previous = _blockTypeRing[2 * category];
        int current = _blockTypeRing[(2 * category) + 1];
        int type = symbol switch
        {
            0 => previous,
            1 => current + 1,
            _ => symbol - 2,
        };

        if (type >= types)
        {
            type -= types;
        }

        _blockTypeRing[2 * category] = current;
        _blockTypeRing[(2 * category) + 1] = type;
        _blockLength[category] = length;
        return null;
    }

    /// <summary>
    /// Reads an insert-and-copy command: its insert length, its copy length,
    /// and whether it reuses the last distance.
    /// </summary>
    private BrotliStatus? ReadCommand(ref BrotliBitReader reader)
    {
        if (_blockLength[1] == 0)
        {
            if (ReadBlockSwitch(ref reader, 1) is BrotliStatus stop)
            {
                return stop;
            }

            _commandTree = _blockTypeRing[3];
        }

        BrotliBitReader.Mark mark = reader.Save();
        int symbol = BrotliHuffman.ReadSymbol(ref reader, _commandTrees.Tree(_commandTree));
        int cell = symbol >> 6;
        int insertCode = s_cellInsert[cell] + ((symbol >> 3) & 7);
        int copyCode = s_cellCopy[cell] + (symbol & 7);
        int insertLength = s_insertBase[insertCode] + (int)reader.Read(s_insertBits[insertCode]);
        int copyLength = s_copyBase[copyCode] + (int)reader.Read(s_copyBits[copyCode]);
        if (Check(ref reader, mark, true) is BrotliStatus stopped)
        {
            return stopped;
        }

        _blockLength[1]--;
        _copyLength = copyLength;
        _implicitDistance = symbol < ImplicitDistanceCommands;
        _distanceContext = s_copyBase[copyCode] > 4 ? 3 : s_copyBase[copyCode] - 2;
        _distanceTree = _distanceContextMap[_distanceContextOffset + _distanceContext];
        if (insertLength == 0)
        {
            _stage = Stage.Distance;
            return null;
        }

        // The library takes the inserts off the meta-block here. Below zero,
        // it fails at its next write or request for input, which comes
        // before anything else it could return: failing now ends the same.
        _metaRemaining -= insertLength;
        if (_metaRemaining < 0)
        {
            return Fail();
        }

        _insertRemaining = insertLength;
        _stage = Stage.Literals;
        return null;
    }

    private BrotliStatus? ReadLiterals(ref BrotliBitReader reader, Span<byte> output, ref int written)
    {
        ReadOnlySpan<byte> lookup = BrotliContextData.Lookup;
        while (_insertRemaining > 0)
        {
            if (_blockLength[0] == 0)
            {
                if (ReadBlockSwitch(ref reader, 0) is BrotliStatus stop)
                {
                    return stop;
                }

                PrepareLiterals();
            }

            if (!HasRoom(output, ref written))
            {
                return BrotliStatus.NeedsMoreOutput;
            }

            // The context comes from the last two bytes, zeros at the start.
            int last = _pos > 0 ? _ring[(int)((_pos - 1) & _ringMask)] : 0;
            int beforeLast = _pos > 1 ? _ring[(int)((_pos - 2) & _ringMask)] : 0;
            int context = lookup[_contextLookupOffset + last] | lookup[_contextLookupOffset + 256 + beforeLast];
            int tree = _contextMap[_literalContextOffset + context];

            BrotliBitReader.Mark mark = reader.Save();
            int literal = BrotliHuffman.ReadSymbol(ref reader, _literalTrees.Tree(tree));
            if (reader.Starved)
            {
                reader.Restore(mark);
                return BrotliStatus.NeedsMoreInput;
            }

            _ring[(int)(_pos & _ringMask)] = (byte)literal;
            _pos++;
            _insertRemaining--;
            _blockLength[0]--;
        }

        // A meta-block can end after the inserts: the copy part of the last
        // command is then ignored, and no distance is read.
        _stage = _metaRemaining == 0 ? Stage.MetaBlockEnd : Stage.Distance;
        return null;
    }

    /// <summary>
    /// Reads the distance of the command, or takes the last one, then sets
    /// up the copy or the dictionary word it designates.
    /// </summary>
    private BrotliStatus? ReadDistance(ref BrotliBitReader reader)
    {
        if (_implicitDistance)
        {
            // The library steps the last-distance index back here and
            // forward again when the copy pushes the distance, so the four
            // last distances are unchanged.
            _distanceContext = 1;
            _distanceRingIndex--;
            _distance = _distanceRing[_distanceRingIndex & 3];
            return SetUpCopy();
        }

        if (_blockLength[2] == 0)
        {
            if (ReadBlockSwitch(ref reader, 2) is BrotliStatus stop)
            {
                return stop;
            }

            _distanceContextOffset = _blockTypeRing[5] << DistanceContextBits;
            _distanceTree = _distanceContextMap[_distanceContextOffset + _distanceContext];
        }

        BrotliBitReader.Mark mark = reader.Save();
        int code = BrotliHuffman.ReadSymbol(ref reader, _distanceTrees.Tree(_distanceTree));
        int extra = code < NumDistanceShortCodes ? 0 : (int)reader.Read(_distanceExtraBits[code]);
        if (Check(ref reader, mark, true) is BrotliStatus stopped)
        {
            return stopped;
        }

        _blockLength[2]--;
        _distanceContext = 0;
        if (code < NumDistanceShortCodes)
        {
            TakeDistanceFromRing(code);
        }
        else
        {
            _distance = _distanceOffset[code] + (extra << _distancePostfixBits);
        }

        return SetUpCopy();
    }

    /// <summary>
    /// Turns a short distance code (RFC 7932, section 4) into a distance, as
    /// the library's <c>TakeDistanceFromRingBuffer</c> does: codes 0 to 3 are
    /// the last four distances, 4 to 9 the last one plus or minus 1 to 3,
    /// 10 to 15 the one before it plus or minus 1 to 3.
    /// </summary>
    private void TakeDistanceFromRing(int code)
    {
        if (code <= 3)
        {
            _distanceContext = 1 >> code;
            _distance = _distanceRing[(_distanceRingIndex - (code - 3)) & 3];
            _distanceRingIndex -= _distanceContext;
            return;
        }

        int indexDelta = code < 10 ? 3 : 2;
        int baseCode = code < 10 ? code - 4 : code - 10;
        int delta = ((0x605142 >> (4 * baseCode)) & 0xF) - 3;
        _distance = _distanceRing[(_distanceRingIndex + indexDelta) & 3] + delta;
        if (_distance <= 0)
        {
            // Too far for any copy or word: fails just after.
            _distance = int.MaxValue;
        }
    }

    /// <summary>
    /// Sets up the copy of the command: from the window when the distance
    /// reaches into it, otherwise a static dictionary word.
    /// </summary>
    private BrotliStatus? SetUpCopy()
    {
        int maxDistance = (int)Math.Min(_pos, _maxBackwardDistance);
        if (_distance <= maxDistance)
        {
            _distanceRing[_distanceRingIndex & 3] = _distance;
            _distanceRingIndex++;
            _metaRemaining -= _copyLength;
            if (_metaRemaining < 0)
            {
                return Fail();
            }

            _copyRemaining = _copyLength;
            _stage = Stage.Copy;
            return null;
        }

        // A distance past the window is a word of the static dictionary
        // (RFC 7932, section 8): its length is the copy length, and the
        // distance past the window picks the word and its transform.
        if (_distance > MaxAllowedDistance || _copyLength < MinWordLength || _copyLength > MaxWordLength)
        {
            return Fail();
        }

        int sizeBits = BrotliDictionaryData.SizeBitsByLength[_copyLength];
        int address = _distance - maxDistance - 1;
        int transform = address >> sizeBits;
        _distanceRingIndex += _distanceContext;
        if (sizeBits == 0 || transform >= NumTransforms)
        {
            return Fail();
        }

        int offset = BrotliDictionaryData.OffsetsByLength[_copyLength]
            + ((address & ((1 << sizeBits) - 1)) * _copyLength);
        _wordLength = TransformWord(offset, _copyLength, transform);

        // The library's own check (decode.c, ProcessCommandsInternal): a
        // transform that leaves nothing of the word is invalid when the
        // distance is 120 or less. The value is not MaxDirectDistanceCodes.
        if (transform != 0 && _wordLength == 0 && _distance <= 120)
        {
            return Fail();
        }

        _metaRemaining -= _wordLength;
        if (_metaRemaining < 0)
        {
            return Fail();
        }

        _wordWritten = 0;
        _stage = Stage.Word;
        return null;
    }

    private BrotliStatus? CopyMatch(Span<byte> output, ref int written)
    {
        while (_copyRemaining > 0)
        {
            if (!HasRoom(output, ref written))
            {
                return BrotliStatus.NeedsMoreOutput;
            }

            int count = (int)Math.Min(_copyRemaining, _ring.Length - (_pos - _delivered));
            for (int i = 0; i < count; i++)
            {
                _ring[(int)(_pos & _ringMask)] = _ring[(int)((_pos - _distance) & _ringMask)];
                _pos++;
            }

            _copyRemaining -= count;
        }

        _stage = _metaRemaining == 0 ? Stage.MetaBlockEnd : Stage.Command;
        return null;
    }

    private BrotliStatus? CopyWord(Span<byte> output, ref int written)
    {
        while (_wordWritten < _wordLength)
        {
            if (!HasRoom(output, ref written))
            {
                return BrotliStatus.NeedsMoreOutput;
            }

            _ring[(int)(_pos & _ringMask)] = _word[_wordWritten++];
            _pos++;
        }

        _stage = _metaRemaining == 0 ? Stage.MetaBlockEnd : Stage.Command;
        return null;
    }

    /// <summary>
    /// Builds the word at <paramref name="offset"/> of the static dictionary
    /// through transform <paramref name="transform"/> into
    /// <see cref="_word"/>, as the library's
    /// <c>BrotliTransformDictionaryWord</c> does.
    /// </summary>
    /// <returns>The length of the transformed word.</returns>
    private int TransformWord(int offset, int length, int transform)
    {
        ReadOnlySpan<byte> transforms = BrotliTransformData.Transforms;
        int type = transforms[(transform * 3) + 1];
        int size = AppendAffix(transforms[transform * 3], 0);

        int skip = 0;
        if (type <= OmitLast9)
        {
            length -= type;
        }
        else if (type >= OmitFirst1 && type <= OmitFirst9)
        {
            skip = type - OmitFirst1 + 1;
            length -= skip;
        }

        if (length > 0)
        {
            BrotliDictionaryData.Data.Slice(offset + skip, length).CopyTo(_word.AsSpan(size));
            size += length;
        }

        if (type == UppercaseFirst)
        {
            ToUpperCase(size - length);
        }
        else if (type == UppercaseAll)
        {
            for (int at = size - length; at < size;)
            {
                at += ToUpperCase(at);
            }
        }

        return AppendAffix(transforms[(transform * 3) + 2], size);
    }

    /// <summary>
    /// Appends prefix or suffix <paramref name="id"/> to <see cref="_word"/>
    /// at <paramref name="size"/> and returns the new size.
    /// </summary>
    private int AppendAffix(int id, int size)
    {
        ReadOnlySpan<byte> affixes = BrotliTransformData.PrefixSuffix;
        int start = BrotliTransformData.PrefixSuffixMap[id];
        int length = affixes[start];
        affixes.Slice(start + 1, length).CopyTo(_word.AsSpan(size));
        return size + length;
    }

    /// <summary>
    /// Uppercases the character at <paramref name="at"/> in
    /// <see cref="_word"/> the format's way (RFC 7932, section 8): an ASCII
    /// letter, else a bit of the second byte of a two-byte UTF-8 sequence or
    /// of the third byte of a longer one.
    /// </summary>
    /// <returns>The number of bytes the character took.</returns>
    private int ToUpperCase(int at)
    {
        if (_word[at] < 0xC0)
        {
            if (_word[at] >= 'a' && _word[at] <= 'z')
            {
                _word[at] ^= 32;
            }

            return 1;
        }

        if (_word[at] < 0xE0)
        {
            _word[at + 1] ^= 32;
            return 2;
        }

        _word[at + 2] ^= 5;
        return 3;
    }

    private BrotliStatus? CopyUncompressed(ref BrotliBitReader reader, Span<byte> output, ref int written)
    {
        while (_metaRemaining > 0)
        {
            if (!reader.HasByte)
            {
                return BrotliStatus.NeedsMoreInput;
            }

            if (!HasRoom(output, ref written))
            {
                return BrotliStatus.NeedsMoreOutput;
            }

            _ring[(int)(_pos & _ringMask)] = (byte)reader.Read(8);
            _pos++;
            _metaRemaining--;
        }

        _stage = Stage.MetaBlockEnd;
        return null;
    }

    private BrotliStatus? SkipMetadata(ref BrotliBitReader reader)
    {
        while (_metaRemaining > 0)
        {
            if (!reader.HasByte)
            {
                return BrotliStatus.NeedsMoreInput;
            }

            reader.Read(8);
            _metaRemaining--;
        }

        _stage = Stage.MetaBlockEnd;
        return null;
    }

    /// <summary>
    /// Goes on to the next meta-block, or ends the stream after the last one,
    /// whose last byte must be padded with zero bits.
    /// </summary>
    private BrotliStatus? EndMetaBlock(ref BrotliBitReader reader)
    {
        if (!_isLast)
        {
            _stage = Stage.MetaBlockHeader;
            return null;
        }

        BrotliBitReader.Mark mark = reader.Save();
        bool padded = reader.AlignToByte();
        if (Check(ref reader, mark, padded) is BrotliStatus stop)
        {
            return stop;
        }

        _stage = Stage.Done;
        return null;
    }

    private BrotliStatus? Finish(Span<byte> output, ref int written)
    {
        Flush(output, ref written);
        return _pos == _delivered ? BrotliStatus.Success : BrotliStatus.NeedsMoreOutput;
    }
}
