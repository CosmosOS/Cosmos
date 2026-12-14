// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Buffers.Binary;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// Decodes raw DEFLATE, zlib or gzip data a buffer at a time, with zlib's
/// contract, over the vendored SharpZipLib <see cref="Inflater"/>. It backs
/// the decompression side of System.IO.Compression (<c>DeflateStream</c>,
/// <c>ZLibStream</c>, <c>GZipStream</c>) through the <c>Interop.ZLib</c>
/// plug, in place of the native zlib the kernel does not carry.
/// </summary>
/// <remarks>
/// <para>Each call returns once it has used all of its input or filled all of
/// its output, unless the stream ended or failed. That is zlib's rule, and
/// <c>DeflateStream</c> depends on it: it reads more input only once the
/// inflater has used what it had, so an inflater that stops with input and
/// room for output left makes it call again forever. Input a call did not
/// consume must come first in the next call's input.</para>
/// <para>SharpZipLib decodes the DEFLATE data in raw mode; the zlib and gzip
/// headers and trailers are read here. The decoder copies its input and
/// reads ahead, so the bytes it holds but has not decoded are reported as not
/// consumed: the bytes after the end of the stream stay with the caller, and
/// <c>GZipStream</c> finds the next member there. The exception is a decoder
/// that needs more bits than it holds and has no input left. The bytes it
/// holds then (at most four, in its bit buffer) are reported as consumed, as
/// zlib keeps such bytes in its own bit accumulator, and a copy stays here:
/// a trailer that starts in them is read from that copy first.</para>
/// </remarks>
internal sealed class ZLibInflater
{
    /// <summary>The size of the buffers between the caller and the decoder,
    /// the size of <c>DeflateStream</c>'s own input buffer.</summary>
    private const int BufferSize = 8192;

    private const int ZLibHeaderSize = 2;
    private const int ZLibTrailerSize = 4;
    private const int GZipHeaderSize = 10;
    private const int GZipTrailerSize = 8;

    private const byte DeflateMethod = 8;
    private const int ZLibMaxWindowInfo = 7;
    private const int ZLibPresetDictionary = 0x20;

    private const byte GZipId1 = 0x1F;
    private const byte GZipId2 = 0x8B;
    private const int GZipHeaderCrc = 0x02;
    private const int GZipExtra = 0x04;
    private const int GZipName = 0x08;
    private const int GZipComment = 0x10;
    private const int GZipReservedFlags = 0xE0;

    private readonly Inflater _decoder = new(noHeader: true);
    private readonly byte[] _input = new byte[BufferSize];
    private readonly byte[] _output = new byte[BufferSize];
    private readonly byte[] _field = new byte[GZipHeaderSize];
    private readonly Adler32 _adler = new();
    private byte[] _absorbed = new byte[4];

    private InflateFormat _format;
    private Phase _phase;
    private InflateStatus _failure;

    /// <summary>Bytes at the head of the caller's input that the decoder
    /// already holds.</summary>
    private int _pending;

    /// <summary>Bytes the decoder holds that were reported as consumed, oldest
    /// first, from <see cref="_absorbedStart"/> in <see cref="_absorbed"/>.</summary>
    private int _absorbedCount;
    private int _absorbedStart;

    private int _fieldLength;
    private GZipStep _gzipStep;
    private int _gzipFlags;
    private int _extraLeft;
    private uint _crc;
    private uint _size;

    /// <summary>
    /// Creates an inflater for one stream in <paramref name="format"/>.
    /// </summary>
    internal ZLibInflater(InflateFormat format)
    {
        Reset(format);
    }

    private enum Phase
    {
        Header,
        Body,
        Trailer,
        Done,
        Failed,
    }

    private enum GZipStep
    {
        Fixed,
        ExtraLength,
        Extra,
        Name,
        Comment,
        HeaderCrc,
    }

