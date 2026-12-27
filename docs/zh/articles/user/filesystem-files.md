---
source_hash: c1ad1d2a49fd05c588bdf3bc8d5af878602f9367
---
<a id="working-with-files"></a>

# 操作文件

卷一旦[挂载](filesystem-mount.md)，一切都是标准的 `System.IO`，路径就是挂载点下的那些路径，下面的代码片段中是 `/mnt`。

<a id="list-a-directory"></a>

## 列出目录

`Directory.GetFiles` 列出一个目录中的文件：

```csharp
foreach (string file in Directory.GetFiles("/mnt"))
{
    Console.WriteLine(file);
}
```

<!-- screenshot: 控制台列出 /mnt 下的几个文件 -->
![文件列表](images/filesystem-files-list.png)

搜索模式同样可用，因为这就是 .NET 原有的枚举代码：

```csharp
string[] logs = Directory.GetFiles("/mnt", "*.txt");
```

`Directory.GetDirectories` 以同样的方式列出子目录：

```csharp
foreach (string directory in Directory.GetDirectories("/mnt"))
{
    Console.WriteLine(directory);
}
```

<!-- screenshot: 控制台列出 /mnt 下的文件和目录 -->
![目录列表](images/filesystem-directory-listing.png)

<a id="read-a-file"></a>

## 读取文件

`File.ReadAllText` 把整个文件读成一个字符串。失败的文件系统调用会抛出标准的 `System.IO` 异常，这一点与 Gen2 相同，你可以像在任何其他 .NET 平台上一样捕获它，因此下面的循环会打印 `/mnt` 下的每个文件，并在读取失败时报告错误，而不是让内核停下来：

```csharp
try
{
    foreach (string file in Directory.GetFiles("/mnt"))
    {
        string content = File.ReadAllText(file);

        Console.WriteLine("File name: " + file);
        Console.WriteLine("File size: " + content.Length);
        Console.WriteLine("Content: " + content);
    }
}
catch (Exception e)
{
    Console.WriteLine(e.ToString());
}
```

<!-- screenshot: 控制台显示一个文件的名称、大小和内容 -->
![读取所有文件](images/filesystem-read-all-files.png)

`File.ReadAllBytes` 以字节形式读取文件。为了保持简短，从这里开始的代码片段都省略了 `try`/`catch`：

```csharp
Console.WriteLine(File.ReadAllText("/mnt/testing.txt"));

byte[] data = File.ReadAllBytes("/mnt/testing.txt");
Console.WriteLine("Read " + data.Length + " bytes");
```

<!-- screenshot: 控制台打印上一步写入的文件内容 -->
![读取指定文件](images/filesystem-read-specific-file.png)

<a id="create-and-write-files"></a>

## 创建和写入文件

`File.Create` 创建一个空文件，或者清空已有的文件，并交回它打开的流，由 `using` 负责关闭。`Directory.CreateDirectory` 一次调用即可创建一个目录及其所有缺失的父目录：

```csharp
using (FileStream stream = File.Create("/mnt/testing.txt"))
{
}

Directory.CreateDirectory("/mnt/documents/reports");
```

`File.WriteAllText` 替换文件的内容，文件尚不存在时会创建它，`File.WriteAllBytes` 和 `File.WriteAllLines` 对字节和文本行做同样的事。`File.AppendAllText` 则把内容添加到文件末尾，文件不存在时同样会创建它：

```csharp
File.WriteAllText("/mnt/testing.txt", "Learning how to use the Gen3 VFS!");
```

<a id="copy-move-and-delete"></a>

## 复制、移动和删除

`File.Copy`、`File.Move`、`File.Delete` 和 `Directory.Delete` 的行为与在任何其他 .NET 平台上相同：

```csharp
File.Copy("/mnt/testing.txt", "/mnt/copy.txt");
File.Move("/mnt/copy.txt", "/mnt/renamed.txt");
File.Delete("/mnt/renamed.txt");

Directory.Delete("/mnt/documents", recursive: true);
```

与 Gen2 不同，同一挂载内的 `File.Move` 是真正的重命名，而不是先复制再删除。移动到已有文件上时会抛出 `IOException`，除非你传入 `overwrite: true`，而且覆盖操作即使中途停止也不会丢失任何内容：目标会先被移到一旁作为备份，只有在重命名完成之后才会被删除。在两个挂载之间移动则是先复制再删除，这与 Linux 相同，因为重命名无法从一个卷跨到另一个卷。

删除仍处于打开状态的文件不会失败。VFS 会把删除推迟到该文件的最后一个句柄关闭时，到那时才移除表项：FAT 驱动程序在文件的表项消失的那一刻就会释放它的簇，因此仍在读取这些簇的句柄会读到接下来写在那里的任何内容。这也是 `FileOptions.DeleteOnClose` 能够工作的原因。

