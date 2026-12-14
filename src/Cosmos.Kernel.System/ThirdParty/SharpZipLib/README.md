# Vendored: SharpZipLib inflater

The DEFLATE/zlib decompression classes of
[SharpZipLib](https://github.com/icsharpcode/SharpZipLib) (MIT), whitespace-reformatted to the repository style (dotnet format) but
otherwise unmodified except for `SharpZipBaseException.cs`, which is a minimal local replacement
for the original exception hierarchy (the inflater only ever constructs it
with a message), and `InflaterDynHeader`, whose `AttemptRead` method and
`LiteralLengthTree` and `DistanceTree` properties take block bodies instead
of a wrapped `=>`, following the repository's expression-body rule.

The code is safe managed code, with no `unsafe` and no P/Invoke, so malformed
input fails with an exception instead of corrupting kernel memory. The PNG
decoder (`src/Cosmos.Kernel.System/ThirdParty/BigGustave/`) uses it with the
zlib header. `Cosmos.Kernel.System.Compression.ZLibInflater` uses it in raw
mode and reads the zlib and gzip wrappers itself. It backs the decompression
side of `DeflateStream`, `ZLibStream` and `GZipStream` through the
`Interop.ZLib` plug in `Cosmos.Kernel.Plugs`. Other code in
`Cosmos.Kernel.System` can use the internal
`ICSharpCode.SharpZipLib.Zip.Compression.Inflater` for raw or zlib-wrapped
DEFLATE data; code outside it reads such data through `DeflateStream` or
`ZLibStream`.

See `docs/credits.md` for the full third-party list.
