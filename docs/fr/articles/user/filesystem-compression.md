---
source_hash: adeeaf4184941a94280753810cf4f3fabb49a810
---
<a id="compressed-files"></a>

# Fichiers compressés

Les données circulent souvent compressées : un fichier `.gz` téléchargé depuis un serveur, une page web envoyée en Brotli, ou le flux zlib d'une image PNG. Les flux standard de `System.IO.Compression` les lisent dans votre kernel, sans appel propre à Cosmos. `GZipStream` lit le gzip, `ZLibStream` le zlib et `DeflateStream` le DEFLATE brut, c'est-à-dire les données compressées que gzip et zlib entourent d'un en-tête et d'une somme de contrôle. `BrotliStream` lit le Brotli, un format à part entière et non une enveloppe de plus autour du DEFLATE.

Vous enveloppez le flux qui contient les octets compressés, ici un fichier, et vous lisez les octets décompressés depuis cette enveloppe :

```csharp
using System.IO.Compression;   // GZipStream, CompressionMode

using FileStream file = File.OpenRead("/mnt/members.gz");
using GZipStream gzip = new(file, CompressionMode.Decompress);
using StreamReader reader = new(gzip);
string text = reader.ReadToEnd();
```

Un fichier `.gz` peut contenir plusieurs parties compressées mises bout à bout, que gzip appelle des membres : `cat a.gz b.gz > both.gz` en produit un. `GZipStream` lit ces membres l'un après l'autre, comme un seul flux.

Lire des données qui ne sont pas du gzip, du zlib ou du DEFLATE valide, ou dont la somme de contrôle ne correspond pas, lève une `InvalidDataException`. Un fichier coupé avant la fin, comme le laisse un téléchargement interrompu, ne lève rien : la lecture s'arrête là où les données s'arrêtent, et aucune somme de contrôle n'est vérifiée.

Le Brotli est le format des fichiers `.br`, des pages web qu'un serveur envoie avec `Content-Encoding: br`, et des tables de police compressées d'une police web WOFF2. `BrotliStream` le lit comme `GZipStream` lit le gzip :

```csharp
using System.IO.Compression;   // BrotliStream, CompressionMode

using FileStream file = File.OpenRead("/mnt/prose.br");
using BrotliStream brotli = new(file, CompressionMode.Decompress);
using StreamReader reader = new(brotli);
string text = reader.ReadToEnd();
```

Quand les octets compressés sont déjà en mémoire, `BrotliDecoder.TryDecompress` les décode en un seul appel dans un tampon que vous fournissez. Il renvoie `false` quand les données sont invalides ou coupées avant la fin, ou quand le tampon est trop petit pour toute la sortie.

Lire des données qui ne sont pas du Brotli valide lève une `InvalidOperationException`, et non l'`InvalidDataException` des flux gzip : c'est ce que lève `BrotliStream` sur toutes les plateformes, donc un `catch (InvalidDataException)` écrit pour le gzip la laisse passer. Un fichier Brotli coupé avant la fin se lit jusqu'à l'endroit où les données s'arrêtent, sans exception, comme un fichier gzip.

Seule la décompression est disponible. Cosmos remplace en effet les bibliothèques natives zlib et Brotli qu'appellent ces flux par des décodeurs managés, et n'embarque aucun encodeur. Si vous ouvrez un flux gzip, zlib ou DEFLATE pour compresser, avec `CompressionMode.Compress`, un `CompressionLevel` ou `ZLibCompressionOptions`, il lève une `IOException`. Son message indique que la routine de compression n'a pas pu être chargée, et son exception interne, une `PlatformNotSupportedException`, indique que Cosmos ne compresse pas.

Le Brotli refuse avec la `PlatformNotSupportedException` seule, car .NET enveloppe l'échec de l'initialisation de zlib dans une `IOException` et appelle l'encodeur Brotli sans enveloppe de ce genre. Ouvrir un `BrotliStream` pour compresser, avec `CompressionMode.Compress`, un `CompressionLevel` ou `BrotliCompressionOptions`, la lève dès la création du flux, tout comme `new BrotliEncoder(quality, window)` et `BrotliEncoder.TryCompress`.

<a id="summary"></a>

## Résumé

| Tâche | Appel |
|---|---|
| Lire un fichier compressé | `GZipStream`, `ZLibStream`, `DeflateStream`, `BrotliStream` avec `CompressionMode.Decompress` |
| Décoder des octets Brotli déjà en mémoire | `BrotliDecoder.TryDecompress(source, destination, out bytesWritten)` |
