---
source_hash: 4dae90f6451b50a5a6a86f815d033538c8ca7d85
---
<a id="partitioning-and-formatting"></a>

# 分区与格式化

刚由 `qemu-img create` 创建的磁盘没有分区表，而格式化需要一个可供格式化的分区。`StorageManager.Partitions` 列出内核启动时找到的磁盘上已有的分区；如果一个分区都没有，或者你想要不同的布局，`Gpt`、`Mbr` 和 `PartitionManager` 可以写入分区表本身。它们都接受一个 `IBlockDevice`，你可以从 `StorageManager.PrimaryDevice` 获得。

请在 Cosmos 中用本页介绍的调用为内核的磁盘分区和格式化，而不要用 Parted 或 fdisk。Cosmos 是在它自己布局的磁盘上测试的，而主机上的工具可能以这些测试从未覆盖的方式来布局磁盘。

本页的代码片段使用[挂载文件系统](filesystem-mount.md)中的 `using`，格式化则使用在那里以 `"fat"` 为名注册的 FAT 驱动程序。

<a id="partition-a-disk"></a>

## 为磁盘分区

在下面的代码片段中，`disk` 是要分区的 `IBlockDevice`，例如 `StorageManager.PrimaryDevice`，获取方法见[磁盘](filesystem-disks.md)一页。

`Gpt.Create` 和 `Mbr.Create` 会写入一个空的 GPT 或 MBR 分区表，磁盘原有的分区随旧分区表一起消失。随后 `PartitionManager.Create` 添加一个分区，它适用于磁盘所采用的任何方案，因此你无需分情况处理：

```csharp
Gpt.Create(disk);

/* 64 MiB at LBA 2048, on a 512-byte-sector disk. The MBR system id and the
   GPT type GUID are both given; only the one matching the disk's scheme is
   used. */
if (!PartitionManager.Create(disk, startSector: 2048, sectorCount: 131072,
                             mbrSystemId: 0x0C, gptType: Gpt.BasicDataPartitionType))
{
    Console.WriteLine("Create failed");
    return;
}

StorageManager.RescanPartitions(disk);
```

正是 `RescanPartitions` 让新分区出现在 `StorageManager.Partitions` 中。在调用它之前，该列表描述的仍然是旧的分区表。

已有分区通过 `PartitionLocation` 来寻址，它记录的是起始扇区和长度，而不是索引，因此分区表重新编号时，分区的身份不会改变：

```csharp
PartitionManager.PartitionLocation where = new(startSector: 2048, sectorCount: 131072);

PartitionManager.Resize(disk, where, newSectorCount: 262144);
PartitionManager.MoveWithData(disk, where, newStartSector: 4096);
PartitionManager.Delete(disk, where);
```

`MoveWithData` 会先把内容复制到新位置，再重写分区表项。`Resize` 和 `Delete` 只修改分区表，因此把分区缩小到其文件系统大小以下会丢失数据。

**每个分区索引都由位置决定**。删除一个分区会使其后的表项重新编号，`StorageManager.Partitions` 也会随之重新编号，因此每次修改后都请重新读取列表，而不要跨越修改保留索引。

MBR 有四个主分区槽位，而扩展分区内的一串逻辑分区可以超出这个数量。`Mbr.TryGetExtendedPartition` 用于找到扩展分区，`PartitionManager.TryCreateLogical` 则在其中添加一个逻辑分区：

```csharp
if (Mbr.TryGetExtendedPartition(disk, out ulong extendedStart, out ulong extendedCount)
    && PartitionManager.TryCreateLogical(disk, systemId: 0x0C, sectorCount: 65536, out ulong logicalStart))
{
    Console.WriteLine("logical partition at LBA " + logicalStart);
}
```

`Gpt`、`Mbr` 和 `Ebr` 是更底层的一层，每种方案一个类型，用于 `PartitionManager` 没有公开的那些表项。

<a id="format-a-partition"></a>

## 格式化分区

`VfsManager.TryFormat` 通过 VFS 格式化（mkfs）一个分区。它接受驱动程序名称、分区和该驱动程序的选项类型，你没有设置的每个 FAT 选项（簇大小、FAT 副本数、保留扇区）都由格式化程序根据 FAT 类型和分区大小来选择：

```csharp
FatFormatOptions options = new()
{
    Type = FatType.Fat32,
    VolumeLabel = "COSMOS     ",
};

if (StorageManager.Partitions.Count == 0
    || !VfsManager.TryFormat("fat", StorageManager.Partitions[0], options))
{
    Console.WriteLine("Format failed");
}
```

`TryFormat` 拒绝已挂载的分区，因此请先用 `VfsManager.TryUnmount("/mnt")` 卸载它。

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 写入分区表 | `Gpt.Create(disk)`、`Mbr.Create(disk)` |
| 添加、调整大小、移动或删除分区 | `PartitionManager.Create`、`Resize`、`MoveWithData`、`Delete` |
| 读取新的分区表 | `StorageManager.RescanPartitions(disk)` |
| 添加逻辑分区 | `PartitionManager.TryCreateLogical(disk, systemId, sectorCount, out logicalStart)` |
| 格式化分区 | `VfsManager.TryFormat(name, partition, options)` |
| 卸载 | `VfsManager.TryUnmount(mountPoint)` |