    /// <summary>
    /// Forgets the current stream and starts a new one in
    /// <paramref name="format"/>. <c>GZipStream</c> calls it at each member of
    /// a multi-member file.
    /// </summary>
    internal void Reset(InflateFormat format)
    {
        _format = format;
        _decoder.Reset();
        _phase = format == InflateFormat.Raw ? Phase.Body : Phase.Header;
        _failure = InflateStatus.Ok;
        _pending = 0;
        _absorbedCount = 0;
        _absorbedStart = 0;
        _fieldLength = 0;
        _gzipStep = GZipStep.Fixed;
        _gzipFlags = 0;
        _extraLeft = 0;
        _crc = 0;
        _size = 0;
        _adler.Reset();
    }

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
    /// <returns><see cref="InflateStatus.StreamEnd"/> once the stream and its
    /// trailer are read, with the bytes after them left unconsumed;
    /// <see cref="InflateStatus.Ok"/> or <see cref="InflateStatus.BufferError"/>
    /// when the call stopped for input or room; an error otherwise, which
    /// every later call returns too.</returns>
    internal InflateStatus Inflate(ReadOnlySpan<byte> input, Span<byte> output, out int consumed, out int written)
    {
        consumed = 0;
        written = 0;
        if (_phase == Phase.Failed)
        {
            return _failure;
        }

        if (input.Length < _pending)
        {
            return InflateStatus.StreamError;
        }

        // The phases only move forward, and each step returns false when it
        // stops for input, for room or on an error.
        bool ended = (_phase != Phase.Header || ReadHeader(input, ref consumed))
            && (_phase != Phase.Body || Decode(input, output, ref consumed, ref written))
            && (_phase != Phase.Trailer || ReadTrailer(input, ref consumed));

        if (_phase == Phase.Failed)
        {
            return _failure;
        }

        return ended ? InflateStatus.StreamEnd : Pause(input, output, ref consumed, written);
    }

    /// <summary>
    /// Ends a call that ran out of input or room. When room is left, all the
    /// input went to the decoder, which needs more: the bytes it holds are
    /// reported as consumed and kept, so the caller sees the input used up and
    /// brings more.
    /// </summary>
    private InflateStatus Pause(ReadOnlySpan<byte> input, Span<byte> output, ref int consumed, int written)
    {
        if (written < output.Length && _pending > 0)
        {
            Absorb(input.Slice(consumed, _pending));
            consumed += _pending;
            _pending = 0;
        }

        return consumed > 0 || written > 0 ? InflateStatus.Ok : InflateStatus.BufferError;
    }

    private void Absorb(ReadOnlySpan<byte> bytes)
    {
        if (_absorbedStart > 0)
        {
            Array.Copy(_absorbed, _absorbedStart, _absorbed, 0, _absorbedCount);
            _absorbedStart = 0;
        }

        if (_absorbedCount + bytes.Length > _absorbed.Length)
        {
            Array.Resize(ref _absorbed, _absorbedCount + bytes.Length);
        }

        bytes.CopyTo(_absorbed.AsSpan(_absorbedCount));
        _absorbedCount += bytes.Length;
    }

    /// <summary>
    /// Runs the decoder until the DEFLATE data ends, the output is full or the
    /// decoder needs input there is not.
    /// </summary>
    /// <returns><see langword="true"/> once the DEFLATE data has ended.</returns>
    private bool Decode(ReadOnlySpan<byte> input, Span<byte> output, ref int consumed, ref int written)
    {
        // A pass feeds input, writes output, or only uses bytes the decoder
        // held. The decoder goes as far as it can in one call, so a pass of
        // the third kind is followed by a feed or by the end of the call, and
        // the passes are bounded by twice the bytes there are to move.
        long passes = (2L * input.Length) + (2L * output.Length) + 2;
        for (long pass = 0; pass < passes; pass++)
        {
            int fed = 0;
            if (_decoder.IsNeedingInput)
            {
                int start = consumed + _pending;
                fed = Math.Min(input.Length - start, _input.Length);
                if (fed > 0)
                {
                    input.Slice(start, fed).CopyTo(_input);
                    _decoder.SetInput(_input, 0, fed);
                    _pending += fed;
                }
            }

            int held = _decoder.RemainingInput;
            int room = Math.Min(output.Length - written, _output.Length);
            int produced = 0;
            if (room > 0 && !TryDecode(room, out produced))
            {
                return false;
            }

            int used = held - _decoder.RemainingInput;

            // The decoder reads in stream order, so it uses the bytes it
            // absorbed in an earlier call before those still in the input.
            int fromAbsorbed = Math.Min(used, _absorbedCount);
            _absorbedStart += fromAbsorbed;
            _absorbedCount -= fromAbsorbed;
            _pending -= used - fromAbsorbed;
            consumed += used - fromAbsorbed;

            if (produced > 0)
            {
                _output.AsSpan(0, produced).CopyTo(output.Slice(written));
                written += produced;
                UpdateCheck(produced);
            }

            if (_decoder.IsFinished)
            {
                // What the decoder still holds comes after the DEFLATE data:
                // the absorbed bytes stay queued for TakeByte, and the pending
                // ones are at the head of the input, where the trailer or the
                // caller reads them next.
                _pending = 0;
                _fieldLength = 0;
                _phase = _format == InflateFormat.Raw ? Phase.Done : Phase.Trailer;
                return true;
            }

            if (written == output.Length || (produced == 0 && used == 0 && fed == 0))
            {
                return false;
            }
        }

        // Past the bound a pass moved nothing: a defect of this class, not of
        // the data.
        Fail(InflateStatus.StreamError);
        return false;
    }

