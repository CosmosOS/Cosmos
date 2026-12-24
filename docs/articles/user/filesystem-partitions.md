# Partitioning and Formatting

A disk fresh from `qemu-img create` holds no partition table, and formatting needs a partition to format. `StorageManager.Partitions` lists the ones already on the disks the kernel found at boot; when there are none, or you want a different layout, `Gpt`, `Mbr` and `PartitionManager` write the partition table itself. They all take an `IBlockDevice`, which `StorageManager.PrimaryDevice` hands you.

Partition and format your kernel's disks from Cosmos, with the calls this page shows, rather than with Parted or fdisk. Cosmos is tested on disks it laid out itself, and a host tool can lay a disk out in ways those tests never cover.

The snippets of this page use the `using`s of [Mounting a Filesystem](filesystem-mount.md), and formatting uses the FAT driver registered there under the name `"fat"`.

## Partition a disk

In the snippets below, `disk` is the `IBlockDevice` to partition, for example `StorageManager.PrimaryDevice`, taken as on the [Disks](filesystem-disks.md) page.

`Gpt.Create` and `Mbr.Create` lay down an empty GPT or MBR table, and the partitions the disk held go with the old table. `PartitionManager.Create` then adds a partition, on whichever scheme the disk carries, so you do not have to branch:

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

`RescanPartitions` is what makes the new partition show up in `StorageManager.Partitions`. Until you call it, the list still describes the old table.

Existing partitions are addressed by a `PartitionLocation`, the start sector and the length rather than an index, so a partition keeps its identity when the table is renumbered:

```csharp
PartitionManager.PartitionLocation where = new(startSector: 2048, sectorCount: 131072);

PartitionManager.Resize(disk, where, newSectorCount: 262144);
PartitionManager.MoveWithData(disk, where, newStartSector: 4096);
PartitionManager.Delete(disk, where);
```

`MoveWithData` copies the contents to the new location before it rewrites the entry. `Resize` and `Delete` only touch the table, so shrinking a partition below the size of its filesystem loses data.

**Every partition index is positional.** Deleting a partition renumbers the entries after it, and `StorageManager.Partitions` renumbers with them, so read the list again after any change rather than holding an index across one.

MBR has four primary slots, and a chain of logical partitions inside an extended one goes past them. `Mbr.TryGetExtendedPartition` finds the extended partition, and `PartitionManager.TryCreateLogical` adds a logical one inside it:

```csharp
if (Mbr.TryGetExtendedPartition(disk, out ulong extendedStart, out ulong extendedCount)
    && PartitionManager.TryCreateLogical(disk, systemId: 0x0C, sectorCount: 65536, out ulong logicalStart))
{
    Console.WriteLine("logical partition at LBA " + logicalStart);
}
```

`Gpt`, `Mbr` and `Ebr` are the lower layer, one type per scheme, for the entries `PartitionManager` does not expose.

## Format a partition

`VfsManager.TryFormat` formats (mkfs) a partition through the VFS. It takes the driver name, the partition and the driver's option type, and every FAT option you leave unset (the cluster size, the number of FAT copies, the reserved sectors) is picked by the formatter from the FAT type and the partition's size:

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

`TryFormat` refuses a partition that is mounted, so unmount it first with `VfsManager.TryUnmount("/mnt")`.

## Summary

| Task | Call |
|---|---|
| Write a partition table | `Gpt.Create(disk)`, `Mbr.Create(disk)` |
| Add, resize, move or delete a partition | `PartitionManager.Create`, `Resize`, `MoveWithData`, `Delete` |
| Pick up a new partition table | `StorageManager.RescanPartitions(disk)` |
| Add a logical partition | `PartitionManager.TryCreateLogical(disk, systemId, sectorCount, out logicalStart)` |
| Format a partition | `VfsManager.TryFormat(name, partition, options)` |
| Unmount | `VfsManager.TryUnmount(mountPoint)` |
