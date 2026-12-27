---
source_hash: e417502b6489c1d4074b4487eb2021db1b7e0946
---
<a id="file-system"></a>

# Système de fichiers

Dans cet article, nous verrons les disques et les fichiers sur Cosmos : donner un disque à votre noyau, y monter un système de fichiers, lire des CD-ROM et des images ISO, partitionner et formater un disque, et manipuler des fichiers une fois un volume monté.

Lire et écrire des fichiers ne demande aucune API propre à Cosmos. Cosmos exécute sans modification le `System.IO` standard de .NET (`File`, `Directory`, `FileStream`, `StreamReader`, `FileInfo` et le reste). La part de Cosmos est l'étape d'avant : votre noyau enregistre un pilote de système de fichiers et monte un volume sur un chemin de style Unix comme `/mnt`, et dès lors chaque chemin sous `/mnt` est servi par ce pilote.

Les principales différences si vous venez de Gen2 :

| | Gen2 | Gen3 |
|---|---|---|
| Chemins | Lettres de lecteur DOS (`0:\file.txt`) | Chemins Unix (`/mnt/file.txt`) |
| Mise en place | `CosmosVFS` + `VFSManager.RegisterVFS` | `VfsManager.RegisterFileSystem` + `VfsManager.TryMount` |
| Surface d'API | Sous-ensemble de `System.IO` remplacé par des plugs | `System.IO` complet (flux, motifs d'énumération, `FileInfo`, ...) |
| `File.Move` | Sans plug (copie + suppression) | Fonctionne, et peut écraser une destination existante |
| Systèmes de fichiers | FAT32 (FAT12/16 en partie), ISO 9660 | FAT12/16/32, ext2, ISO 9660 avec Rock Ridge (lecture seule) |
| Fichiers sur l'ISO | Un dossier `isoFiles` dans le projet | Le même dossier `isoFiles`, plus des éléments `CosmosIsoFile` ([Livrer des fichiers sur l'ISO de démarrage](filesystem-iso.md#ship-files-on-the-boot-iso)) |

Chaque étape, du disque jusqu'à vos fichiers, a sa propre page :

- [Disques](filesystem-disks.md) donne ses disques à votre noyau.
- [Monter un système de fichiers](filesystem-mount.md) enregistre un pilote de système de fichiers et monte une partition, ou un disque RAM.
- [CD-ROM et images ISO](filesystem-iso.md) lit un volume ISO 9660, depuis un lecteur de CD ou depuis une image, et livre des fichiers sur l'ISO de démarrage de votre noyau.
- [Partitionner et formater](filesystem-partitions.md) écrit une table de partitions sur un disque et formate une partition.
- [Manipuler des fichiers](filesystem-files.md) liste, lit, écrit, copie, déplace et supprime des fichiers avec `System.IO`.
- [Fichiers compressés](filesystem-compression.md) lit des données gzip, zlib, DEFLATE et Brotli.

**Essayez d'abord dans une machine virtuelle.** Partitionner et formater écrivent directement sur le disque, sans rien à confirmer ni rien à annuler, si bien que sur du vrai matériel un décalage en secteurs erroné détruit tout ce que contenait le disque. `cosmos run` donne à QEMU une image disque que vous pouvez jeter, et un disque virtuel VMware ou VirtualBox est tout aussi jetable.

> [!CAUTION]
> N'essayez **pas** ceci sur du vrai matériel ! Cela peut causer des **DOMMAGES IRRÉPARABLES** à vos données. Utilisez une machine virtuelle (QEMU via `cosmos run`, VMware, VirtualBox, …).

Si vous trouvez des bugs ou quelque chose d'anormal, merci de [soumettre une issue](https://github.com/CosmosOS/Cosmos/issues/new/choose) sur notre dépôt.

<a id="current-limitations"></a>

## Limitations actuelles

Les liens symboliques ne peuvent pas être créés : `File.CreateSymbolicLink` est refusé avec « Operation not permitted », que .NET lève sous forme d'`UnauthorizedAccessException`. Les pilotes ext2 et ISO 9660 suivent bien les liens symboliques que portent déjà leurs volumes, mais la cible d'un lien ne peut pas être relue : `FileSystemInfo.LinkTarget` vaut null.

Les horodatages ne peuvent pas non plus être définis : `File.SetLastWriteTime` et ses semblables sont acceptés et ne changent rien. Leur lecture dépend du volume : les pilotes ext2 et ISO 9660 rapportent ceux que portent leurs volumes, et un fichier de `/tmp` l'heure de sa dernière écriture, alors que le pilote FAT ne les stocke ni ne les lit, si bien que chaque fichier d'un volume FAT rapporte l'époque Unix, le 1970-01-01.

<a id="how-it-works"></a>

## Fonctionnement

Un appel comme `File.ReadAllText("/mnt/notes.txt")` traverse quatre couches avant d'atteindre le disque.

Il part des classes .NET standard : `File`, `Directory`, `FileStream`. Ce sont celles que .NET fournit, sans modification. En dessous, elles demandent au système d'exploitation d'ouvrir, de lire et d'écrire des fichiers, avec les mêmes requêtes que .NET fait sous Linux. Cosmos y répond par des [plugs](../dev/plugs.md), qui les transmettent à `VfsManager`.

`VfsManager` tient la liste des volumes montés. Il cherche le montage dont dépend le chemin, si bien que `/mnt/notes.txt` va au volume monté sur `/mnt`, puis confie la requête au pilote de système de fichiers de ce volume. Comme il sait quels montages sont en lecture seule, une écriture sous l'un d'eux est refusée avant que le pilote soit sollicité.

Le pilote de système de fichiers sait comment le volume range ses fichiers et ses répertoires, au format FAT, ext2 ou ISO 9660. Il traduit la requête en lectures et en écritures de blocs du disque.

> [!NOTE]
> Pour écrire le vôtre, implémentez `IVfsFileSystemType` et enregistrez-le avec `VfsManager.RegisterFileSystem`, comme les pilotes fournis.

Le disque est un `IBlockDevice` : il lit et écrit des blocs numérotés et ignore ce qu'est un fichier. C'est soit un disque trouvé par un pilote de stockage, listé dans `StorageManager.Devices`, soit un périphérique que votre noyau a construit, comme le [disque RAM](filesystem-mount.md#try-it-on-a-ram-disk).

De votre appel jusqu'au disque, les couches s'empilent ainsi :

```
File / Directory / FileStream     (standard .NET, unchanged)
        │
VfsManager                        (which mounted volume a path belongs to)
        │
IVfsFileSystemType                (a filesystem driver: FAT, ext2, ISO 9660, or your own)
        │
IBlockDevice                      (a disk a storage driver found, or a RAM disk)
```
