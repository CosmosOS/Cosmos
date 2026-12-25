# Disks

Before it can read a file, your kernel needs a disk. This page covers how the kernel finds its disks, the names it gives them, the order it lists them in, and the disks plugged in or pulled out while it runs.

## Enable storage in your kernel

You do not have to look for the disks yourself: Cosmos finds them during boot. By the time your `BeforeRun()` runs, `StorageManager` holds two lists. `StorageManager.Devices` lists the disks. `StorageManager.Partitions` lists their partitions, read from each disk's MBR or GPT partition table.

Every disk has a name that tells its kind. It is the name the boot log prints and `IBlockDevice.Name` returns:

| Disk | Names | Attach one in QEMU with |
|---|---|---|
| A SATA disk, behind an AHCI controller | `sata0`, `sata1`, ... | `cosmos run --disk disk.img` |
| An NVMe namespace | `nvme0n1`, ... | `cosmos run --disk disk.img,nvme` |
| A virtio-blk disk | `vblk0`, ... | `cosmos run --disk disk.img,virtio-blk` (or `virtio-blk-mmio` on arm64) |
| A USB stick | `usb0`, `usb1`, ... | `cosmos run --disk disk.img,usb` |
| A CD-ROM drive, behind an AHCI controller | `cdrom0`, ... | Nothing: on x64, `cosmos run` boots from one |

To give your kernel disks in QEMU, create an image per drive and pass each one to `cosmos run` with its kind from the table above (a bare image is a SATA disk):

```console
$ qemu-img create disk.img 64M
$ qemu-img create stick.img 64M
$ cosmos run --disk disk.img --disk stick.img,usb
```

An image fresh from `qemu-img create` is blank: it carries no partition table and no filesystem, so the kernel lists the disk but finds no partition on it. You can see it from your kernel. The snippet below takes the first disk, `StorageManager.PrimaryDevice`, and prints which partition table it carries:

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

<!-- screenshot: console showing "No partition table", the answer for a blank disk -->
![Partition Scheme](images/filesystem-disks-scheme.png)

Before you can mount the disk, lay a table down and format a partition from your kernel, as [Partition a disk](filesystem-partitions.md#partition-a-disk) and [Format a partition](filesystem-partitions.md#format-a-partition) show.

## Which disk comes first

`StorageManager.PrimaryDevice` is the first entry of `Devices`, and the manager keeps that list in a fixed order rather than in the order the disks came up, so the primary device does not depend on which driver finished first. Disks the drivers found come first, ordered by the bus and address of the device the [driver kit](drivers.md) found them on, which puts a SATA or NVMe disk (`pci:`) before a USB stick (`usb:`) and a USB stick before a virtio-blk disk (`virtio:`). Disks your kernel registered itself with `StorageManager.RegisterDevice` follow, in the order it registered them. Read-only media such as a CD come last, so the primary device is a disk you can format whenever the machine has one.

The order has one consequence to plan for: a disk that arrives later takes its place in that order, not the end of the list. A USB stick plugged in while a virtio-blk disk is attached goes ahead of it, and every partition of the virtio-blk disk moves down in `StorageManager.Partitions`. That is why [Mounting a Filesystem](filesystem-mount.md) mounts a `Partition` rather than an index into that list.

## Disks that come and go

USB sticks, and virtio-blk disks behind a PCI Express hot-plug slot, can be plugged in and pulled out while the kernel runs. A disk plugged in is registered and scanned like one found at boot, under the lowest `usbN` or `vblkN` name that is free.

When a disk is pulled out, Cosmos removes the mounts made on it from `VfsManager.Mounts`, then the disk leaves `Devices` and `Partitions`.

Nothing is flushed at that point, since the disk can take no more writes, so your last writes may be lost.

> [!WARNING]
> Call `VfsManager.TryUnmount` before you pull out a disk you wrote to.

Cosmos only finds the mounts made with the `Partition` overload of `TryMount`, the one [Mounting a Filesystem](filesystem-mount.md) shows. A mount made from a source string names no disk, so it stays in `VfsManager.Mounts`.

Either way, a file still open on the disk fails its next read or write. The call throws the driver's `IOException`, such as `"USB device detached"`, or an `InvalidOperationException` once the driver's memory has been freed, so catch both.

When a disk comes or goes, a driver kit thread replaces both lists whole, so a list you hold never changes under you, but reading the property again may give a newer one. Read `Devices` or `Partitions` once and index that copy.

## Summary

| Task | Call |
|---|---|
| List the disks | `StorageManager.Devices` |
| List the partitions | `StorageManager.Partitions` |
| Find the disk's partition scheme | `Gpt.IsGpt(disk)`, `Mbr.IsMbr(disk)` |
| Get the primary disk | `StorageManager.PrimaryDevice` |
| Unmount before pulling a disk out | `VfsManager.TryUnmount(mountPoint)` |
