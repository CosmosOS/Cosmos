---
source_hash: 321ca7ca2cfd3e5d29f49c4e4a8fee4b0fbd1915
---
<a id="mounting-a-filesystem"></a>

# Monter un système de fichiers

Une partition n'est qu'une plage de secteurs tant qu'un pilote de système de fichiers ne la lit pas. Cosmos fournit trois pilotes, chacun dans son espace de noms : FAT (FAT12, FAT16 et FAT32), ext2 et ISO 9660. Votre noyau enregistre ceux qu'il veut sous des noms de son choix, puis monte une partition avec l'un d'eux sur un point de montage.

Voici les `using` sur lesquels s'appuient les extraits ci-dessous :

```csharp
using System.IO;                             // File, Directory, FileStream
using Cosmos.Kernel.HAL.Devices.Storage;     // IBlockDevice
using Cosmos.Kernel.System.FileSystem;       // VfsManager, VfsMount, MountFlags, VfsStatFs
using Cosmos.Kernel.System.FileSystem.Fat;   // FatFileSystemType, FatFormatOptions, FatType
using Cosmos.Kernel.System.Storage;          // StorageManager, Partition
```

<a id="register-a-filesystem-driver-and-mount-it"></a>

## Enregistrer un pilote de système de fichiers et le monter

Enregistrez le pilote FAT, puis montez la première partition sur `/mnt`. Ceci va dans le `BeforeRun()` de votre noyau :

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

`RegisterFileSystem` et `TryMount` renvoient `false` quand ils refusent, au lieu de lever une exception. `RegisterFileSystem` refuse un nom déjà enregistré, et `TryMount` une partition sur laquelle le pilote FAT ne trouve aucun volume. Si c'est la lecture du disque qui échoue, l'appel lève quand même l'exception du pilote du disque.

L'extrait vérifie `Count` parce que `Partitions` peut être vide. La liste contient les partitions trouvées dans la table de partitions d'un disque, un volume FAT formaté directement sur un disque, et un CD présent dans un lecteur. Un disque vierge n'y ajoute rien, et elle est vide aussi quand votre noyau est compilé sans le stockage.

Sur x64, `cosmos run` démarre votre noyau depuis un CD, et ce CD figure aussi dans la liste. Quand aucun de vos disques n'a de partition, la première entrée est ce CD : le pilote FAT n'y trouve aucun volume, et `TryMount` renvoie `false`.

`StorageManager.GetPartitions(device)` donne les partitions d'un seul disque, numérotées comme un utilisateur les numérote, alors que `Partitions` est la liste à plat de tous les disques.

`TryMount` accepte aussi la source sous forme de chaîne, comme dans `VfsManager.TryMount("fat", "0", ...)`, que chaque pilote lit à sa façon : le pilote FAT la lit comme un index dans `StorageManager.Partitions`.

<!-- screenshot: console du noyau juste après le démarrage, avec la ligne "Mounted fat partition 0 at /mnt" -->
![Montage](images/filesystem-mount.png)

À partir de là, tout ce qui se trouve sous `/mnt` est servi par le pilote FAT.

> [!NOTE]
> La racine, `/`, n'est pas un volume. Elle existe même quand rien n'est monté, et l'énumérer liste les points de montage et `/tmp`, mais y créer un fichier directement échoue avec `IOException` (système de fichiers en lecture seule), puisqu'aucun pilote ne s'y trouve pour stocker le fichier. Créez les fichiers sous un point de montage comme `/mnt`, ou dans `/tmp`, que Cosmos garde en RAM pour les [fichiers temporaires](filesystem-files.md#temporary-files).

<a id="try-it-on-a-ram-disk"></a>

## Essayer sur un disque RAM

Pour des essais rapides, vous n'avez même pas besoin d'image disque. Un périphérique bloc est tout ce qui implémente `IBlockDevice`, et un périphérique adossé à un tableau tient en quelques lignes :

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

Le pilote FAT prend un tel périphérique dans son constructeur. Enregistrez-le comme d'habitude et passez une `source` vide, puisqu'un pilote qui tient déjà son périphérique n'a rien à chercher, puis formatez le périphérique et montez-le :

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

## Lister les volumes montés

`VfsManager.Mounts` est la table des montages. Chaque entrée donne le nom sous lequel le pilote a été enregistré, la source depuis laquelle il a été monté et le point de montage :

```csharp
foreach (VfsMount m in VfsManager.Mounts)
{
    Console.WriteLine(m.MountPoint + " -> " + m.Name + " (source " + m.Source + ")");
}
```

<!-- screenshot: sortie console de la boucle sur la table des montages, par exemple "/mnt -> fat (source 0)" -->
![Montages](images/filesystem-mounts.png)

<a id="check-free-space"></a>

## Vérifier l'espace libre

`VfsManager.TryStatFs` rapporte le décompte des blocs d'un montage. L'espace libre est le nombre de blocs disponibles multiplié par la taille de bloc :

```csharp
if (VfsManager.TryStatFs("/mnt", out VfsStatFs stats))
{
    ulong freeBytes = stats.AvailableBlocks * stats.BlockSize;
    ulong totalBytes = stats.Blocks * stats.BlockSize;
    Console.WriteLine(freeBytes + " of " + totalBytes + " bytes free");
}
```

> [!NOTE]
> Un montage ISO 9660 rapporte sa taille sans aucun bloc libre, puisque rien ne peut y être écrit.

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Enregistrer un pilote de système de fichiers | `VfsManager.RegisterFileSystem(name, driver)` |
| Monter une partition | `VfsManager.TryMount(name, partition, flags, mountPoint, out mount)` |
| Lister les partitions d'un disque | `StorageManager.GetPartitions(device)` |
| Monter un périphérique que tient le pilote | `VfsManager.TryMount(name, "", flags, mountPoint, out mount)` |
| Lister les montages | `VfsManager.Mounts` |
| Lire l'espace libre | `VfsManager.TryStatFs(mountPoint, out stats)` |
