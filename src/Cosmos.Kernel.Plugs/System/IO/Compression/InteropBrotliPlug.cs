// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.System.Compression;

namespace Cosmos.Kernel.Plugs.System.IO.Compression;

/// <summary>
/// Backs the Brotli side of System.IO.Compression with
/// <see cref="BrotliDecompressor"/>, so <c>BrotliStream</c> and
/// <c>BrotliDecoder</c> decompress in a kernel. On Linux the BCL calls the
/// Brotli library in <c>libSystem.IO.Compression.Native</c>, which the kernel
/// does not carry: left unplugged, these calls go to the lazy P/Invoke
/// resolver, which has no library to load in a kernel, and the first
/// decompression throws from inside it (an <c>ArgumentNullException</c> from
/// <c>NativeLibrary.LoadBySearch</c>), out of <c>BrotliStream</c>.
/// </summary>
/// <remarks>
/// <para>The plug replaces the native functions themselves. Some are
/// P/Invoke methods of <c>Interop.Brotli</c>. The ones that take or return a
/// <c>SafeHandle</c> are <c>LibraryImport</c> wrappers instead: the wrapper
/// marshals the handle, then calls a P/Invoke local function that the source
/// generator names <c>&lt;Function&gt;g____PInvoke|N_0</c>. Those local
/// functions are plugged, so the BCL's own wrapper still creates, references
/// and releases its <c>SafeBrotliDecoderHandle</c>, and only the native handle
/// passes through here. The names are the same in the .NET 10 and .NET 11
/// runtime packs.</para>
/// <para>The native handle is a GC handle to the stream's
/// <see cref="BrotliDecompressor"/>, from
/// <c>BrotliDecoderCreateInstance</c> to
/// <c>BrotliDecoderDestroyInstance</c>, which the handle's release
/// calls.</para>
/// <para>Compression is not provided: creating an encoder and
/// <c>BrotliEncoder.TryCompress</c> throw
/// <see cref="PlatformNotSupportedException"/>. The other encoder functions
/// take an encoder handle, which cannot exist, and stay unplugged.
/// <c>BrotliEncoder.GetMaxCompressedLength</c> works: it only
/// computes.</para>
/// </remarks>
[Plug("Interop/Brotli")]
internal static unsafe class InteropBrotliPlug
{
    [PlugMember("<BrotliDecoderCreateInstance>g____PInvoke|0_0")]
    public static IntPtr DecoderCreateInstance(IntPtr allocFunc, IntPtr freeFunc, IntPtr opaque)
    {
        // The existing API signature is retained; these arguments are not used here.
        _ = allocFunc;
        _ = freeFunc;
        _ = opaque;
        GCHandle<BrotliDecompressor> handle = new(new BrotliDecompressor());
        return GCHandle<BrotliDecompressor>.ToIntPtr(handle);
    }

    /// <summary>
    /// Decodes from <c>*nextIn</c> into <c>*nextOut</c>, moves both past what
    /// was used and returns a <c>BrotliDecoderResult</c>.
    /// </summary>
    [PlugMember("<BrotliDecoderDecompressStream>g____PInvoke|1_0")]
    public static int DecoderDecompressStream(IntPtr state, nuint* availableIn, byte** nextIn, nuint* availableOut,
        byte** nextOut, nuint* totalOut)
    {
        if (state == IntPtr.Zero
            || (*nextIn == null && *availableIn != 0)
            || (*nextOut == null && *availableOut != 0))
        {
            return (int)BrotliStatus.Error;
        }

        BrotliDecompressor decompressor = GCHandle<BrotliDecompressor>.FromIntPtr(state).Target;
        ReadOnlySpan<byte> input = new(*nextIn, (int)*availableIn);
        Span<byte> output = new(*nextOut, (int)*availableOut);
        BrotliStatus status = decompressor.Decompress(input, output, out int consumed, out int written);

        *nextIn += consumed;
        *availableIn -= (nuint)consumed;
        *nextOut += written;
        *availableOut -= (nuint)written;
        if (totalOut != null)
        {
            *totalOut = (nuint)decompressor.TotalOut;
        }

        return (int)status;
    }

    [PlugMember("<BrotliDecoderIsFinished>g____PInvoke|4_0")]
    public static Interop.BOOL DecoderIsFinished(IntPtr state)
    {
        if (state == IntPtr.Zero || !GCHandle<BrotliDecompressor>.FromIntPtr(state).Target.IsFinished)
        {
            return Interop.BOOL.FALSE;
        }

        return Interop.BOOL.TRUE;
    }

    [PlugMember]
    public static void BrotliDecoderDestroyInstance(IntPtr state)
    {
        if (state != IntPtr.Zero)
        {
            GCHandle<BrotliDecompressor>.FromIntPtr(state).Dispose();
        }
    }

    /// <summary>
    /// Decodes a whole stream at once, for <c>BrotliDecoder.TryDecompress</c>.
    /// As in the library, <c>*availableOutput</c> comes back as the number of
    /// bytes written, and anything but a complete stream that fits is a
    /// failure.
    /// </summary>
    [PlugMember]
    public static Interop.BOOL BrotliDecoderDecompress(nuint availableInput, byte* inBytes, nuint* availableOutput,
        byte* outBytes)
    {
        if ((inBytes == null && availableInput != 0) || (outBytes == null && *availableOutput != 0))
        {
            *availableOutput = 0;
            return Interop.BOOL.FALSE;
        }

        ReadOnlySpan<byte> input = new(inBytes, (int)availableInput);
        Span<byte> output = new(outBytes, (int)*availableOutput);
        BrotliStatus status = new BrotliDecompressor().Decompress(input, output, out _, out int written);
        *availableOutput = (nuint)written;
        return status == BrotliStatus.Success ? Interop.BOOL.TRUE : Interop.BOOL.FALSE;
    }

    [PlugMember("<BrotliEncoderCreateInstance>g____PInvoke|5_0")]
    public static IntPtr EncoderCreateInstance(IntPtr allocFunc, IntPtr freeFunc, IntPtr opaque)
    {
        // The existing API signature is retained; these arguments are not used here.
        _ = allocFunc;
        _ = freeFunc;
        _ = opaque;
        // A helper throws, so the transplanted body still ends in the ret the
        // patcher expects.
        ThrowCompressionNotSupported();
        return IntPtr.Zero;
    }

    [PlugMember]
    public static Interop.BOOL BrotliEncoderCompress(int quality, int window, int v, nuint availableInput,
        byte* inBytes, nuint* availableOutput, byte* outBytes)
    {
        // The existing API signature is retained; these arguments are not used here.
        _ = quality;
        _ = window;
        _ = v;
        _ = availableInput;
        _ = inBytes;
        _ = availableOutput;
        _ = outBytes;
        ThrowCompressionNotSupported();
        return Interop.BOOL.FALSE;
    }

    /// <summary>
    /// The largest size a Brotli stream of <paramref name="inputSize"/>
    /// bytes can take, as the library computes it: its encoder falls back to
    /// uncompressed meta-blocks of 16 KiB.
    /// </summary>
    [PlugMember]
    public static nuint BrotliEncoderMaxCompressedSize(nuint inputSize)
    {
        if (inputSize == 0)
        {
            return 2;
        }

        nuint largeBlocks = inputSize >> 14;
        nuint result = inputSize + 2 + (4 * largeBlocks) + 3 + 1;
        return result < inputSize ? 0 : result;
    }

    [DoesNotReturn]
    private static void ThrowCompressionNotSupported()
    {
        throw new PlatformNotSupportedException("Cosmos decompresses Brotli data but does not compress it.");
    }
}
