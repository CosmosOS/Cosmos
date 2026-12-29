# File system

In this article, we will discuss disks and files on Cosmos: giving your kernel a disk, mounting a filesystem on it, reading CD-ROMs and ISO images, partitioning and formatting a disk, and working with files once a volume is mounted.

Reading and writing files needs no Cosmos-specific API. Cosmos runs the standard .NET `System.IO` unmodified (`File`, `Directory`, `FileStream`, `StreamReader`, `FileInfo` and the rest). The Cosmos part is the step before: your kernel registers a filesystem driver and mounts a volume at a Unix-style path such as `/mnt`, and from then on every path under `/mnt` is served by that driver.

The main differences if you come from Gen2:

| | Gen2 | Gen3 |
|---|---|---|
| Paths | DOS drive letters (`0:\file.txt`) | Unix paths (`/mnt/file.txt`) |
| Setup | `CosmosVFS` + `VFSManager.RegisterVFS` | `VfsManager.RegisterFileSystem` + `VfsManager.TryMount` |
| API surface | Plugged subset of `System.IO` | Full `System.IO` (streams, enumeration patterns, `FileInfo`, ...) |
| `File.Move` | Not plugged (copy + delete) | Works, and can overwrite an existing destination |
| Filesystems | FAT32 (FAT12/16 partial), ISO 9660 | FAT12/16/32, ext2, ISO 9660 with Rock Ridge (read-only) |
| Files on the ISO | An `isoFiles` folder in the project | The same `isoFiles` folder, plus `CosmosIsoFile` items ([Ship files on the boot ISO](filesystem-iso.md#ship-files-on-the-boot-iso)) |

Each step from a disk to your files has a page of its own:

- [Disks](filesystem-disks.md) gives your kernel its disks.
- [Mounting a Filesystem](filesystem-mount.md) registers a filesystem driver and mounts a partition, or a RAM disk.
- [CD-ROMs and ISO Images](filesystem-iso.md) reads an ISO 9660 volume, from a CD drive or from an image, and ships files on your kernel's boot ISO.
- [Partitioning and Formatting](filesystem-partitions.md) writes a partition table on a disk and formats a partition.
- [Working with Files](filesystem-files.md) lists, reads, writes, copies, moves and deletes files through `System.IO`.
- [Compressed Files](filesystem-compression.md) reads gzip, zlib, DEFLATE and Brotli data.

**Try this in a virtual machine first.** Partitioning and formatting write straight to the disk, with nothing to confirm and nothing to undo, so on real hardware a wrong sector offset destroys whatever the disk held. `cosmos run` gives QEMU a disk image you can throw away, and a VMware or VirtualBox virtual disk is just as disposable.

> [!CAUTION]
> Please do **not** try this on actual hardware! It may cause **IRREPARABLE DAMAGE** to your data. Use a virtual machine (QEMU via `cosmos run`, VMware, VirtualBox, …).

If you find bugs or something abnormal, please [submit an issue](https://github.com/CosmosOS/Cosmos/issues/new/choose) on our repository.

## Current limitations

Symbolic links cannot be created: `File.CreateSymbolicLink` is refused as "Operation not permitted", which .NET throws as `UnauthorizedAccessException`. The ext2 and ISO 9660 drivers do follow the symbolic links their volumes already hold, but a link's target cannot be read back: `FileSystemInfo.LinkTarget` is null.

Time stamps cannot be set either: `File.SetLastWriteTime` and its siblings are accepted and change nothing. Reading them depends on the volume: the ext2 and ISO 9660 drivers report the ones their volumes hold, and a file in `/tmp` the time it was last written, while the FAT driver neither stores nor reads them, so every file on a FAT volume reports the Unix epoch, 1970-01-01.

## How it works

A call such as `File.ReadAllText("/mnt/notes.txt")` crosses four layers on its way to the disk.

It starts in the standard .NET classes: `File`, `Directory`, `FileStream`. They are the ones .NET ships, unchanged. Underneath, they ask the operating system to open, read and write files, with the same requests .NET makes on Linux. Cosmos answers those requests with [plugs](../dev/plugs.md), which pass them on to `VfsManager`.

`VfsManager` keeps the list of mounted volumes. It finds the mount a path falls under, so `/mnt/notes.txt` goes to the volume mounted at `/mnt`, and hands the request to that volume's filesystem driver. Since it knows which mounts are read-only, a write under one of them is refused before the driver is asked.

The filesystem driver knows how a volume stores its files and directories, in the FAT, ext2 or ISO 9660 format. It turns the request into reads and writes of the disk's blocks.

> [!NOTE]
> A filesystem driver of your own implements `IVfsFileSystemType` and is registered with `VfsManager.RegisterFileSystem`, like the shipped ones.

The disk is an `IBlockDevice`: it reads and writes numbered blocks and has no notion of a file. It is either a disk a storage driver found, listed in `StorageManager.Devices`, or a device your kernel built, such as the [RAM disk](filesystem-mount.md#try-it-on-a-ram-disk).

From your call down to the disk, the layers stack like this:

```
File / Directory / FileStream     (standard .NET, unchanged)
        │
VfsManager                        (which mounted volume a path belongs to)
        │
IVfsFileSystemType                (a filesystem driver: FAT, ext2, ISO 9660, or your own)
        │
IBlockDevice                      (a disk a storage driver found, or a RAM disk)
```
