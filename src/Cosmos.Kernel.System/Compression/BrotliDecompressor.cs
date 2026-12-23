// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Ported from the brotli decoder (c/dec in google/brotli), MIT license: see
// src/Cosmos.Kernel.System/ThirdParty/Brotli/LICENSE.

using System;

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// Decodes a Brotli stream (RFC 7932) a buffer at a time, with the contract of
/// the Brotli library's <c>BrotliDecoderDecompressStream</c>. It backs the
/// decompression side of System.IO.Compression (<c>BrotliStream</c>,
/// <c>BrotliDecoder</c>) through the <c>Interop.Brotli</c> plug, in place of
/// the native library the kernel does not carry.
/// </summary>
/// <remarks>
/// <para>A call stops when all its input is consumed and the stream has not
/// ended (<see cref="BrotliStatus.NeedsMoreInput"/>), when the output is full
/// and more output is waiting (<see cref="BrotliStatus.NeedsMoreOutput"/>), at
/// the end of the stream (<see cref="BrotliStatus.Success"/>, with the bytes
/// after it left unconsumed) or on invalid data. <c>BrotliDecoder</c> calls
/// again as long as input is left after a
/// <see cref="BrotliStatus.NeedsMoreInput"/>, so that status always comes with
/// all the input consumed.</para>
/// <para>The decoder can stop at any byte of input. Each step reads every bit
/// it needs before it commits anything a later step reads: a symbol, a
/// command with its lengths, a block switch, one prefix code, one context map,
/// or one of the short headers. A step that fills a table or a map as it reads
/// fills it again, from the same bits, when it is retried. When the input ends
/// inside a step, the step is undone and its bytes are kept here, reported as
/// consumed, and read again at the start of the next call.</para>
/// <para>The checks, the order of the reads and the window buffer follow the
/// library's decoder (<c>decode.c</c>): the window buffer starts small and
/// grows with the output up to the window size the stream declares, at most
/// 16 MiB.</para>
/// </remarks>
internal sealed partial class BrotliDecompressor
{
    private Stage _stage = Stage.StreamHeader;

    /// <summary>The input kept from the last call, read before the new
    /// input; its first <see cref="_keptSkipBits"/> bits are already read.</summary>
    private byte[] _kept = [];
    private int _keptLength;
    private int _keptSkipBits;

    /// <summary>The window: the last bytes decoded, up to its size.</summary>
    private byte[] _ring = [];
    private int _ringMask;

    /// <summary>How many bytes were decoded.</summary>
    private long _pos;

    /// <summary>How many decoded bytes were written to the caller.</summary>
    private long _delivered;

    private enum Stage
    {
        StreamHeader,
        MetaBlockHeader,
        BlockTypes,
        ContextModes,
        LiteralContextMap,
        DistanceContextMap,
        Trees,
        Command,
        Literals,
        Distance,
        Copy,
        Word,
        Uncompressed,
        Metadata,
        MetaBlockEnd,
        Done,
        Failed,
    }

    /// <summary>Whether the stream ended and all its output was
    /// written.</summary>
    internal bool IsFinished => _stage == Stage.Done && _pos == _delivered;

    /// <summary>How many bytes were written to the caller since the start of
    /// the stream.</summary>
    internal long TotalOut => _delivered;

    /// <summary>
    /// Decodes from <paramref name="input"/> into <paramref name="output"/>.
    /// </summary>
    /// <param name="input">The input left: what the last call did not
    /// consume, then any new bytes.</param>
    /// <param name="output">Where the decoded bytes go.</param>
    /// <param name="consumed">How many bytes of <paramref name="input"/> were
    /// consumed.</param>
    /// <param name="written">How many bytes were written to
    /// <paramref name="output"/>.</param>
    /// <returns>Why the call stopped; <see cref="BrotliStatus.Error"/> from
    /// then on once the data was found invalid.</returns>
    internal BrotliStatus Decompress(ReadOnlySpan<byte> input, Span<byte> output, out int consumed, out int written)
    {
        consumed = 0;
        written = 0;
        if (_stage == Stage.Failed)
        {
            return BrotliStatus.Error;
        }

        BrotliBitReader reader = new(_kept.AsSpan(0, _keptLength), _keptSkipBits, input);
        BrotliStatus status = Run(ref reader, output, ref written);
        if (status == BrotliStatus.Error)
        {
            return status;
        }

        if (status == BrotliStatus.NeedsMoreInput)
        {
            // As the library does, hand out what is decoded before asking for
            // more input.
            Flush(output, ref written);
        }

        consumed = Keep(reader.Position, input, status == BrotliStatus.NeedsMoreInput);
        return status;
    }

