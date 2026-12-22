---
source_hash: be8a8e4495dade0409cbf613c99cb3282644e552
---
<a id="cd-roms-and-iso-images"></a>

# CD-ROM et images ISO

Les lecteurs de CD ont presque disparu de nos ordinateurs, mais leur système de fichiers leur a survécu : on télécharge toujours les systèmes d'exploitation sous forme d'images `.iso`, et c'est aussi sous cette forme que cosmos build` emballe votre propre noyau. ISO 9660 permet à votre noyau de lire un tel volume, qu'il se trouve sur un CD, sur une clé USB sur laquelle une image a été écrite, ou en mémoire.

<a id="read-a-cd-rom-or-an-iso-image"></a>

## Lire un CD-ROM ou une image ISO

À lui seul, le standard ne connaît que des noms en majuscules terminés par un numéro de version, comme `HELLO.TXT;1`. C'est pourquoi les images faites sur les systèmes Unix portent en général l'extension [Rock Ridge](https://fr.wikipedia.org/wiki/Rock_Ridge), et celle que fait `cosmos build` la porte : Rock Ridge donne à chaque fichier son vrai nom, `hello.txt`, avec ses permissions Unix, ses horodatages et ses liens symboliques, et le pilote lit tout cela quand le volume l'a. Sur un volume sans Rock Ridge, un fichier apparaît sous son identifiant brut sans la version (`README`, `FILE.TXT`), et vous pouvez taper ce nom dans n'importe quelle casse, car le standard n'y autorise que les majuscules.

> [!NOTE]
> Le pilote ne lit pas [Joliet](https://fr.wikipedia.org/wiki/Joliet_%28syst%C3%A8me_de_fichiers%29), les noms longs qu'ajoutent les outils Windows, si bien qu'un volume qui n'a que Joliet présente lui aussi ses identifiants bruts.

Un volume ISO 9660 se monte comme un volume FAT : depuis une partition, ou depuis un périphérique que vous passez au constructeur du pilote.

Dans l'extrait ci-dessous, `cdrom` est l'`IBlockDevice` qui contient le volume. La façon de trouver le lecteur de CD parmi les disques vient juste après. L'extrait passe le périphérique au constructeur, monte le volume sur `/cd` et y lit quelques fichiers :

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

<!-- screenshot: console affichant "True", puis chaque fichier de /cd/docs avec sa taille -->
![Volume ISO 9660](images/filesystem-iso-read.png)

Le plus souvent, le volume est dans un lecteur de CD. Cosmos liste ce lecteur dans `StorageManager.Devices` sous le nom `cdrom0`, à deux conditions. Le lecteur doit être branché sur un contrôleur SATA en mode AHCI. Et un CD doit s'y trouver au démarrage : un lecteur vide au démarrage n'apparaît pas, même si vous insérez un CD ensuite.

Dans cette liste, ce qui distingue un lecteur de CD d'un disque est une interface de plus, que le lecteur implémente : `IRemovableMedia`, avec les propriétés `IsReadOnly`, `IsRemovable` et `HasMedia`.

> [!NOTE]
> `IRemovableMedia` est encore expérimentale. Elle est marquée `[Experimental("COSMOS0003")]` : la compilation échoue avec cet identifiant tant que le `.csproj` de votre noyau ne l'accepte pas avec `<NoWarn>$(NoWarn);COSMOS0003</NoWarn>`.

La boucle ci-dessous parcourt la liste et garde le premier lecteur de CD qu'elle trouve :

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

Cosmos ne cherche pas de table de partitions sur un CD. Un volume ISO 9660 occupe tout le CD : Cosmos liste donc le CD entier comme une seule partition dans `StorageManager.Partitions`.

Cette partition vient après celles de tous les disques inscriptibles, comme l'explique [Quel disque vient en premier](filesystem-disks.md#which-disk-comes-first). Sur x64, où `cosmos run` démarre depuis un CD, le CD de démarrage est donc la dernière entrée de `Partitions`. Quand aucun disque n'a de partition, c'est aussi la première.

Le volume est en lecture seule, quels que soient les indicateurs avec lesquels vous le montez. `VfsMount.IsReadOnly` est vrai et `VfsMount.Flags` contient `MountFlags.ReadOnly`. `FileInfo.IsReadOnly` est vrai pour chaque fichier. Toute écriture échoue avec une `IOException` (« Read-only file system »), comme sous Linux.

Le pilote ne lit pas tout ce qu'un CD peut contenir. Un fichier stocké en plusieurs morceaux n'est pas listé, et c'est ainsi qu'ISO 9660 stocke un fichier de plus de 4 Gio. Sur un CD multisession, seule la première session est lue. UDF, le format qui a succédé à ISO 9660 sur les DVD et les Blu-ray, n'est pas lu. Le catalogue de démarrage [El Torito](https://fr.wikipedia.org/wiki/El_Torito), qui rend un CD amorçable, n'est pas interprété : quand le CD le liste, il apparaît comme un fichier de plus.

> [!WARNING]
> Le lecteur de CD lui-même doit être branché sur un contrôleur SATA en mode AHCI ([Les pilotes de stockage](drivers.md#the-storage-drivers)). Un lecteur branché sur un contrôleur USB, virtio-scsi ou IDE n'est pas encore listé dans `StorageManager.Devices`.

Dans QEMU, `cosmos run` attache le CD de démarrage à un contrôleur AHCI sur x64 : votre noyau peut donc lire son propre CD de démarrage. Sur arm64, il l'attache par virtio-scsi, et votre noyau ne peut pas le lire. Dans VMware, placez le lecteur de CD virtuel sur le contrôleur SATA plutôt que sur le contrôleur IDE.

Quand le lecteur est hors de portée, votre noyau peut lire une image à la place : depuis la RAM, depuis une partition de disque dans laquelle l'image a été écrite, ou depuis une clé USB sur laquelle l'image a été écrite. Passez la clé entière au constructeur, sous la forme `new Iso9660FileSystemType(stick)`.

<a id="ship-files-on-the-boot-iso"></a>

## Livrer des fichiers sur l'ISO de démarrage

Puisqu'un noyau peut lire son CD de démarrage, l'ISO est aussi un endroit pratique pour les fichiers dont il a besoin à l'exécution : un fichier de configuration, une police, une image. Il y a deux façons d'y mettre des fichiers, et vous pouvez utiliser les deux dans le même projet : un dossier dont tout le contenu est copié, et des éléments du `.csproj` qui ajoutent chacun un fichier.

La première façon est le dossier `isoFiles`, comme en Gen2. Créez-le à côté du `.csproj` de votre noyau : tout ce qu'il contient va à la racine de l'ISO, sous-dossiers compris. Ainsi, `isoFiles/data/config.txt` devient `/data/config.txt` sur l'ISO. La propriété `CosmosIsoFilesDirectory` permet de désigner un autre dossier. Ce que contient le dossier reste hors de la compilation : un fichier `.cs` qui s'y trouve est livré comme fichier au lieu d'être compilé dans le noyau.

La seconde façon est un élément `CosmosIsoFile` dans le `.csproj`, pour un fichier qui se trouve hors de ce dossier ou qui doit porter un autre nom sur l'ISO. Sa métadonnée `IsoPath` est le chemin du fichier sur l'ISO. Un `IsoPath` qui se termine par `/` désigne un dossier et garde le nom du fichier, et un fichier sans `IsoPath` va à la racine :

```xml
<ItemGroup>
  <CosmosIsoFile Include="../assets/logo.bmp" IsoPath="images/logo.bmp" />
  <CosmosIsoFile Include="../assets/readme.txt" IsoPath="docs/" />
</ItemGroup>
```

Le build s'arrête sur une erreur plutôt que d'écrire une ISO cassée. Il refuse un fichier qui atterrirait sous `/boot` ou `/EFI`, puisque ces dossiers contiennent le noyau et le chargeur d'amorçage qu'écrit le SDK. Il refuse un `IsoPath` qui contient un segment `.` ou `..`, puisque `..` pourrait sortir de la racine de l'ISO. Et il refuse deux fichiers au même chemin, comparés sans tenir compte de la casse, puisque sur un hôte Windows la seconde copie écraserait la première.

> [!NOTE]
> Le cache de build de l'ISO couvre les fichiers et leurs chemins, si bien qu'ajouter, modifier, renommer ou retirer l'un d'eux reconstruit l'ISO sans recompiler le noyau.

Sur le disque, les fichiers gardent leurs noms, casse et espaces compris, parce que Rock Ridge les porte. Le noyau les relit une fois qu'il a monté le CD de démarrage, trouvé comme dans la section précédente :

```csharp
using Cosmos.Kernel.System.FileSystem;           // VfsManager, MountFlags
using Cosmos.Kernel.System.FileSystem.Iso9660;   // Iso9660FileSystemType

VfsManager.RegisterFileSystem("bootcd", new Iso9660FileSystemType(cdrom));
VfsManager.TryMount("bootcd", "", MountFlags.None, "/cdrom", out _);
string config = File.ReadAllText("/cdrom/data/config.txt");
```

Cette lecture suppose que le lecteur de démarrage soit un périphérique bloc, ce qu'il est derrière un contrôleur AHCI. Là où il ne l'est pas, comme sur une machine arm64 qui démarre depuis virtio-scsi, les fichiers sont sur le disque mais le noyau ne peut pas encore les atteindre.

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Lire un volume ISO 9660 | `new Iso9660FileSystemType(cdrom)`, monté avec `VfsManager.TryMount(name, "", flags, mountPoint, out mount)` |
| Trouver le lecteur de CD | `device is IRemovableMedia { IsReadOnly: true }` |
| Livrer un fichier sur l'ISO de démarrage | Un dossier `isoFiles`, ou un élément `CosmosIsoFile` dans le `.csproj` |
