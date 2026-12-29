---
source_hash: c1ad1d2a49fd05c588bdf3bc8d5af878602f9367
---
<a id="working-with-files"></a>

# Manipuler des fichiers

Une fois un volume [monté](filesystem-mount.md), tout est du `System.IO` standard, et les chemins sont ceux qui se trouvent sous votre point de montage, `/mnt` dans les extraits ci-dessous.

<a id="list-a-directory"></a>

## Lister un répertoire

`Directory.GetFiles` liste les fichiers d'un répertoire :

```csharp
foreach (string file in Directory.GetFiles("/mnt"))
{
    Console.WriteLine(file);
}
```

<!-- screenshot: console listant quelques fichiers sous /mnt -->
![Liste des fichiers](images/filesystem-files-list.png)

Les motifs de recherche fonctionnent aussi, puisque c'est le code d'énumération standard de .NET :

```csharp
string[] logs = Directory.GetFiles("/mnt", "*.txt");
```

`Directory.GetDirectories` liste les sous-répertoires de la même façon :

```csharp
foreach (string directory in Directory.GetDirectories("/mnt"))
{
    Console.WriteLine(directory);
}
```

<!-- screenshot: console listant les fichiers et les répertoires sous /mnt -->
![Contenu du répertoire](images/filesystem-directory-listing.png)

<a id="read-a-file"></a>

## Lire un fichier

`File.ReadAllText` lit un fichier entier sous forme de chaîne. Un appel de système de fichiers qui échoue lève l'exception `System.IO` standard, comme en Gen2, et vous l'interceptez comme sur n'importe quelle autre plateforme .NET, si bien que cette boucle affiche chaque fichier sous `/mnt` et signale une lecture qui échoue au lieu d'arrêter le noyau :

```csharp
try
{
    foreach (string file in Directory.GetFiles("/mnt"))
    {
        string content = File.ReadAllText(file);

        Console.WriteLine("File name: " + file);
        Console.WriteLine("File size: " + content.Length);
        Console.WriteLine("Content: " + content);
    }
}
catch (Exception e)
{
    Console.WriteLine(e.ToString());
}
```

<!-- screenshot: console affichant le nom, la taille et le contenu d'un fichier -->
![Lire tous les fichiers](images/filesystem-read-all-files.png)

`File.ReadAllBytes` lit un fichier sous forme d'octets. Les extraits qui suivent omettent le `try`/`catch` pour rester courts :

```csharp
Console.WriteLine(File.ReadAllText("/mnt/testing.txt"));

byte[] data = File.ReadAllBytes("/mnt/testing.txt");
Console.WriteLine("Read " + data.Length + " bytes");
```

<!-- screenshot: console affichant le contenu du fichier écrit à l'étape précédente -->
![Lire un fichier précis](images/filesystem-read-specific-file.png)

<a id="create-and-write-files"></a>

## Créer et écrire des fichiers

`File.Create` crée un fichier vide, ou vide un fichier existant, et renvoie le flux qu'il a ouvert, que le `using` ferme. `Directory.CreateDirectory` crée un répertoire avec tous les parents manquants, en un seul appel :

```csharp
using (FileStream stream = File.Create("/mnt/testing.txt"))
{
}

Directory.CreateDirectory("/mnt/documents/reports");
```

`File.WriteAllText` remplace le contenu d'un fichier, en créant le fichier s'il n'existe pas encore, et `File.WriteAllBytes` et `File.WriteAllLines` font de même avec des octets et des lignes. `File.AppendAllText` ajoute plutôt à la fin du fichier, et le crée aussi quand il est absent :

```csharp
File.WriteAllText("/mnt/testing.txt", "Learning how to use the Gen3 VFS!");
```

<a id="copy-move-and-delete"></a>

## Copier, déplacer et supprimer

`File.Copy`, `File.Move`, `File.Delete` et `Directory.Delete` fonctionnent comme sur n'importe quelle autre plateforme .NET :

```csharp
File.Copy("/mnt/testing.txt", "/mnt/copy.txt");
File.Move("/mnt/copy.txt", "/mnt/renamed.txt");
File.Delete("/mnt/renamed.txt");

Directory.Delete("/mnt/documents", recursive: true);
```

Contrairement à Gen2, un `File.Move` à l'intérieur d'un même montage est un vrai renommage plutôt qu'une copie suivie d'une suppression. Un déplacement vers un fichier existant lève `IOException` à moins que vous ne passiez `overwrite: true`, et l'écrasement ne perd rien s'il s'arrête à mi-chemin : la destination est mise de côté comme sauvegarde et n'est supprimée qu'une fois le renommage abouti. Un déplacement entre deux montages est une copie suivie d'une suppression, comme sous Linux, puisqu'un renommage ne peut pas passer d'un volume à un autre.

Supprimer un fichier encore ouvert n'échoue pas. Le VFS retient la suppression jusqu'à ce que le dernier handle sur le fichier se ferme, et seulement alors retire l'entrée : le pilote FAT libère les clusters d'un fichier dès que son entrée disparaît, si bien qu'un handle qui les lit encore lirait ce qui y serait écrit ensuite. C'est aussi ce qui fait fonctionner `FileOptions.DeleteOnClose`.

