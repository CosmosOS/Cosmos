// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// What <see cref="BrotliDecompressor.Decompress"/> reports. The values are
/// those of the Brotli library's <c>BrotliDecoderResult</c>, so the
/// System.IO.Compression plug hands them to .NET unchanged.
/// </summary>
internal enum BrotliStatus
{
    /// <summary>The data is not valid Brotli. Every later call returns this
    /// too.</summary>
    Error = 0,

    /// <summary>The stream ended and all its output was written.</summary>
    Success = 1,

    /// <summary>All the input was consumed and the stream has not ended.</summary>
    NeedsMoreInput = 2,

    /// <summary>The output is full and more output is waiting.</summary>
    NeedsMoreOutput = 3,
}
