// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// Reads the bits of a Brotli stream, lowest bit of each byte first, over two
/// pieces: the bytes a <see cref="BrotliDecompressor"/> kept from its last
/// call, then the caller's input.
/// </summary>
/// <remarks>
/// A read past the end of both returns zero bits and sets
/// <see cref="Starved"/>. A decoding step reads everything it needs first,
/// then either commits what it read or, when the reader starved, goes back to
/// the <see cref="Save"/> point taken at its start and waits for more input.
/// </remarks>
internal ref struct BrotliBitReader
{
    private const int BitsPerFill = 56;

    private readonly ReadOnlySpan<byte> _kept;
    private readonly ReadOnlySpan<byte> _input;
    private ulong _bits;
    private int _bitCount;
    private int _next;

    /// <summary>Whether a read since the last <see cref="Restore"/> needed
    /// bits past the end of the input.</summary>
    internal bool Starved { get; private set; }

    /// <summary>The position of the next bit, counted from the first bit of
    /// the kept bytes.</summary>
    internal readonly long Position => (8L * _next) - _bitCount;

    /// <summary>Whether a whole byte is left to read.</summary>
    internal readonly bool HasByte => _bitCount >= 8 || _next < _kept.Length + _input.Length;

    /// <summary>
    /// Creates a reader over <paramref name="kept"/>, then
    /// <paramref name="input"/>, that starts <paramref name="skipBits"/> bits
    /// into the first byte.
    /// </summary>
    internal BrotliBitReader(ReadOnlySpan<byte> kept, int skipBits, ReadOnlySpan<byte> input)
    {
        _kept = kept;
        _input = input;
        _bits = 0;
        _bitCount = 0;
        _next = 0;
        Starved = false;
        Drop(skipBits);
    }

    /// <summary>
    /// Records the current position, for <see cref="Restore"/>.
    /// </summary>
    internal readonly Mark Save()
    {
        return new Mark(_next, _bits, _bitCount);
    }

    /// <summary>
    /// Goes back to <paramref name="mark"/> and clears <see cref="Starved"/>.
    /// </summary>
    internal void Restore(Mark mark)
    {
        _next = mark.Next;
        _bits = mark.Bits;
        _bitCount = mark.BitCount;
        Starved = false;
    }

    /// <summary>
    /// Returns the next <paramref name="count"/> bits (0 to 32) without
    /// reading them, with zeros in place of the bits past the end.
    /// </summary>
    internal uint Peek(int count)
    {
        Fill();
        return (uint)(_bits & ((1UL << count) - 1));
    }

    /// <summary>
    /// Skips <paramref name="count"/> bits, or marks the reader starved when
    /// fewer are left.
    /// </summary>
    internal void Drop(int count)
    {
        Fill();
        if (count > _bitCount)
        {
            Starved = true;
            _bits = 0;
            _bitCount = 0;
            return;
        }

        _bits >>= count;
        _bitCount -= count;
    }

    /// <summary>
    /// Reads <paramref name="count"/> bits (0 to 32).
    /// </summary>
    internal uint Read(int count)
    {
        uint value = Peek(count);
        Drop(count);
        return value;
    }

    /// <summary>
    /// Skips to the next byte boundary.
    /// </summary>
    /// <returns><see langword="true"/> when the bits skipped were all
    /// zero, as the format requires of padding.</returns>
    internal bool AlignToByte()
    {
        int padding = (int)((8 - (Position & 7)) & 7);
        return Read(padding) == 0;
    }

    private void Fill()
    {
        int length = _kept.Length + _input.Length;
        while (_bitCount <= BitsPerFill && _next < length)
        {
            byte value = _next < _kept.Length ? _kept[_next] : _input[_next - _kept.Length];
            _bits |= (ulong)value << _bitCount;
            _bitCount += 8;
            _next++;
        }
    }

    /// <summary>
    /// A position of the reader, taken by <see cref="Save"/>.
    /// </summary>
    internal readonly struct Mark
    {
        internal int Next { get; }

        internal ulong Bits { get; }

        internal int BitCount { get; }

        internal Mark(int next, ulong bits, int bitCount)
        {
            Next = next;
            Bits = bits;
            BitCount = bitCount;
        }
    }
}