    /// <summary>
    /// Runs the steps until one stops the call.
    /// </summary>
    private BrotliStatus Run(ref BrotliBitReader reader, Span<byte> output, ref int written)
    {
        // Each step either stops the call or moves on: it consumes input,
        // writes to the window or changes the stage.
        BrotliStatus? result = null;
        while (result is null)
        {
            result = _stage switch
            {
                Stage.StreamHeader => ReadStreamHeader(ref reader),
                Stage.MetaBlockHeader => ReadMetaBlockHeader(ref reader),
                Stage.BlockTypes => ReadBlockTypes(ref reader),
                Stage.ContextModes => ReadContextModes(ref reader),
                Stage.LiteralContextMap => ReadLiteralContextMap(ref reader),
                Stage.DistanceContextMap => ReadDistanceContextMap(ref reader),
                Stage.Trees => ReadTree(ref reader),
                Stage.Command => ReadCommand(ref reader),
                Stage.Literals => ReadLiterals(ref reader, output, ref written),
                Stage.Distance => ReadDistance(ref reader),
                Stage.Copy => CopyMatch(output, ref written),
                Stage.Word => CopyWord(output, ref written),
                Stage.Uncompressed => CopyUncompressed(ref reader, output, ref written),
                Stage.Metadata => SkipMetadata(ref reader),
                Stage.MetaBlockEnd => EndMetaBlock(ref reader),
                Stage.Done => Finish(output, ref written),
                _ => BrotliStatus.Error,
            };
        }

        return result.Value;
    }

    /// <summary>
    /// Ends a step that read from <paramref name="mark"/>: undoes it when the
    /// input ran out, fails when what it read is invalid, and otherwise
    /// returns <see langword="null"/> for the caller to commit.
    /// </summary>
    private BrotliStatus? Check(ref BrotliBitReader reader, BrotliBitReader.Mark mark, bool valid)
    {
        if (reader.Starved)
        {
            reader.Restore(mark);
            return BrotliStatus.NeedsMoreInput;
        }

        return valid ? null : Fail();
    }

    private BrotliStatus Fail()
    {
        _stage = Stage.Failed;
        return BrotliStatus.Error;
    }

    /// <summary>
    /// Writes decoded bytes to <paramref name="output"/>, as many as fit.
    /// </summary>
    private void Flush(Span<byte> output, ref int written)
    {
        int count = (int)Math.Min(_pos - _delivered, output.Length - written);
        if (count <= 0)
        {
            return;
        }

        int start = (int)(_delivered & _ringMask);
        int first = Math.Min(count, _ring.Length - start);
        _ring.AsSpan(start, first).CopyTo(output.Slice(written));
        _ring.AsSpan(0, count - first).CopyTo(output.Slice(written + first));
        _delivered += count;
        written += count;
    }

    /// <summary>
    /// Whether the window can take one more byte without dropping one the
    /// caller has not received. When it cannot, decoded bytes are written to
    /// <paramref name="output"/> first to make room.
    /// </summary>
    private bool HasRoom(Span<byte> output, ref int written)
    {
        if (_pos - _delivered < _ring.Length)
        {
            return true;
        }

        Flush(output, ref written);
        return _pos - _delivered < _ring.Length;
    }

    /// <summary>
    /// Keeps the input the next call has to read first and returns how many
    /// bytes of <paramref name="input"/> this call consumed.
    /// </summary>
    /// <param name="position">The reader's position, in bits from the start
    /// of the kept bytes.</param>
    /// <param name="input">This call's input.</param>
    /// <param name="all">Whether all the input is consumed: the bytes from
    /// the position on are kept. Otherwise only a byte the position is in the
    /// middle of is kept, and the input after it stays with the caller.</param>
    private int Keep(long position, ReadOnlySpan<byte> input, bool all)
    {
        int start = (int)(position >> 3);
        int skipBits = (int)(position & 7);
        int keptLength = _keptLength;
        int end = all
            ? keptLength + input.Length
            : Math.Max(skipBits == 0 ? start : start + 1, keptLength);
        int length = end - start;

        byte[] target = length > _kept.Length ? new byte[Math.Max(length, 2 * _kept.Length)] : _kept;
        if (start < keptLength)
        {
            _kept.AsSpan(start, Math.Min(end, keptLength) - start).CopyTo(target);
        }

        int fromInput = Math.Max(start, keptLength);
        if (end > fromInput)
        {
            input.Slice(fromInput - keptLength, end - fromInput).CopyTo(target.AsSpan(fromInput - start));
        }

        _kept = target;
        _keptLength = length;
        _keptSkipBits = length == 0 ? 0 : skipBits;
        return end - keptLength;
    }
}