    /// <summary>
    /// Decodes up to <paramref name="room"/> bytes into <see cref="_output"/>.
    /// SharpZipLib reports malformed DEFLATE data by throwing, with its own
    /// exception types and a few of the BCL's; zlib reports it as a data
    /// error, which .NET turns into <c>InvalidDataException</c>.
    /// </summary>
    /// <returns><see langword="false"/> when the decoder threw; the inflater
    /// has then failed.</returns>
    private bool TryDecode(int room, out int produced)
    {
        try
        {
            produced = _decoder.Inflate(_output, 0, room);
            return true;
        }
        catch (Exception e)
        {
            produced = 0;
            Fail(e is OutOfMemoryException ? InflateStatus.MemoryError : InflateStatus.DataError);
            return false;
        }
    }

    /// <summary>
    /// Adds the first <paramref name="count"/> bytes of <see cref="_output"/>
    /// to the check value of the stream's trailer.
    /// </summary>
    private void UpdateCheck(int count)
    {
        if (_format == InflateFormat.ZLib)
        {
            _adler.Update(new ArraySegment<byte>(_output, 0, count));
        }
        else if (_format == InflateFormat.GZip)
        {
            _crc = Crc32.Update(_crc, _output.AsSpan(0, count));
            _size += (uint)count;
        }
    }

    private bool ReadHeader(ReadOnlySpan<byte> input, ref int consumed)
    {
        return _format == InflateFormat.GZip
            ? ReadGZipHeader(input, ref consumed)
            : ReadZLibHeader(input, ref consumed);
    }

    private bool ReadZLibHeader(ReadOnlySpan<byte> input, ref int consumed)
    {
        if (!Collect(input, ref consumed, ZLibHeaderSize, headerCheck: false))
        {
            return false;
        }

        int method = _field[0] & 0x0F;
        int windowInfo = _field[0] >> 4;
        int check = (_field[0] << 8) | _field[1];
        if (method != DeflateMethod || windowInfo > ZLibMaxWindowInfo || check % 31 != 0)
        {
            Fail(InflateStatus.DataError);
            return false;
        }

        if ((_field[1] & ZLibPresetDictionary) != 0)
        {
            Fail(InflateStatus.NeedDictionary);
            return false;
        }

        StartBody();
        return true;
    }

