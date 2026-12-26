// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.System.Compression;
using ZLibNative = global::System.IO.Compression.ZLibNative;

namespace Cosmos.Kernel.Plugs.System.IO.Compression;

/// <summary>
/// Backs the zlib side of System.IO.Compression with <see cref="ZLibInflater"/>,
/// so <c>DeflateStream</c>, <c>ZLibStream</c> and <c>GZipStream</c>
/// decompress in a kernel. On Linux the BCL calls zlib in
/// <c>libSystem.IO.Compression.Native</c>, which the kernel does not carry:
/// left unplugged, these calls go to the lazy P/Invoke resolver, which has no
/// library to load in a kernel, and creating one of these streams throws an
/// <c>IOException</c> ("the underlying compression routine could not be
/// loaded").
/// </summary>
/// <remarks>
/// <para>The BCL keeps one <c>ZStream</c> per stream and passes its address
/// to every call. Its <c>internalState</c> field, where zlib keeps its own
/// state, holds a GC handle to the stream's <see cref="ZLibInflater"/> here,
/// from <c>InflateInit2_</c> to <c>InflateEnd</c>.</para>
/// <para>Compression is not provided: <c>DeflateInit2_</c> throws
/// <see cref="PlatformNotSupportedException"/>, which the stream's
/// constructor reports as an <c>IOException</c> ("the underlying compression
/// routine could not be loaded") with that exception inside.</para>
/// <para><c>crc32</c> is plugged over <see cref="Crc32"/> for
/// <c>ZipArchive</c>, which computes the checksum of every entry it writes
/// and, from .NET 11, checks the one of every entry it reads.</para>
/// </remarks>
[Plug("Interop/ZLib")]
internal static unsafe class InteropZLibPlug
{
    // zlib's ranges for windowBits: 8 to 15 for a zlib stream, the negated
    // range for raw DEFLATE, plus 16 for gzip. .NET passes -15, 15 and 31.
    private const int MinWindowBits = 8;
    private const int MaxWindowBits = 15;
    private const int GZipWindowBitsOffset = 16;

    [PlugMember]
    public static ZLibNative.ErrorCode InflateInit2_(ZLibNative.ZStream* stream, int windowBits)
    {
        if (!TryGetFormat(windowBits, out InflateFormat format))
        {
            return ZLibNative.ErrorCode.StreamError;
        }

        GCHandle<ZLibInflater> handle = new(new ZLibInflater(format));
        stream->internalState = GCHandle<ZLibInflater>.ToIntPtr(handle);
        return ZLibNative.ErrorCode.Ok;
    }

    [PlugMember]
    public static ZLibNative.ErrorCode InflateReset2_(ZLibNative.ZStream* stream, int windowBits)
    {
        if (stream->internalState == IntPtr.Zero || !TryGetFormat(windowBits, out InflateFormat format))
        {
            return ZLibNative.ErrorCode.StreamError;
        }

        GCHandle<ZLibInflater>.FromIntPtr(stream->internalState).Target.Reset(format);
        return ZLibNative.ErrorCode.Ok;
    }

    /// <summary>
    /// Decodes from <c>nextIn</c> into <c>nextOut</c> and moves both past
    /// what was used. The flush mode changes nothing on inflate: .NET passes
    /// <c>NoFlush</c> only.
    /// </summary>
    [PlugMember]
    public static ZLibNative.ErrorCode Inflate(ZLibNative.ZStream* stream, ZLibNative.FlushCode flush)
    {
        if (stream->internalState == IntPtr.Zero
            || (stream->nextIn == IntPtr.Zero && stream->availIn != 0)
            || (stream->nextOut == IntPtr.Zero && stream->availOut != 0))
        {
            return ZLibNative.ErrorCode.StreamError;
        }

        ZLibInflater inflater = GCHandle<ZLibInflater>.FromIntPtr(stream->internalState).Target;
        ReadOnlySpan<byte> input = new((void*)stream->nextIn, (int)stream->availIn);
        Span<byte> output = new((void*)stream->nextOut, (int)stream->availOut);
        InflateStatus status = inflater.Inflate(input, output, out int consumed, out int written);

        stream->nextIn += consumed;
        stream->availIn -= (uint)consumed;
        stream->nextOut += written;
        stream->availOut -= (uint)written;
        return (ZLibNative.ErrorCode)status;
    }

    [PlugMember]
    public static ZLibNative.ErrorCode InflateEnd(ZLibNative.ZStream* stream)
    {
        if (stream->internalState == IntPtr.Zero)
        {
            return ZLibNative.ErrorCode.StreamError;
        }

        GCHandle<ZLibInflater>.FromIntPtr(stream->internalState).Dispose();
        stream->internalState = IntPtr.Zero;
        return ZLibNative.ErrorCode.Ok;
    }

    [PlugMember]
    public static ZLibNative.ErrorCode DeflateInit2_(ZLibNative.ZStream* stream, ZLibNative.CompressionLevel level,
        ZLibNative.CompressionMethod method, int windowBits, int memLevel, ZLibNative.CompressionStrategy strategy)
    {
        // A helper throws, so the transplanted body still ends in the ret the
        // patcher expects.
        ThrowCompressionNotSupported();
        return ZLibNative.ErrorCode.StreamError;
    }

    /// <summary>
    /// Never reached: the BCL deflates only on a stream whose
    /// <c>DeflateInit2_</c> succeeded, and it never does.
    /// </summary>
    [PlugMember]
    public static ZLibNative.ErrorCode Deflate(ZLibNative.ZStream* stream, ZLibNative.FlushCode flush)
    {
        return ZLibNative.ErrorCode.StreamError;
    }

    /// <summary>
    /// Never reached, as <see cref="Deflate"/>. It returns rather than throws
    /// because the BCL calls it from a SafeHandle's release.
    /// </summary>
    [PlugMember]
    public static ZLibNative.ErrorCode DeflateEnd(ZLibNative.ZStream* stream)
    {
        return ZLibNative.ErrorCode.StreamError;
    }

    /// <summary>
    /// zlib's <c>crc32</c>: the checksum <paramref name="crc"/> continued over
    /// <paramref name="len"/> bytes, and 0, the checksum of no bytes, for a
    /// null buffer.
    /// </summary>
    [PlugMember("crc32")]
    public static uint UpdateCrc32(uint crc, byte* buffer, int len)
    {
        if (buffer == null)
        {
            return 0;
        }

        return Crc32.Update(crc, new ReadOnlySpan<byte>(buffer, len));
    }

    private static bool TryGetFormat(int windowBits, out InflateFormat format)
    {
        if (windowBits >= -MaxWindowBits && windowBits <= -MinWindowBits)
        {
            format = InflateFormat.Raw;
            return true;
        }

        if (windowBits >= MinWindowBits && windowBits <= MaxWindowBits)
        {
            format = InflateFormat.ZLib;
            return true;
        }

        if (windowBits >= MinWindowBits + GZipWindowBitsOffset && windowBits <= MaxWindowBits + GZipWindowBitsOffset)
        {
            format = InflateFormat.GZip;
            return true;
        }

        format = InflateFormat.Raw;
        return false;
    }

    [DoesNotReturn]
    private static void ThrowCompressionNotSupported()
    {
        throw new PlatformNotSupportedException(
            "Cosmos decompresses DEFLATE, zlib and gzip data but does not compress it.");
    }
}
