---
source_hash: e417502b6489c1d4074b4487eb2021db1b7e0946
---
<a id="file-system"></a>

# 文件系统

本文将介绍 Cosmos 上的磁盘和文件：为内核提供磁盘、在磁盘上挂载文件系统、读取 CD-ROM 和 ISO 镜像、为磁盘分区并格式化，以及在卷挂载之后操作文件。

读写文件不需要任何 Cosmos 专用的 API。Cosmos 原样运行标准的 .NET `System.IO`（`File`、`Directory`、`FileStream`、`StreamReader`、`FileInfo` 等等）。Cosmos 负责的是在此之前的那一步：你的内核注册一个文件系统驱动程序，并把一个卷挂载到 `/mnt` 这样的 Unix 风格路径上，此后 `/mnt` 下的每个路径都由该驱动程序提供服务。

如果你是从 Gen2 过来的，主要区别如下：

| | Gen2 | Gen3 |
|---|---|---|
| 路径 | DOS 驱动器号（`0:\file.txt`） | Unix 路径（`/mnt/file.txt`） |
| 初始化 | `CosmosVFS` + `VFSManager.RegisterVFS` | `VfsManager.RegisterFileSystem` + `VfsManager.TryMount` |
| API 面 | 经 plug 实现的 `System.IO` 子集 | 完整的 `System.IO`（流、枚举模式、`FileInfo` 等） |
| `File.Move` | 没有 plug（先复制再删除） | 可用，并且可以覆盖已有的目标 |
| 文件系统 | FAT32（FAT12/16 部分支持）、ISO 9660 | FAT12/16/32、ext2、带 Rock Ridge 的 ISO 9660（只读） |
| ISO 上的文件 | 项目中的 `isoFiles` 文件夹 | 同样的 `isoFiles` 文件夹，外加 `CosmosIsoFile` 项（[在启动 ISO 上随附文件](filesystem-iso.md#ship-files-on-the-boot-iso)） |

从磁盘到你的文件，每一步都有自己的页面：

- [磁盘](filesystem-disks.md)为内核提供磁盘.
- [挂载文件系统](filesystem-mount.md) 用于注册文件系统驱动程序，并挂载分区或 RAM 磁盘。
- [CD-ROM 与 ISO 镜像](filesystem-iso.md)从光驱或镜像读取 ISO 9660 卷，并在内核的启动 ISO 上随附文件。
- [分区与格式化](filesystem-partitions.md)在磁盘上写入分区表并格式化分区。
- [操作文件](filesystem-files.md)通过 `System.IO` 列出、读取、写入、复制、移动和删除文件。
- [压缩文件](filesystem-compression.md)读取 gzip、zlib、DEFLATE 和 Brotli 数据。

**请先在虚拟机中尝试**。分区和格式化会直接写入磁盘，既不需要确认，也无法撤销，因此在真实硬件上，一个错误的扇区偏移就会毁掉磁盘上原有的一切。`cosmos run` 交给 QEMU 的是一个可以随手丢弃的磁盘镜像，VMware 或 VirtualBox 的虚拟磁盘也同样可以随时丢弃。

> [!CAUTION]
> 请**不要**在真实硬件上尝试！这可能对你的数据造成**无法挽回的损害**。请使用虚拟机（通过 `cosmos run` 运行的 QEMU、VMware、VirtualBox 等）。

如果你发现 bug 或任何异常，请在我们的仓库中[提交 issue](https://github.com/CosmosOS/Cosmos/issues/new/choose)。

<a id="current-limitations"></a>

## 当前限制

不能创建符号链接：`File.CreateSymbolicLink` 会以 "Operation not permitted" 被拒绝，.NET 将其作为 `UnauthorizedAccessException` 抛出。ext2 和 ISO 9660 驱动程序确实会跟随其卷上已有的符号链接，但无法读回链接的目标：`FileSystemInfo.LinkTarget` 为 null。

时间戳也无法设置：`File.SetLastWriteTime` 及其同类方法会被接受，却不改变任何东西。读取时间戳则取决于卷：ext2 和 ISO 9660 驱动程序报告其卷上保存的时间戳，`/tmp` 中的文件报告其最后一次写入的时间，而 FAT 驱动程序既不存储也不读取时间戳，因此 FAT 卷上的每个文件报告的都是 Unix 纪元 1970-01-01。

<a id="how-it-works"></a>

## 工作原理

像 `File.ReadAllText("/mnt/notes.txt")` 这样的调用，要经过四层才能到达磁盘。

它从标准的 .NET 类出发：`File`、`Directory`、`FileStream`。这些就是 .NET 自带的类，没有任何改动。在底下，它们请求操作系统打开、读取和写入文件，发出的请求与 .NET 在 Linux 上发出的相同。Cosmos 用 [plug](../dev/plugs.md) 应答这些请求，再由 plug 把它们转交给 `VfsManager`。

`VfsManager` 维护已挂载卷的列表。它找出路径所属的挂载，于是 `/mnt/notes.txt` 归挂载在 `/mnt` 的卷处理，然后把请求交给该卷的文件系统驱动程序。它知道哪些挂载是只读的，所以只读挂载下的写入在询问驱动程序之前就被拒绝了。

文件系统驱动程序了解卷以 FAT、ext2 或 ISO 9660 格式存放文件和目录的方式。它把请求转换成对磁盘块的读写。

> [!NOTE]
> 你自己编写的文件系统驱动程序要实现 `IVfsFileSystemType`，并像随附的驱动程序一样用 `VfsManager.RegisterFileSystem` 注册。

磁盘是一个 `IBlockDevice`：它读写带编号的块，并不知道文件是什么。它要么是存储驱动程序找到的磁盘，列在 `StorageManager.Devices` 中，要么是你的内核构建的设备，例如 [RAM 磁盘](filesystem-mount.md#try-it-on-a-ram-disk)。

从你的调用一直到磁盘，各层的堆叠方式如下：

```
File / Directory / FileStream     (standard .NET, unchanged)
        │
VfsManager                        (which mounted volume a path belongs to)
        │
IVfsFileSystemType                (a filesystem driver: FAT, ext2, ISO 9660, or your own)
        │
IBlockDevice                      (a disk a storage driver found, or a RAM disk)
```
