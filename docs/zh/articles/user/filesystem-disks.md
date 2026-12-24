---
source_hash: 2b3f102a821638ddd62c580237f95cf691522abb
---
<a id="disks"></a>

# 磁盘

内核要读取文件，先得有一个磁盘。本页介绍内核如何找到它的磁盘、给它们起什么名称、按什么顺序列出它们，以及内核运行期间插入或拔出的磁盘。

<a id="enable-storage-in-your-kernel"></a>

## 在内核中启用存储

你不必自己去找磁盘：Cosmos 会在启动过程中找到它们。当你的 `BeforeRun()` 运行时，`StorageManager` 已经备好两个列表。`StorageManager.Devices` 列出磁盘。`StorageManager.Partitions` 列出它们的分区，这些分区读取自每个磁盘的 MBR 或 GPT 分区表。

每个磁盘都有一个表明其种类的名称。启动日志打印的、`IBlockDevice.Name` 返回的，都是这个名称：

| 磁盘 | 名称 | 在 QEMU 中的附加方式 |
|---|---|---|
| 位于 AHCI 控制器之后的 SATA 磁盘 | `sata0`、`sata1`…… | `cosmos run --disk disk.img` |
| NVMe 命名空间 | `nvme0n1`…… | `cosmos run --disk disk.img,nvme` |
| virtio-blk 磁盘 | `vblk0`…… | `cosmos run --disk disk.img,virtio-blk`（在 arm64 上为 `virtio-blk-mmio`） |
| U 盘 | `usb0`、`usb1`…… | `cosmos run --disk disk.img,usb` |
| 位于 AHCI 控制器之后的 CD-ROM 光驱 | `cdrom0`…… | 无需附加：在 x64 上，`cosmos run` 就是从这样一个光驱启动的 |

要在 QEMU 中为内核提供磁盘，请为每个驱动器创建一个镜像，并把每个镜像连同上表中它的种类一起传给 `cosmos run`（不带种类的镜像就是 SATA 磁盘）：

```console
$ qemu-img create disk.img 64M
$ qemu-img create stick.img 64M
$ cosmos run --disk disk.img --disk stick.img,usb
```

刚由 `qemu-img create` 创建的镜像是空白的：它既没有分区表也没有文件系统，因此内核会列出这个磁盘，却在上面找不到任何分区。你可以在内核中看到这一点。下面的代码片段取第一个磁盘 `StorageManager.PrimaryDevice`，并显示它带有哪种分区表：

```csharp
using Cosmos.Kernel.HAL.Devices.Storage;   // IBlockDevice
using Cosmos.Kernel.System.Storage;        // StorageManager, Gpt, Mbr

IBlockDevice? disk = StorageManager.PrimaryDevice;
if (disk is null)
{
    Console.WriteLine("No disk");
    return;
}

if (Gpt.IsGpt(disk))
{
    Console.WriteLine("GPT, " + Gpt.Parse(disk).Count + " partition(s)");
}
else if (Mbr.IsMbr(disk))
{
    Console.WriteLine("MBR, " + Mbr.Parse(disk).Count + " partition(s)");
}
else
{
    Console.WriteLine("No partition table");
}
```

<!-- screenshot: 控制台显示 "No partition table"，即空白磁盘的结果 -->
![分区方案](images/filesystem-disks-scheme.png)

在挂载这个磁盘之前，请先在内核中写入分区表并格式化一个分区，做法见[为磁盘分区](filesystem-partitions.md#partition-a-disk)和[格式化分区](filesystem-partitions.md#format-a-partition)。

<a id="which-disk-comes-first"></a>

## 哪个磁盘排在最前

`StorageManager.PrimaryDevice` 是 `Devices` 的第一个条目，管理器让这个列表保持固定的顺序，而不是按磁盘就绪的先后排列，因此主设备不取决于哪个驱动程序先完成。驱动程序找到的磁盘排在最前，按[驱动工具包](drivers.md)在其上找到它们的那个设备的总线和地址排序，这样 SATA 或 NVMe 磁盘（`pci:`）排在 U 盘（`usb:`）之前，U 盘又排在 virtio-blk 磁盘（`virtio:`）之前。随后是内核自己用 `StorageManager.RegisterDevice` 注册的磁盘，按注册顺序排列。CD 这样的只读介质排在最后，因此只要机器上有可以格式化的磁盘，主设备就是这样一个磁盘。

这种顺序有一个需要预先考虑的后果：后到的磁盘会插到它在顺序中应在的位置，而不是排到列表末尾。在已接有 virtio-blk 磁盘时插入的 U 盘会排到它前面，virtio-blk 磁盘的每个分区在 `StorageManager.Partitions` 中都会向后移。这就是[挂载文件系统](filesystem-mount.md)挂载的是一个 `Partition`，而不是该列表中的某个索引的原因。

<a id="disks-that-come-and-go"></a>

## 可随时插拔的磁盘

U 盘，以及位于 PCI Express 热插拔插槽之后的 virtio-blk 磁盘，可以在内核运行时插入和拔出。插入的磁盘会像启动时找到的磁盘一样被注册和扫描，名称取空闲的编号最小的 `usbN` 或 `vblkN`。

磁盘被拔出时，Cosmos 先把建立在它上面的挂载从 `VfsManager.Mounts` 中移除，然后磁盘离开 `Devices` 和 `Partitions`。

此时不会向磁盘刷新任何数据，因为它已无法再接受写入，所以你最后的写入可能会丢失。在拔出写入过的磁盘之前。

> [!WARNING]
> 请先调用 `VfsManager.TryUnmount`。

Cosmos 只能找到通过 `TryMount` 的 `Partition` 重载建立的挂载，也就是[挂载文件系统](filesystem-mount.md)所展示的那个重载。由源字符串建立的挂载并不指向任何磁盘，因此它会留在 `VfsManager.Mounts` 中。

无论哪种情况，仍在该磁盘上打开的文件都会在下一次读写时失败。该调用会抛出驱动程序的 `IOException`，例如 `"USB device detached"`，或者在驱动程序的内存被释放之后抛出 `InvalidOperationException`，所以两者都要捕获。

磁盘接入或移除时，驱动工具包的一个线程会整体替换这两个列表，因此你持有的列表永远不会在你手中发生变化，但再次读取该属性可能得到一个更新的列表。请只读取一次 `Devices` 或 `Partitions`，然后对这份副本进行索引。

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 列出磁盘 | `StorageManager.Devices` |
| 列出分区 | `StorageManager.Partitions` |
| 查询磁盘的分区方案 | `Gpt.IsGpt(disk)`、`Mbr.IsMbr(disk)` |
| 获取主设备 | `StorageManager.PrimaryDevice` |
| 拔出磁盘前卸载 | `VfsManager.TryUnmount(mountPoint)` |
