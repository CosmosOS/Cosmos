---
source_hash: 321ca7ca2cfd3e5d29f49c4e4a8fee4b0fbd1915
---
<a id="mounting-a-filesystem"></a>

# 挂载文件系统

在文件系统驱动程序读取它之前，分区只是一段扇区。Cosmos 随附三个驱动程序，每个一个命名空间：FAT（FAT12、FAT16 和 FAT32）、ext2 和 ISO 9660。你的内核以自己选择的名称注册需要的驱动程序，然后用其中一个把分区挂载到挂载点上。

下面的代码片段依赖以下 `using`：

```csharp
using System.IO;                             // File, Directory, FileStream
using Cosmos.Kernel.HAL.Devices.Storage;     // IBlockDevice
using Cosmos.Kernel.System.FileSystem;       // VfsManager, VfsMount, MountFlags, VfsStatFs
using Cosmos.Kernel.System.FileSystem.Fat;   // FatFileSystemType, FatFormatOptions, FatType
using Cosmos.Kernel.System.Storage;          // StorageManager, Partition
```

<a id="register-a-filesystem-driver-and-mount-it"></a>

## 注册文件系统驱动程序并挂载

注册 FAT 驱动程序，然后把第一个分区挂载到 `/mnt`。这段代码放在内核的 `BeforeRun()` 中：

```csharp
FatFileSystemType fat = new();

if (!VfsManager.RegisterFileSystem("fat", fat))
{
    Console.WriteLine("The name \"fat\" is already registered.");
    return;
}

if (StorageManager.Partitions.Count == 0)
{
    Console.WriteLine("No partitions found.");
    return;
}

if (VfsManager.TryMount("fat", StorageManager.Partitions[0], MountFlags.None, "/mnt", out VfsMount? mount))
{
    Console.WriteLine("Mounted " + mount.Name + " partition " + mount.Source + " at " + mount.MountPoint);
}
else
{
    Console.WriteLine("No FAT volume on the first partition.");
}
```

`RegisterFileSystem` 和 `TryMount` 在拒绝时返回 `false`，而不是抛出异常。`RegisterFileSystem` 拒绝已注册的名称，`TryMount` 拒绝 FAT 驱动程序在其上找不到卷的分区。如果是磁盘本身读取失败，调用仍会抛出该磁盘驱动程序的异常。

代码片段检查 `Count`，是因为 `Partitions` 可能为空。这个列表包含在磁盘分区表中找到的分区、直接格式化在磁盘上的 FAT 卷，以及光驱中的 CD。空白磁盘不会往里添加任何东西，内核构建时不含存储支持的话，它也是空的。

在 x64 上，`cosmos run` 从一张 CD 启动你的内核，这张 CD 也在列表中。当你的磁盘都没有分区时，第一个条目就是这张 CD：FAT 驱动程序在上面找不到卷，`TryMount` 返回 `false`。

`StorageManager.GetPartitions(device)` 给出单个磁盘的分区，编号方式与用户的习惯一致，而 `Partitions` 是跨所有磁盘的扁平列表。

`TryMount` 也接受字符串形式的源，例如 `VfsManager.TryMount("fat", "0", ...)`，每个驱动程序以自己的方式解读它：FAT 驱动程序把它解读为 `StorageManager.Partitions` 中的索引。

<!-- screenshot: 内核刚启动后的控制台，显示 "Mounted fat partition 0 at /mnt" 这一行 -->
![挂载](images/filesystem-mount.png)

从这里开始，`/mnt` 下的一切都由 FAT 驱动程序提供服务。

