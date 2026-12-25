---
source_hash: 2b3f102a821638ddd62c580237f95cf691522abb
---
<a id="disks"></a>

# Disques

Avant de pouvoir lire un fichier, votre noyau a besoin d'un disque. Cette page explique comment le noyau trouve ses disques, les noms qu'il leur donne, l'ordre dans lequel il les liste, et les disques branchés ou retirés pendant qu'il tourne.

<a id="enable-storage-in-your-kernel"></a>

## Activer le stockage dans votre noyau

Vous n'avez pas à chercher les disques vous-même : Cosmos les trouve pendant le démarrage. Quand votre `BeforeRun()` s'exécute, `StorageManager` tient deux listes prêtes. `StorageManager.Devices` contient les disques. `StorageManager.Partitions` contient leurs partitions, lues dans la table de partitions MBR ou GPT de chaque disque.

Chaque disque porte un nom qui indique son type. C'est le nom que le journal de démarrage affiche et que `IBlockDevice.Name` renvoie :

| Disque | Noms | L'attacher dans QEMU avec |
|---|---|---|
| Un disque SATA, derrière un contrôleur AHCI | `sata0`, `sata1`, ... | `cosmos run --disk disk.img` |
| Un namespace NVMe | `nvme0n1`, ... | `cosmos run --disk disk.img,nvme` |
| Un disque virtio-blk | `vblk0`, ... | `cosmos run --disk disk.img,virtio-blk` (ou `virtio-blk-mmio` sur arm64) |
| Une clé USB | `usb0`, `usb1`, ... | `cosmos run --disk disk.img,usb` |
| Un lecteur de CD-ROM, derrière un contrôleur AHCI | `cdrom0`, ... | Rien : sur x64, `cosmos run` démarre depuis un tel lecteur |

Pour donner des disques à votre noyau dans QEMU, créez une image par lecteur et passez chacune à `cosmos run` avec son type, pris dans le tableau ci-dessus (une image sans type est un disque SATA) :

```console
$ qemu-img create disk.img 64M
$ qemu-img create stick.img 64M
$ cosmos run --disk disk.img --disk stick.img,usb
```

Une image tout juste sortie de `qemu-img create` est vierge : elle ne porte ni table de partitions ni système de fichiers, si bien que le noyau liste le disque mais n'y trouve aucune partition. Vous pouvez le constater depuis votre noyau. L'extrait ci-dessous prend le premier disque, `StorageManager.PrimaryDevice`, et affiche la table de partitions qu'il porte :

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

<!-- screenshot: console affichant "No partition table", la réponse pour un disque vierge -->
![Schéma de partitionnement](images/filesystem-disks-scheme.png)

Avant de pouvoir monter le disque, écrivez une table et formatez une partition depuis votre noyau, comme le montrent [Partitionner un disque](filesystem-partitions.md#partition-a-disk) et [Formater une partition](filesystem-partitions.md#format-a-partition).

<a id="which-disk-comes-first"></a>

## Quel disque vient en premier

`StorageManager.PrimaryDevice` est la première entrée de `Devices`, et le gestionnaire tient cette liste dans un ordre fixe plutôt que dans l'ordre d'arrivée des disques, si bien que le périphérique principal ne dépend pas du pilote qui a fini le premier. Les disques trouvés par les pilotes viennent d'abord, classés selon le bus et l'adresse du périphérique sur lequel le [kit de pilotes](drivers.md) les a trouvés, ce qui place un disque SATA ou NVMe (`pci:`) avant une clé USB (`usb:`) et une clé USB avant un disque virtio-blk (`virtio:`). Les disques que votre noyau a enregistrés lui-même avec `StorageManager.RegisterDevice` suivent, dans l'ordre où il les a enregistrés. Les supports en lecture seule comme un CD viennent en dernier, si bien que le périphérique principal est un disque que vous pouvez formater dès que la machine en a un.

Cet ordre a une conséquence à prévoir : un disque qui arrive plus tard prend sa place dans cet ordre, et non la fin de la liste. Une clé USB branchée alors qu'un disque virtio-blk est attaché passe devant lui, et chaque partition du disque virtio-blk recule dans `StorageManager.Partitions`. C'est pourquoi [Monter un système de fichiers](filesystem-mount.md) monte une `Partition` plutôt qu'un index dans cette liste.

<a id="disks-that-come-and-go"></a>

## Les disques qui vont et viennent

Les clés USB, ainsi que les disques virtio-blk derrière un emplacement de branchement à chaud PCI Express, peuvent être branchés et retirés pendant que le noyau tourne. Un disque branché est enregistré et analysé comme un disque trouvé au démarrage, sous le plus petit nom `usbN` ou `vblkN` libre.

Quand un disque est retiré, Cosmos enlève de `VfsManager.Mounts` les montages faits dessus, puis le disque quitte `Devices` et `Partitions`.

Rien n'est vidé sur le disque à ce moment-là, puisqu'il ne peut plus recevoir d'écriture : vos dernières écritures peuvent donc être perdues.

> [!WARNING]
> Appelez `VfsManager.TryUnmount` avant de retirer un disque sur lequel vous avez écrit.

Cosmos ne retrouve que les montages faits avec la surcharge `Partition` de `TryMount`, celle que montre [Monter un système de fichiers](filesystem-mount.md). Un montage fait à partir d'une chaîne source ne désigne aucun disque, si bien qu'il reste dans `VfsManager.Mounts`.

Dans les deux cas, un fichier encore ouvert sur le disque échoue à sa prochaine lecture ou écriture. L'appel lève l'`IOException` du pilote, par exemple `"USB device detached"`, ou une `InvalidOperationException` une fois la mémoire du pilote libérée. Interceptez donc les deux.

Quand un disque arrive ou s'en va, un thread du kit de pilotes remplace les deux listes en entier : une liste que vous tenez ne change donc jamais sous vos yeux, mais relire la propriété peut en donner une plus récente. Lisez `Devices` ou `Partitions` une seule fois et indexez cette copie.

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Lister les disques | `StorageManager.Devices` |
| Lister les partitions | `StorageManager.Partitions` |
| Trouver le schéma de partitionnement du disque | `Gpt.IsGpt(disk)`, `Mbr.IsMbr(disk)` |
| Obtenir le périphérique principal | `StorageManager.PrimaryDevice` |
| Démonter avant de retirer un disque | `VfsManager.TryUnmount(mountPoint)` |
