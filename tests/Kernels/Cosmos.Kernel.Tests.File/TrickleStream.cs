namespace Cosmos.Kernel.Tests.File;

// global:: because a plain "System" binds to Cosmos.Kernel.System from
// inside this namespace.
using global::System;
using global::System.IO;

/// <summary>
/// A read-only stream over a byte array that returns at most a few bytes per
/// read, so a decompressing stream above it gets its input in small pieces.
/// </summary>
internal sealed class TrickleStream : Stream
{
    private readonly byte[] _data;
    private readonly int _piece;
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    internal TrickleStream(byte[] data, int piece)
    {
        _data = data;
        _piece = piece;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int length = Math.Min(Math.Min(count, _piece), _data.Length - _position);
        Array.Copy(_data, _position, buffer, offset, length);
        _position += length;
        return length;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }
}
