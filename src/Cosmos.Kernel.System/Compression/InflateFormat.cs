// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// The wrapper around the DEFLATE data a <see cref="ZLibInflater"/> reads.
/// </summary>
internal enum InflateFormat
{
    /// <summary>Bare DEFLATE (RFC 1951), what <c>DeflateStream</c> reads.</summary>
    Raw,

    /// <summary>zlib (RFC 1950): a two-byte header and an Adler-32 trailer,
    /// what <c>ZLibStream</c> reads.</summary>
    ZLib,

    /// <summary>gzip (RFC 1952): a header, then a trailer holding the CRC-32
    /// and the size of the data, what <c>GZipStream</c> reads.</summary>
    GZip,
}
