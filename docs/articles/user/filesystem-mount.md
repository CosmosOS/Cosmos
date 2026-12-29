# Mounting a Filesystem

A partition is a range of sectors until a filesystem driver reads it. Cosmos ships three drivers, one namespace each: FAT (FAT12, FAT16 and FAT32), ext2, and ISO 9660. Your kernel registers the ones it wants under names of its choice, then mounts a partition with one of them at a mount point.

These are the `using`s the snippets below rely on:

```csharp
using System.IO;                             // File, Directory, FileStream
using Cosmos.Kernel.HAL.Devices.Storage;     // IBlockDevice
using Cosmos.Kernel.System.FileSystem;       // VfsManager, VfsMount, MountFlags, VfsStatFs
using Cosmos.Kernel.System.FileSystem.Fat;   // FatFileSystemType, FatFormatOptions, FatType
using Cosmos.Kernel.System.Storage;          // StorageManager, Partition
```

## Register a filesystem driver and mount it

Register the FAT driver, then mount the first partition at `/mnt`. This goes in your kernel's `BeforeRun()`:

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

`RegisterFileSystem` and `TryMount` return `false` when they refuse, instead of throwing. `RegisterFileSystem` refuses a name that is already registered, and `TryMount` a partition the FAT driver finds no volume on. If the disk itself fails to read, the call still throws the disk driver's exception.

The snippet checks `Count` because `Partitions` can be empty. The list holds the partitions found in a disk's partition table, a FAT volume formatted straight onto a disk, and a CD in a drive. A blank disk adds nothing to it, and it is empty too when your kernel is built without storage.

On x64, `cosmos run` boots your kernel from a CD, and that CD is in the list too. When none of your disks has a partition, the first entry is that CD: the FAT driver finds no volume on it, and `TryMount` returns `false`.

`StorageManager.GetPartitions(device)` gives the partitions of one disk, numbered the way a user numbers them, where `Partitions` is the flat list across every disk.

`TryMount` also takes the source as a string, as in `VfsManager.TryMount("fat", "0", ...)`, which each driver reads its own way: the FAT driver reads it as an index into `StorageManager.Partitions`.

<!-- screenshot: kernel console right after boot showing the "Mounted fat partition 0 at /mnt" line -->
![Mount](images/filesystem-mount.png)

From this point on, everything under `/mnt` is served by the FAT driver.

> [!NOTE]
> The root, `/`, is not a volume. It exists with nothing mounted, and enumerating it lists the mount points and `/tmp`, but creating a file directly in it fails with `IOException` (read-only file system), since no driver sits there to store the file. Create files under a mount point such as `/mnt`, or in `/tmp`, which Cosmos keeps in RAM for [temporary files](filesystem-files.md#temporary-files).

## Try it on a RAM disk

For quick experiments you do not need a disk image at all. A block device is anything that implements `IBlockDevice`, and one backed by an array fits in a few lines:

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

The FAT driver takes such a device in its constructor. Register it as usual and pass an empty `source`, since a driver that already holds its device has nothing to look up, then format the device and mount it:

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

## List mounted volumes

`VfsManager.Mounts` is the mount table. Each entry gives the name the driver was registered under, the source it was mounted from and the mount point:

```csharp
foreach (VfsMount m in VfsManager.Mounts)
{
    Console.WriteLine(m.MountPoint + " -> " + m.Name + " (source " + m.Source + ")");
}
```

<!-- screenshot: console output of the mount-table loop, e.g. "/mnt -> fat (source 0)" -->
![Mounts](images/filesystem-mounts.png)

## Check free space

`VfsManager.TryStatFs` reports a mount's block accounting. Free space is the available block count times the block size:

```csharp
if (VfsManager.TryStatFs("/mnt", out VfsStatFs stats))
{
    ulong freeBytes = stats.AvailableBlocks * stats.BlockSize;
    ulong totalBytes = stats.Blocks * stats.BlockSize;
    Console.WriteLine(freeBytes + " of " + totalBytes + " bytes free");
}
```

> [!NOTE]
> An ISO 9660 mount reports its size with no free blocks at all, since nothing can be written to it.

## Summary

| Task | Call |
|---|---|
| Register a filesystem driver | `VfsManager.RegisterFileSystem(name, driver)` |
| Mount a partition | `VfsManager.TryMount(name, partition, flags, mountPoint, out mount)` |
| List the partitions of one disk | `StorageManager.GetPartitions(device)` |
| Mount a device the driver holds | `VfsManager.TryMount(name, "", flags, mountPoint, out mount)` |
| List the mounts | `VfsManager.Mounts` |
| Read the free space | `VfsManager.TryStatFs(mountPoint, out stats)` |
