---
source_hash: adeeaf4184941a94280753810cf4f3fabb49a810
---
<a id="compressed-files"></a>

# 压缩文件

数据常常以压缩形式传递：从服务器下载的 `.gz` 文件，以 Brotli 格式发送的网页，或 PNG 图像中的 zlib 流。标准的 `System.IO.Compression` 流可以在你的内核中读取它们，不需要任何 Cosmos 专用的调用。`GZipStream` 读取 gzip，`ZLibStream` 读取 zlib，`DeflateStream` 读取原始 DEFLATE，也就是 gzip 和 zlib 用头部和校验和包裹起来的压缩数据。`BrotliStream` 读取 Brotli，这是一种独立的格式，而不是 DEFLATE 外面的又一层包装。

用解压流包装保存压缩字节的流（这里是一个文件），然后从这个包装流读取解压后的字节：

```csharp
using System.IO.Compression;   // GZipStream, CompressionMode

using FileStream file = File.OpenRead("/mnt/members.gz");
using GZipStream gzip = new(file, CompressionMode.Decompress);
using StreamReader reader = new(gzip);
string text = reader.ReadToEnd();
```

一个 `.gz` 文件可以把多个压缩部分首尾相接地放在一起，gzip 把它们叫作成员：`cat a.gz b.gz > both.gz` 就会生成这样的文件。`GZipStream` 会依次读取这些成员，作为一个流读出。

读取不是有效 gzip、zlib 或 DEFLATE 的数据，或者校验和不匹配的数据，会抛出 `InvalidDataException`。被截断的文件，例如下载中断后留下的文件，不会抛出异常：读取在数据结束处停止，也不会检查任何校验和。

Brotli 是 `.br` 文件的格式，也是服务器以 `Content-Encoding: br` 发送的网页和 WOFF2 网页字体中压缩字体表的格式。`BrotliStream` 读取它的方式和 `GZipStream` 读取 gzip 一样：

```csharp
using System.IO.Compression;   // BrotliStream, CompressionMode

using FileStream file = File.OpenRead("/mnt/prose.br");
using BrotliStream brotli = new(file, CompressionMode.Decompress);
using StreamReader reader = new(brotli);
string text = reader.ReadToEnd();
```

如果压缩字节已经在内存中，`BrotliDecoder.TryDecompress` 会在一次调用中把它们解码到你提供的缓冲区里。数据无效或被截断，或者缓冲区装不下全部输出时，它返回 `false`。

读取不是有效 Brotli 的数据会抛出 `InvalidOperationException`，而不是 gzip 流的 `InvalidDataException`：`BrotliStream` 在所有平台上都抛出它，所以为 gzip 写的 `catch (InvalidDataException)` 捕获不到它。被截断的 Brotli 文件和 gzip 文件一样，会读到数据结束处为止，不会抛出异常。

目前只支持解压缩，因为 Cosmos 用托管的解码器替换了这些流调用的原生 zlib 和 Brotli 库，而且没有附带编码器。以压缩方式打开 gzip、zlib 或 DEFLATE 流（传入 `CompressionMode.Compress`、`CompressionLevel` 或 `ZLibCompressionOptions`）会抛出 `IOException`。它的消息说压缩例程无法加载，它的内部异常是 `PlatformNotSupportedException`，说明 Cosmos 不支持压缩。

Brotli 拒绝压缩时只抛出 `PlatformNotSupportedException`，因为 .NET 会把 zlib 初始化失败包装成 `IOException`，而调用 Brotli 编码器时没有这样的包装。以压缩方式打开 `BrotliStream`（传入 `CompressionMode.Compress`、`CompressionLevel` 或 `BrotliCompressionOptions`）会在创建流时就抛出它，`new BrotliEncoder(quality, window)` 和 `BrotliEncoder.TryCompress` 也一样。

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 读取压缩文件 | `GZipStream`、`ZLibStream`、`DeflateStream`、`BrotliStream`，配合 `CompressionMode.Decompress` |
| 解码已在内存中的 Brotli 字节 | `BrotliDecoder.TryDecompress(source, destination, out bytesWritten)` |