<a id="streams"></a>

## 流

完整的流栈均可使用，包括定位、截断（`SetLength`）和带缓冲的文本 I/O：

```csharp
using (FileStream stream = new("/mnt/log.bin", FileMode.Create, FileAccess.ReadWrite))
{
    stream.Write(new byte[] { 1, 2, 3, 4 });
    stream.Seek(0, SeekOrigin.Begin);
    int first = stream.ReadByte();          // 1
}

using (StreamWriter writer = new("/mnt/notes.txt"))
{
    writer.WriteLine("first line");
    writer.WriteLine("second line");
}

using (StreamReader reader = new("/mnt/notes.txt"))
{
    string? line;
    while ((line = reader.ReadLine()) != null)
    {
        Console.WriteLine(line);
    }
}
```

<!-- screenshot: 控制台打印通过 StreamReader 读回的两行 -->
![流](images/filesystem-streams.png)

<a id="current-directory-and-relative-paths"></a>

## 当前目录与相对路径

内核维护一个当前目录，它的初始值为 `/`，因此相对路径和 `Path.GetFullPath` 的行为与在任何 Unix 系统上一样：

```csharp
Directory.CreateDirectory("/mnt/work");
Directory.SetCurrentDirectory("/mnt/work");

File.WriteAllText("relative.txt", "resolved against the CWD");
Console.WriteLine(File.Exists("/mnt/work/relative.txt"));      // True
Console.WriteLine(Path.GetFullPath("sub/../file.txt"));        // /mnt/work/file.txt

Directory.SetCurrentDirectory("/");
```

<a id="temporary-files"></a>

## 临时文件

即使什么都没有挂载，`/tmp` 也可以存放文件。Cosmos 把它保存在内存中，因为 `Path.GetTempPath()` 指向那里，.NET 自己的临时文件也放在其中。例如在 .NET 11 上，对 `ZipArchive` 调用 `ExtractToDirectory` 并传入 `overwriteFiles: true` 时，每个要替换已有文件的文件都会先写入 `/tmp`，再移动到目标位置。

```csharp
string path = Path.GetTempFileName();         // an empty file, such as /tmp/tmpk3XbQ9.tmp
File.WriteAllText(path, "scratch data");
Console.WriteLine(File.ReadAllText(path));    // scratch data
File.Delete(path);
```

这些文件在下次启动时就会消失。它们合计最多可以占用一半的内存，超出后写入会以 `IOException` 失败，因此请删除不再需要的文件。

`/tmp` 不在 `VfsManager.Mounts` 中，也不能卸载。挂载到 `/tmp` 的卷会取代它，直到你卸载该卷。挂载到 `/` 的卷也是如此：此时 .NET 使用该卷上的 `/tmp` 目录，如果没有这个目录，你需要自己创建。

<a id="error-handling"></a>

## 错误处理

失败时抛出的是 `System.IO` 文档为该情况指定的异常，因此你可以精确地捕获预期的那种情况：

| 出了什么问题 | 异常 |
|---|---|
| 在存在的目录中打开不存在的文件 | `FileNotFoundException` |
| 位于不存在的目录之下，或位于没有挂载任何东西的路径之下的任何路径（`/tmp` 除外） | `DirectoryNotFoundException` |
| 直接在根目录 `/` 中创建文件 | `IOException`（只读文件系统） |
| 在只读挂载（ISO 9660 卷，或用 `MountFlags.ReadOnly` 建立的挂载）下进行的任何写入 | `IOException`（只读文件系统） |
| 在 `/tmp` 的文件已占用一半内存后继续写入 | `IOException`（设备上没有剩余空间） |
| 不带 `recursive: true` 删除非空目录 | `IOException` |
| 不带 `overwrite: true` 用 `File.Copy` 或 `File.Move` 写到已有文件上 | `IOException` |

即使完全没有挂载任何东西，这些规则也成立。此时 `Directory.Exists("/")` 为 `true`，枚举 `/` 只得到 `/tmp`，`/tmp` 之外的任何路径都会以上述异常之一失败，而不会让内核出错。

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 列出目录 | `Directory.GetFiles(path)`、`Directory.GetDirectories(path)` |
| 读取文件 | `File.ReadAllText(path)`、`File.ReadAllBytes(path)` |
| 创建文件或目录 | `File.Create(path)`、`Directory.CreateDirectory(path)` |
| 写入文件 | `File.WriteAllText(path, text)`、`File.AppendAllText(path, text)` |
| 复制、移动或删除 | `File.Copy`、`File.Move`、`File.Delete`、`Directory.Delete` |
| 通过流读写 | `FileStream`、`StreamReader`、`StreamWriter` |
| 更改当前目录 | `Directory.SetCurrentDirectory(path)` |
| 创建临时文件 | `Path.GetTempFileName()` |
