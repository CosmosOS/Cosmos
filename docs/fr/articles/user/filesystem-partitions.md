---
source_hash: 4dae90f6451b50a5a6a86f815d033538c8ca7d85
---
<a id="partitioning-and-formatting"></a>

# Partitionner et formater

Un disque tout juste sorti de `qemu-img create` ne porte aucune table de partitions, et formater demande une partition à formater. `StorageManager.Partitions` liste celles qui existent déjà sur les disques que le noyau a trouvés au démarrage ; quand il n'y en a aucune, ou que vous voulez une autre organisation, `Gpt`, `Mbr` et `PartitionManager` écrivent la table de partitions elle-même. Tous prennent un `IBlockDevice`, que vous fournit `StorageManager.PrimaryDevice`.

Partitionnez et formatez les disques de votre noyau depuis Cosmos, avec les appels que montre cette page, plutôt qu'avec Parted ou fdisk. Cosmos est testé sur des disques qu'il a organisés lui-même, et un outil de l'hôte peut organiser un disque d'une façon que ces tests ne couvrent jamais.

Les extraits de cette page utilisent les `using` de [Monter un système de fichiers](filesystem-mount.md), et le formatage utilise le pilote FAT enregistré sur cette page sous le nom `"fat"`.

<a id="partition-a-disk"></a>

## Partitionner un disque

Dans les extraits ci-dessous, `disk` est l'`IBlockDevice` à partitionner, par exemple `StorageManager.PrimaryDevice`, obtenu comme sur la page [Disques](filesystem-disks.md).

`Gpt.Create` et `Mbr.Create` écrivent une table GPT ou MBR vide, et les partitions que portait le disque disparaissent avec l'ancienne table. `PartitionManager.Create` ajoute ensuite une partition, quel que soit le schéma que porte le disque, si bien que vous n'avez pas à distinguer les cas :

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

C'est `RescanPartitions` qui fait apparaître la nouvelle partition dans `StorageManager.Partitions`. Tant que vous ne l'avez pas appelé, la liste décrit encore l'ancienne table.

Les partitions existantes sont désignées par un `PartitionLocation`, le secteur de début et la longueur plutôt qu'un index, si bien qu'une partition garde son identité quand la table est renumérotée :

```csharp
PartitionManager.PartitionLocation where = new(startSector: 2048, sectorCount: 131072);

PartitionManager.Resize(disk, where, newSectorCount: 262144);
PartitionManager.MoveWithData(disk, where, newStartSector: 4096);
PartitionManager.Delete(disk, where);
```

`MoveWithData` copie le contenu vers le nouvel emplacement avant de réécrire l'entrée. `Resize` et `Delete` ne touchent qu'à la table, si bien que réduire une partition sous la taille de son système de fichiers fait perdre des données.

**Tout index de partition est positionnel.** Supprimer une partition renumérote les entrées qui la suivent, et `StorageManager.Partitions` est renumérotée avec elles : relisez donc la liste après chaque modification plutôt que de garder un index d'un côté à l'autre d'une modification.

Le MBR a quatre emplacements primaires, et une chaîne de partitions logiques dans une partition étendue permet d'aller au-delà. `Mbr.TryGetExtendedPartition` trouve la partition étendue, et `PartitionManager.TryCreateLogical` y ajoute une partition logique :

```csharp
if (Mbr.TryGetExtendedPartition(disk, out ulong extendedStart, out ulong extendedCount)
    && PartitionManager.TryCreateLogical(disk, systemId: 0x0C, sectorCount: 65536, out ulong logicalStart))
{
    Console.WriteLine("logical partition at LBA " + logicalStart);
}
```

`Gpt`, `Mbr` et `Ebr` forment la couche inférieure, un type par schéma, pour les entrées que `PartitionManager` n'expose pas.

<a id="format-a-partition"></a>

## Formater une partition

`VfsManager.TryFormat` formate (mkfs) une partition par le VFS. Il prend le nom du pilote, la partition et le type d'options du pilote, et chaque option FAT que vous laissez vide (la taille de cluster, le nombre de copies de la FAT, les secteurs réservés) est choisie par le formateur à partir du type de FAT et de la taille de la partition :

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

`TryFormat` refuse une partition montée : démontez-la donc d'abord avec `VfsManager.TryUnmount("/mnt")`.

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Écrire une table de partitions | `Gpt.Create(disk)`, `Mbr.Create(disk)` |
| Ajouter, redimensionner, déplacer ou supprimer une partition | `PartitionManager.Create`, `Resize`, `MoveWithData`, `Delete` |
| Prendre en compte une nouvelle table de partitions | `StorageManager.RescanPartitions(disk)` |
| Ajouter une partition logique | `PartitionManager.TryCreateLogical(disk, systemId, sectorCount, out logicalStart)` |
| Formater une partition | `VfsManager.TryFormat(name, partition, options)` |
| Démonter | `VfsManager.TryUnmount(mountPoint)` |
