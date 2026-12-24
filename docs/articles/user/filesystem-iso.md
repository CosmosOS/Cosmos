# CD-ROMs and ISO Images

CD drives have mostly disappeared from our computers, but their filesystem lives on: operating systems are still downloaded as `.iso` images, and `cosmos build` packs your own kernel into one. ISO 9660 lets your kernel read such a volume, whether it sits on a CD, on a USB stick an image was written to, or in memory.

## Read a CD-ROM or an ISO image

On its own, the standard only knows upper-case names that end in a version number, such as `HELLO.TXT;1`. That is why images made on Unix systems usually carry the [Rock Ridge](https://en.wikipedia.org/wiki/Rock_Ridge) extension, and the one `cosmos build` makes does: Rock Ridge gives each file its real name, `hello.txt`, along with its Unix permissions, its time stamps and its symbolic links, and the driver reads all of them when the volume has it. On a volume without Rock Ridge, a file shows up under its plain identifier without the version (`README`, `FILE.TXT`), and you can type that name in any case, because the standard allows only upper case there.

> [!NOTE]
> The driver does not read [Joliet](https://en.wikipedia.org/wiki/Joliet_%28file_system%29), the long names Windows tools add, so a volume that has only Joliet shows its plain identifiers too.

An ISO 9660 volume mounts the way a FAT one does: from a partition, or from a device you hand to the driver's constructor.

In the snippet below, `cdrom` is the `IBlockDevice` that holds the volume. How to find the CD drive among the disks comes right after it. The snippet hands the device to the constructor, mounts the volume at `/cd` and reads a few files from it:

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

<!-- screenshot: console showing "True", then each file of /cd/docs with its size -->
![ISO 9660 Volume](images/filesystem-iso-read.png)

Most often the volume is in a CD drive. Cosmos lists the drive in `StorageManager.Devices` as `cdrom0`, on two conditions. The drive has to sit behind a SATA controller in AHCI mode. And a disc has to be in it at boot: a drive that was empty at boot does not appear, even if you insert a disc later.

What tells a CD drive apart from a disk in that list is one more interface the drive implements: `IRemovableMedia`, with the properties `IsReadOnly`, `IsRemovable` and `HasMedia`.

> [!NOTE]
> `IRemovableMedia` is still experimental. It is marked `[Experimental("COSMOS0003")]`, so the build fails with that id until your kernel's `.csproj` accepts it with `<NoWarn>$(NoWarn);COSMOS0003</NoWarn>`.

The loop below walks the list and keeps the first CD drive it finds:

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

Cosmos does not look for a partition table on a CD. An ISO 9660 volume takes up the whole disc, so Cosmos lists the disc as a single partition in `StorageManager.Partitions`.

That partition comes after the partitions of every disk you can write to, as [Which disk comes first](filesystem-disks.md#which-disk-comes-first) explains. On x64, where `cosmos run` boots from a CD, the boot CD is therefore the last entry of `Partitions`. When no disk has a partition, it is also the first.

The volume is read-only, whatever flags you mount it with. `VfsMount.IsReadOnly` is true and `VfsMount.Flags` contains `MountFlags.ReadOnly`. `FileInfo.IsReadOnly` is true for every file. Every write fails with an `IOException` ("Read-only file system"), as it does on Linux.

The driver does not read everything a disc can hold. A file stored in several pieces is not listed, and that is how ISO 9660 stores a file larger than 4 GiB. On a multi-session disc, only the first session is read. UDF, the format that followed ISO 9660 on DVDs and Blu-ray discs, is not read. The [El Torito](https://en.wikipedia.org/wiki/El_Torito_%28CD-ROM_standard%29) boot catalog, which makes a CD bootable, is not interpreted: when the disc lists it, it shows up as one more file.

> [!WARNING]
> The CD drive itself has to be behind a SATA controller in AHCI mode ([The storage drivers](drivers.md#the-storage-drivers)). A drive behind a USB, virtio-scsi or IDE controller is not listed in `StorageManager.Devices` yet.

In QEMU, `cosmos run` attaches the boot CD to an AHCI controller on x64, so your kernel can read its own boot CD. On arm64 it attaches it through virtio-scsi, and your kernel cannot read it. In VMware, put the virtual CD drive on the SATA controller rather than the IDE one.

Where the drive is out of reach, your kernel can read an image instead: from RAM, from a disk partition the image was written into, or from a USB stick the image was written to. Pass the whole stick to the constructor, as `new Iso9660FileSystemType(stick)`.

## Ship files on the boot ISO

Since a kernel can read its boot CD, the ISO is also a handy place for the files it needs at run time: a configuration file, a font, a picture. There are two ways to put files on it, and you can use both in the same project: a folder whose whole content is copied, and items in the `.csproj` that each add one file.

The first way is the `isoFiles` folder, as in Gen2. Create it next to your kernel's `.csproj`: everything in it goes to the root of the ISO, subfolders included. So `isoFiles/data/config.txt` becomes `/data/config.txt` on the ISO. The `CosmosIsoFilesDirectory` property names another folder to use instead. Whatever the folder holds is left out of the compilation, so a `.cs` file in it is shipped as a file rather than built into the kernel.

The second way is a `CosmosIsoFile` item in the `.csproj`, for a file that lives outside that folder or that should have another name on the ISO. Its `IsoPath` metadata is the file's path on the ISO. An `IsoPath` ending in `/` names a folder and keeps the file's own name, and a file without `IsoPath` goes to the root:

```xml
<ItemGroup>
  <CosmosIsoFile Include="../assets/logo.bmp" IsoPath="images/logo.bmp" />
  <CosmosIsoFile Include="../assets/readme.txt" IsoPath="docs/" />
</ItemGroup>
```

The build stops with an error rather than write a broken ISO. It refuses a file that would land under `/boot` or `/EFI`, since those hold the kernel and the bootloader the SDK writes. It refuses an `IsoPath` with a `.` or `..` segment, since `..` could climb out of the ISO's root. And it refuses two files with the same path, compared without case, since on a Windows host the second copy would overwrite the first.

> [!NOTE]
> The ISO's build cache covers the files and their paths, so adding, changing, renaming or removing one rebuilds the ISO without compiling the kernel again.

On the disc the files keep their names, case and spaces included, because Rock Ridge carries them. The kernel reads them back once it has mounted the boot CD, found as in the previous section:

```csharp
using Cosmos.Kernel.System.FileSystem;           // VfsManager, MountFlags
using Cosmos.Kernel.System.FileSystem.Iso9660;   // Iso9660FileSystemType

VfsManager.RegisterFileSystem("bootcd", new Iso9660FileSystemType(cdrom));
VfsManager.TryMount("bootcd", "", MountFlags.None, "/cdrom", out _);
string config = File.ReadAllText("/cdrom/data/config.txt");
```

That read needs the boot drive to be a block device, which it is behind an AHCI controller. Where it is not, as on an arm64 machine booting from virtio-scsi, the files are on the disc but the kernel cannot reach them yet.

## Summary

| Task | Call |
|---|---|
| Read an ISO 9660 volume | `new Iso9660FileSystemType(cdrom)`, mounted with `VfsManager.TryMount(name, "", flags, mountPoint, out mount)` |
| Find the CD drive | `device is IRemovableMedia { IsReadOnly: true }` |
| Ship a file on the boot ISO | An `isoFiles` folder, or a `CosmosIsoFile` item in the `.csproj` |
