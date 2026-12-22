---
source_hash: be8a8e4495dade0409cbf613c99cb3282644e552
---
<a id="cd-roms-and-iso-images"></a>

# CD-ROM 与 ISO 镜像

光驱在我们的电脑上已经不多见了，它的文件系统却一直活跃着：操作系统至今仍以 `.iso` 镜像的形式下载，`cosmos build` 也会把你自己的内核打包成这样一个镜像。ISO 9660 它让内核能够读取这样的卷，无论卷是在 CD 上、在写入了镜像的 U 盘上，还是在内存中。

<a id="read-a-cd-rom-or-an-iso-image"></a>

## 读取 CD-ROM 或 ISO 镜像

标准本身只认识以版本号结尾的大写名称，例如 `HELLO.TXT;1`。这就是在 Unix 系统上制作的镜像通常带有 [Rock Ridge](https://en.wikipedia.org/wiki/Rock_Ridge) 扩展的原因，`cosmos build` 制作的镜像也带有它：Rock Ridge 为每个文件提供它真正的名称 `hello.txt`，以及它的 Unix 权限、时间戳和符号链接，卷带有这一扩展时，驱动程序会读取所有这些信息。在没有 Rock Ridge 的卷上，文件以去掉版本号的原始标识符出现（`README`、`FILE.TXT`），你可以用任意大小写输入这个名称，因为标准在这里只允许大写

> [!NOTE]
> 驱动程序不读取 [Joliet](https://zh.wikipedia.org/wiki/Joliet_%28%E6%96%87%E4%BB%B6%E7%B3%BB%E7%BB%9F%29)，也就是 Windows 工具添加的长文件名，因此只有 Joliet 的卷同样显示原始标识符。

ISO 9660 卷的挂载方式与 FAT 卷相同：从分区挂载，或者从你交给驱动程序构造函数的设备挂载。

在下面的代码片段中，`cdrom` 是承载着卷的 `IBlockDevice`。如何在磁盘中找到光驱，紧接在片段之后介绍。该片段把设备交给构造函数，把卷挂载到 `/cd`，并从中读取几个文件：

```csharp
using Cosmos.Kernel.System.FileSystem.Iso9660;

Iso9660FileSystemType iso = new(cdrom);

if (!VfsManager.RegisterFileSystem("iso", iso)
    || !VfsManager.TryMount("iso", "", MountFlags.None, "/cd", out VfsMount? cd))
{
    Console.WriteLine("No ISO 9660 volume there.");
    return;
}

Console.WriteLine(cd.IsReadOnly);                       // True
foreach (string path in Directory.GetFiles("/cd/docs"))
{
    Console.WriteLine(path + ": " + new FileInfo(path).Length + " bytes");
}
string text = File.ReadAllText("/cd/hello.txt");
```

<!-- screenshot: 控制台先显示 "True"，然后显示 /cd/docs 中的每个文件及其大小 -->
![ISO 9660 卷](images/filesystem-iso-read.png)

这样的卷大多放在光驱里。Cosmos 会以 `cdrom0` 的名称把光驱列在 `StorageManager.Devices` 中，但有两个条件。光驱必须接在 AHCI 模式的 SATA 控制器上。而且启动时光驱里必须有光盘：启动时为空的光驱不会出现，即使你之后放入光盘也一样。

在这个列表中，光驱与磁盘的区别在于光驱多实现了一个接口：`IRemovableMedia`，它带有 `IsReadOnly`、`IsRemovable` 和 `HasMedia` 这几个属性。

> [!NOTE]
> `IRemovableMedia` 仍是实验性的。它标有 `[Experimental("COSMOS0003")]`，因此在内核的 `.csproj` 用 `<NoWarn>$(NoWarn);COSMOS0003</NoWarn>` 接受这个标识符之前，构建会因该标识符而失败。

下面的循环遍历这个列表，并保留它找到的第一个光驱：

```csharp
using Cosmos.Kernel.HAL.Devices.Storage;   // IBlockDevice, IRemovableMedia
using Cosmos.Kernel.System.Storage;        // StorageManager

IBlockDevice? cdrom = null;
foreach (IBlockDevice device in StorageManager.Devices)
{
    if (device is IRemovableMedia { IsReadOnly: true })
    {
        cdrom = device;
        break;
    }
}
```

Cosmos 不会在 CD 上查找分区表。ISO 9660 卷占据整张光盘，因此 Cosmos 把整张光盘作为一个分区列在 `StorageManager.Partitions` 中。

这个分区排在所有可写磁盘的分区之后，正如[哪个磁盘排在最前](filesystem-disks.md#which-disk-comes-first)所说明的。在 x64 上，`cosmos run` 从 CD 启动，因此启动光盘是 `Partitions` 的最后一个条目。当没有任何磁盘带有分区时，它同时也是第一个条目。

无论你用什么标志挂载，该卷都是只读的。`VfsMount.IsReadOnly` 为 true，`VfsMount.Flags` 包含 `MountFlags.ReadOnly`。每个文件的 `FileInfo.IsReadOnly` 都为 true。每次写入都会失败，抛出 `IOException`（"Read-only file system"），与在 Linux 上一样。

驱动程序并不能读取光盘上可能有的一切。分成几段存储的文件不会被列出，而 ISO 9660 正是这样存储超过 4 GiB 的文件的。在多会话光盘上，只读取第一个会话。UDF 是在 DVD 和蓝光光盘上接替 ISO 9660 的格式，它不会被读取。让 CD 可以启动的 [El Torito](https://zh.wikipedia.org/wiki/El_Torito) 启动目录不会被解析：当光盘列出它时，它只是又一个文件。

> [!WARNING]
> 光驱本身必须接在 AHCI 模式的 SATA 控制器上（[存储驱动程序](drivers.md#the-storage-drivers)）。接在 USB、virtio-scsi 或 IDE 控制器上的光驱还不会列在 `StorageManager.Devices` 中。

在 QEMU 中，`cosmos run` 在 x64 上把启动光盘接到 AHCI 控制器上，因此你的内核可以读取自己的启动光盘。在 arm64 上，它通过 virtio-scsi 附加启动光盘，你的内核无法读取它。在 VMware 中，请把虚拟光驱放在 SATA 控制器上，而不是 IDE 控制器上。

当光驱无法访问时，你的内核可以改为读取镜像：从 RAM、从写入了镜像的磁盘分区，或者从写入了镜像的 U 盘读取。把整个 U 盘交给构造函数，写作 `new Iso9660FileSystemType(stick)`。

<a id="ship-files-on-the-boot-iso"></a>

## 在启动 ISO 上随附文件

既然内核可以读取它的启动光盘，ISO 也就成了存放它运行时所需文件的便利之处：配置文件、字体、图片。往 ISO 上放文件有两种方式，同一个项目中可以两种并用：一个内容会被整体复制的文件夹，以及 `.csproj` 中每项添加一个文件的项。

第一种方式是 `isoFiles` 文件夹，和 Gen2 一样。在内核的 `.csproj` 旁边创建它：其中的所有内容都会放到 ISO 的根目录，子文件夹也包括在内。于是 `isoFiles/data/config.txt` 在 ISO 上就是 `/data/config.txt`。`CosmosIsoFilesDirectory` 属性可以改为指定另一个文件夹。该文件夹中的内容都不参与编译，因此放在里面的 `.cs` 文件会作为文件随附，而不会被编译进内核。

第二种方式是 `.csproj` 中的 `CosmosIsoFile` 项，用于位于该文件夹之外的文件，或者在 ISO 上需要换一个名称的文件。它的 `IsoPath` 元数据就是该文件在 ISO 上的路径。以 `/` 结尾的 `IsoPath` 表示一个文件夹，并保留文件原来的名称；没有 `IsoPath` 的文件放在根目录：

```xml
<ItemGroup>
  <CosmosIsoFile Include="../assets/logo.bmp" IsoPath="images/logo.bmp" />
  <CosmosIsoFile Include="../assets/readme.txt" IsoPath="docs/" />
</ItemGroup>
```

构建宁可报错停止，也不会写出一个损坏的 ISO。它拒绝会落到 `/boot` 或 `/EFI` 之下的文件，因为那里存放着 SDK 写入的内核和引导加载程序。它拒绝含有 `.` 或 `..` 段的 `IsoPath`，因为 `..` 可能爬出 ISO 的根目录。它还拒绝路径相同（比较时不区分大小写）的两个文件，因为在 Windows 主机上，第二次复制会覆盖第一次。

> [!NOTE]
> ISO 的构建缓存涵盖这些文件及其路径，因此添加、修改、重命名或删除其中一个文件都会重新生成 ISO，而无需重新编译内核。

在光盘上，这些文件保留它们的名称，包括大小写和空格，因为 Rock Ridge 承载着这些名称。内核按上一节的方法找到启动光盘并挂载之后，就可以把它们读回来：

```csharp
using Cosmos.Kernel.System.FileSystem;           // VfsManager, MountFlags
using Cosmos.Kernel.System.FileSystem.Iso9660;   // Iso9660FileSystemType

VfsManager.RegisterFileSystem("bootcd", new Iso9660FileSystemType(cdrom));
VfsManager.TryMount("bootcd", "", MountFlags.None, "/cdrom", out _);
string config = File.ReadAllText("/cdrom/data/config.txt");
```

这种读取要求启动驱动器是块设备，它位于 AHCI 控制器之后时正是如此。在不满足这一点的地方，例如从 virtio-scsi 启动的 arm64 机器上，文件虽然在光盘上，内核却还无法访问它们。

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 读取 ISO 9660 卷 | `new Iso9660FileSystemType(cdrom)`，再用 `VfsManager.TryMount(name, "", flags, mountPoint, out mount)` 挂载 |
| 找到光驱 | `device is IRemovableMedia { IsReadOnly: true }` |
| 在启动 ISO 上随附文件 | `isoFiles` 文件夹，或 `.csproj` 中的 `CosmosIsoFile` 项 |