> [!NOTE]
> 根目录 `/` 不是一个卷。即使什么都没有挂载，它也存在，枚举它会列出各个挂载点和 `/tmp`，但直接在其中创建文件会以 `IOException`（只读文件系统）失败，因为那里没有驱动程序来存储文件。请在 `/mnt` 这样的挂载点下创建文件，或者在 `/tmp` 中创建，Cosmos 把它保存在内存中，用于存放[临时文件](filesystem-files.md#temporary-files)。

<a id="try-it-on-a-ram-disk"></a>

## 在 RAM 磁盘上尝试

做快速实验时，你根本不需要磁盘镜像。块设备就是任何实现了 `IBlockDevice` 的东西，一个以数组为后备的块设备只需几行代码：

```csharp
internal sealed class MemoryBlockDevice : IBlockDevice
{
    private readonly byte[] _storage;

    public MemoryBlockDevice(string name, ulong blockSize, ulong blockCount)
    {
        Name = name;
        BlockSize = blockSize;
        BlockCount = blockCount;
        _storage = new byte[blockSize * blockCount];
    }

    public string Name { get; }
    public ulong BlockSize { get; }
    public ulong BlockCount { get; }

    public void ReadBlock(ulong blockNo, ulong blockCount, Span<byte> data)
        => _storage.AsSpan((int)(blockNo * BlockSize), (int)(blockCount * BlockSize)).CopyTo(data);

    public void WriteBlock(ulong blockNo, ulong blockCount, ReadOnlySpan<byte> data)
        => data.Slice(0, (int)(blockCount * BlockSize)).CopyTo(_storage.AsSpan((int)(blockNo * BlockSize)));

    public void Flush() { }
}
```

FAT 驱动程序的构造函数可以接受这样的设备。像往常一样注册它，并传入空的 `source`，因为已经持有设备的驱动程序无需再查找什么，然后格式化该设备并挂载它：

```csharp
MemoryBlockDevice ramDisk = new("RAMDISK", 512, 65536);   // 32 MiB
FatFileSystemType fat = new(ramDisk);

if (!VfsManager.RegisterFileSystem("ramfat", fat)
    || !VfsManager.TryFormat("ramfat", "", new FatFormatOptions { Type = FatType.Fat16 })
    || !VfsManager.TryMount("ramfat", "", MountFlags.None, "/mnt", out _))
{
    Console.WriteLine("RAM disk setup failed.");
    return;
}
```

<a id="list-mounted-volumes"></a>

## 列出已挂载的卷

`VfsManager.Mounts` 是挂载表。每个表项给出驱动程序注册时所用的名称、挂载时所用的源以及挂载点：

```csharp
foreach (VfsMount m in VfsManager.Mounts)
{
    Console.WriteLine(m.MountPoint + " -> " + m.Name + " (source " + m.Source + ")");
}
```

<!-- screenshot: 挂载表循环的控制台输出，例如 "/mnt -> fat (source 0)" -->
![挂载列表](images/filesystem-mounts.png)

<a id="check-free-space"></a>

## 检查可用空间

`VfsManager.TryStatFs` 报告一个挂载的块统计信息。可用空间等于可用块数乘以块大小：

```csharp
if (VfsManager.TryStatFs("/mnt", out VfsStatFs stats))
{
    ulong freeBytes = stats.AvailableBlocks * stats.BlockSize;
    ulong totalBytes = stats.Blocks * stats.BlockSize;
    Console.WriteLine(freeBytes + " of " + totalBytes + " bytes free");
}
```

> [!NOTE]
> ISO 9660 挂载会报告它的大小，但可用块数为零，因为无法向其中写入任何内容

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 注册文件系统驱动程序 | `VfsManager.RegisterFileSystem(name, driver)` |
| 挂载分区 | `VfsManager.TryMount(name, partition, flags, mountPoint, out mount)` |
| 列出某个磁盘的分区 | `StorageManager.GetPartitions(device)` |
| 挂载驱动程序持有的设备 | `VfsManager.TryMount(name, "", flags, mountPoint, out mount)` |
| 列出挂载 | `VfsManager.Mounts` |
| 读取可用空间 | `VfsManager.TryStatFs(mountPoint, out stats)` |