<a id="streams"></a>

## Flux

Toute la pile des flux est disponible, avec le positionnement, la troncature (`SetLength`) et les E/S texte avec tampon :

```csharp
using (FileStream stream = new("/mnt/log.bin", FileMode.Create, FileAccess.ReadWrite))
{
    stream.Write(new byte[] { 1, 2, 3, 4 });
    stream.Seek(0, SeekOrigin.Begin);
    int first = stream.ReadByte();          // 1
}

using (StreamWriter writer = new("/mnt/notes.txt"))
{
    writer.WriteLine("first line");
    writer.WriteLine("second line");
}

using (StreamReader reader = new("/mnt/notes.txt"))
{
    string? line;
    while ((line = reader.ReadLine()) != null)
    {
        Console.WriteLine(line);
    }
}
```

<!-- screenshot: console affichant les deux lignes relues par StreamReader -->
![Flux](images/filesystem-streams.png)

<a id="current-directory-and-relative-paths"></a>

## Répertoire courant et chemins relatifs

Le noyau tient un répertoire courant, qui commence à `/`, si bien que les chemins relatifs et `Path.GetFullPath` se comportent comme sur n'importe quel système Unix :

```csharp
Directory.CreateDirectory("/mnt/work");
Directory.SetCurrentDirectory("/mnt/work");

File.WriteAllText("relative.txt", "resolved against the CWD");
Console.WriteLine(File.Exists("/mnt/work/relative.txt"));      // True
Console.WriteLine(Path.GetFullPath("sub/../file.txt"));        // /mnt/work/file.txt

Directory.SetCurrentDirectory("/");
```

<a id="temporary-files"></a>

## Fichiers temporaires

`/tmp` accepte des fichiers même quand rien n'est monté. Cosmos le garde en RAM, car `Path.GetTempPath()` pointe là et .NET y met ses propres fichiers temporaires. En .NET 11, par exemple, `ExtractToDirectory` sur une `ZipArchive` avec `overwriteFiles: true` écrit d'abord dans `/tmp` chaque fichier qui en remplace un autre, puis le met à sa place.

```csharp
string path = Path.GetTempFileName();         // an empty file, such as /tmp/tmpk3XbQ9.tmp
File.WriteAllText(path, "scratch data");
Console.WriteLine(File.ReadAllText(path));    // scratch data
File.Delete(path);
```

Ces fichiers disparaissent au démarrage suivant. Ensemble, ils peuvent occuper la moitié de la RAM. Au-delà, une écriture échoue avec `IOException` : supprimez donc ceux dont vous n'avez plus besoin.

`/tmp` ne figure pas dans `VfsManager.Mounts` et ne se démonte pas. Un volume que vous montez sur `/tmp` prend sa place jusqu'à ce que vous le démontiez. Un volume monté sur `/` aussi : .NET utilise alors le répertoire `/tmp` de ce volume, que vous devez créer s'il n'existe pas.

<a id="error-handling"></a>

## Gestion des erreurs

Un échec lève l'exception que la documentation de `System.IO` prévoit pour lui, si bien que vous pouvez intercepter exactement le cas que vous attendez :

| Ce qui a échoué | Exception |
|---|---|
| Ouvrir un fichier qui n'existe pas, dans un répertoire qui existe | `FileNotFoundException` |
| Tout chemin sous un répertoire absent, ou sous un chemin où rien n'est monté, sauf `/tmp` | `DirectoryNotFoundException` |
| Créer un fichier directement dans la racine, `/` | `IOException` (système de fichiers en lecture seule) |
| Toute écriture sous un montage en lecture seule : un volume ISO 9660, ou un montage fait avec `MountFlags.ReadOnly` | `IOException` (système de fichiers en lecture seule) |
| Écrire dans `/tmp` quand ses fichiers occupent déjà la moitié de la RAM | `IOException` (plus de place sur le périphérique) |
| Supprimer un répertoire non vide sans `recursive: true` | `IOException` |
| `File.Copy` ou `File.Move` vers un fichier existant sans `overwrite: true` | `IOException` |

Cela vaut même quand rien du tout n'est monté. `Directory.Exists("/")` vaut alors `true` et énumérer `/` donne seulement `/tmp`, et tout chemin hors de `/tmp` échoue avec l'une des exceptions ci-dessus plutôt que de faire planter le noyau.

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Lister un répertoire | `Directory.GetFiles(path)`, `Directory.GetDirectories(path)` |
| Lire un fichier | `File.ReadAllText(path)`, `File.ReadAllBytes(path)` |
| Créer un fichier ou un répertoire | `File.Create(path)`, `Directory.CreateDirectory(path)` |
| Écrire un fichier | `File.WriteAllText(path, text)`, `File.AppendAllText(path, text)` |
| Copier, déplacer ou supprimer | `File.Copy`, `File.Move`, `File.Delete`, `Directory.Delete` |
| Lire et écrire par un flux | `FileStream`, `StreamReader`, `StreamWriter` |
| Changer de répertoire courant | `Directory.SetCurrentDirectory(path)` |
| Créer un fichier temporaire | `Path.GetTempFileName()` |
