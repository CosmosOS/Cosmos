# Vendored: Brotli data tables

The data tables of the Brotli decoder, generated from the C sources of
[brotli](https://github.com/google/brotli) 1.1.0 (MIT, see `LICENSE`), the
version that dotnet/runtime vendors in
`dotnet/runtime/src/native/external/brotli`:

- `BrotliDictionaryData.cs`: the static dictionary (RFC 7932, appendix A),
  from `c/common/dictionary.c`. Its 122,784 bytes have the CRC-32 the RFC
  states, which the generator checks.
- `BrotliTransformData.cs`: the 121 word transforms (RFC 7932, appendix B),
  from `c/common/transform.c`.
- `BrotliContextData.cs`: the literal context lookup (RFC 7932, section
  7.1), from `c/common/context.c`.

`generate.py` writes the three files. Run it from the repository root with
the `dotnet/runtime` submodule checked out:

```
python3 src/Cosmos.Kernel.System/ThirdParty/Brotli/generate.py
```

The decoder that reads these tables is the `Brotli*.cs` files of
`src/Cosmos.Kernel.System/Compression/`:

- `BrotliDecompressor*.cs` and `BrotliHuffman.cs` are a port of brotli's
  decoder (`c/dec`). The checks, the order of the reads, the prefix code
  tables and the window buffer follow `decode.c` and `huffman.c`, while the
  state machine is new.
- `BrotliBitReader.cs` reads the bits across the bytes kept from the last
  call and the new input.
- `BrotliStatus.cs` carries the library's result codes.

Each step of the decoder reads all the bits it needs before it commits
anything a later step reads, so the decoder can stop at any byte of input:
a step the input ends inside is undone, and the bytes it read are kept and
read again at the next call. The decoder is safe managed code, with no
`unsafe` and no P/Invoke, so malformed input is refused with an error
instead of corrupting kernel memory. It backs the decompression side of
`BrotliStream` and `BrotliDecoder` through the `Interop.Brotli` plug in
`Cosmos.Kernel.Plugs`.

See `docs/credits.md` for the full third-party list.
