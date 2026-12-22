# Compressed Files

Data often travels compressed: a `.gz` file downloaded from a server, a web page sent as Brotli, or the zlib stream inside a PNG image. The standard `System.IO.Compression` streams read it in your kernel with no Cosmos-specific call. `GZipStream` reads gzip, `ZLibStream` reads zlib and `DeflateStream` reads raw DEFLATE, the compressed data that gzip and zlib wrap in a header and a checksum. `BrotliStream` reads Brotli, a format of its own rather than another wrapper around DEFLATE.

You wrap the stream that holds the compressed bytes, here a file, and read the decompressed bytes from the wrapper:

```csharp
using System.IO.Compression;   // GZipStream, CompressionMode

using FileStream file = File.OpenRead("/mnt/members.gz");
using GZipStream gzip = new(file, CompressionMode.Decompress);
using StreamReader reader = new(gzip);
string text = reader.ReadToEnd();
```

A `.gz` file can hold several compressed parts back to back, which gzip calls members: `cat a.gz b.gz > both.gz` makes one. `GZipStream` reads the members one after the other, as a single stream.

Reading data that is not valid gzip, zlib or DEFLATE, or whose checksum does not match, throws `InvalidDataException`. A file that was cut short, as an interrupted download leaves it, throws nothing: the read ends where the data ends, and no checksum is checked.

Brotli is the format of `.br` files, of web pages that a server sends with `Content-Encoding: br`, and of the compressed font tables inside a WOFF2 web font. `BrotliStream` reads it the same way `GZipStream` reads gzip:

```csharp
using System.IO.Compression;   // BrotliStream, CompressionMode

using FileStream file = File.OpenRead("/mnt/prose.br");
using BrotliStream brotli = new(file, CompressionMode.Decompress);
using StreamReader reader = new(brotli);
string text = reader.ReadToEnd();
```

When the compressed bytes are already in memory, `BrotliDecoder.TryDecompress` decodes them in one call into a buffer you provide. It returns `false` when the data is invalid or cut short, or when the buffer is too small for the whole output.

Reading data that is not valid Brotli throws `InvalidOperationException`, not the `InvalidDataException` of the gzip streams: it is what `BrotliStream` throws on every platform, so a `catch (InvalidDataException)` written for gzip lets it through. A Brotli file that was cut short reads up to where the data ends, with no exception, like a gzip file.

Only decompression is available, since Cosmos replaces the native zlib and Brotli libraries these streams call with managed decoders and carries no encoder. Opening a gzip, zlib or DEFLATE stream to compress, with `CompressionMode.Compress`, a `CompressionLevel` or `ZLibCompressionOptions`, throws an `IOException`. Its message says that the compression routine could not be loaded, and its inner exception, a `PlatformNotSupportedException`, says that Cosmos does not compress.

Brotli refuses with the `PlatformNotSupportedException` alone, because .NET wraps a failed zlib setup in an `IOException` and calls the Brotli encoder with no such wrapper. Opening a `BrotliStream` to compress, with `CompressionMode.Compress`, a `CompressionLevel` or `BrotliCompressionOptions`, throws it as soon as the stream is created, and so do `new BrotliEncoder(quality, window)` and `BrotliEncoder.TryCompress`.

## Summary

| Task | Call |
|---|---|
| Read a compressed file | `GZipStream`, `ZLibStream`, `DeflateStream`, `BrotliStream` with `CompressionMode.Decompress` |
| Decode Brotli bytes already in memory | `BrotliDecoder.TryDecompress(source, destination, out bytesWritten)` |