    /// <summary>
    /// Reads the gzip header, whose optional fields follow each other in a
    /// fixed order: each step runs once its field is read, and a call that
    /// runs out of input resumes at the step it stopped in.
    /// </summary>
    private bool ReadGZipHeader(ReadOnlySpan<byte> input, ref int consumed)
    {
        if (_gzipStep == GZipStep.Fixed)
        {
            if (!Collect(input, ref consumed, GZipHeaderSize, headerCheck: true))
            {
                return false;
            }

            if (_field[0] != GZipId1 || _field[1] != GZipId2 || _field[2] != DeflateMethod
                || (_field[3] & GZipReservedFlags) != 0)
            {
                Fail(InflateStatus.DataError);
                return false;
            }

            _gzipFlags = _field[3];
            _fieldLength = 0;
            _gzipStep = GZipStep.ExtraLength;
        }

        if (_gzipStep == GZipStep.ExtraLength)
        {
            if ((_gzipFlags & GZipExtra) != 0)
            {
                if (!Collect(input, ref consumed, 2, headerCheck: true))
                {
                    return false;
                }

                _extraLeft = BinaryPrimitives.ReadUInt16LittleEndian(_field);
            }

            _fieldLength = 0;
            _gzipStep = GZipStep.Extra;
        }

        if (_gzipStep == GZipStep.Extra)
        {
            for (; _extraLeft > 0; _extraLeft--)
            {
                if (!TakeHeaderByte(input, ref consumed, out _))
                {
                    return false;
                }
            }

            _gzipStep = GZipStep.Name;
        }

        if (_gzipStep == GZipStep.Name)
        {
            if ((_gzipFlags & GZipName) != 0 && !SkipZeroTerminated(input, ref consumed))
            {
                return false;
            }

            _gzipStep = GZipStep.Comment;
        }

        if (_gzipStep == GZipStep.Comment)
        {
            if ((_gzipFlags & GZipComment) != 0 && !SkipZeroTerminated(input, ref consumed))
            {
                return false;
            }

            _gzipStep = GZipStep.HeaderCrc;
        }

        if ((_gzipFlags & GZipHeaderCrc) != 0)
        {
            // The field holds the low half of the CRC-32 of every header byte
            // before it, so it stays out of the sum.
            if (!Collect(input, ref consumed, 2, headerCheck: false))
            {
                return false;
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(_field) != (ushort)_crc)
            {
                Fail(InflateStatus.DataError);
                return false;
            }
        }

        StartBody();
        return true;
    }

    private bool ReadTrailer(ReadOnlySpan<byte> input, ref int consumed)
    {
        bool zlib = _format == InflateFormat.ZLib;
        if (!Collect(input, ref consumed, zlib ? ZLibTrailerSize : GZipTrailerSize, headerCheck: false))
        {
            return false;
        }

        bool valid = zlib
            ? BinaryPrimitives.ReadUInt32BigEndian(_field) == (uint)_adler.Value
            : BinaryPrimitives.ReadUInt32LittleEndian(_field) == _crc
                && BinaryPrimitives.ReadUInt32LittleEndian(_field.AsSpan(4)) == _size;
        if (!valid)
        {
            Fail(InflateStatus.DataError);
            return false;
        }

        _phase = Phase.Done;
        return true;
    }

    private void StartBody()
    {
        _crc = 0;
        _size = 0;
        _adler.Reset();
        _fieldLength = 0;
        _phase = Phase.Body;
    }

    /// <summary>
    /// Fills <see cref="_field"/> up to <paramref name="length"/> bytes,
    /// across calls. With <paramref name="headerCheck"/>, the bytes count in
    /// the gzip header's CRC.
    /// </summary>
    private bool Collect(ReadOnlySpan<byte> input, ref int consumed, int length, bool headerCheck)
    {
        for (; _fieldLength < length; _fieldLength++)
        {
            byte value;
            bool taken = headerCheck
                ? TakeHeaderByte(input, ref consumed, out value)
                : TakeByte(input, ref consumed, out value);
            if (!taken)
            {
                return false;
            }

            _field[_fieldLength] = value;
        }

        return true;
    }

    private bool SkipZeroTerminated(ReadOnlySpan<byte> input, ref int consumed)
    {
        for (int scanned = 0; scanned <= input.Length; scanned++)
        {
            if (!TakeHeaderByte(input, ref consumed, out byte value))
            {
                return false;
            }

            if (value == 0)
            {
                return true;
            }
        }

        return false;
    }

    private bool TakeHeaderByte(ReadOnlySpan<byte> input, ref int consumed, out byte value)
    {
        if (!TakeByte(input, ref consumed, out value))
        {
            return false;
        }

        _crc = Crc32.Update(_crc, new ReadOnlySpan<byte>(in value));
        return true;
    }

    /// <summary>
    /// Takes the next byte after the decoded data: first the bytes the
    /// decoder held when they were reported as consumed, then the input.
    /// </summary>
    private bool TakeByte(ReadOnlySpan<byte> input, ref int consumed, out byte value)
    {
        if (_absorbedCount > 0)
        {
            value = _absorbed[_absorbedStart];
            _absorbedStart++;
            _absorbedCount--;
            return true;
        }

        if (consumed < input.Length)
        {
            value = input[consumed];
            consumed++;
            return true;
        }

        value = 0;
        return false;
    }

    private InflateStatus Fail(InflateStatus status)
    {
        _failure = status;
        _phase = Phase.Failed;
        return status;
    }
}
