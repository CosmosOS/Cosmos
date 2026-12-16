---
source_hash: a96e9a032e45be4d1071a2ab0c820d6b9f3cff1d
---
<a id="installing-on-windows"></a>

# Installation sous Windows

Sous Windows, Cosmos s'installe avec un installateur, l'un pour les machines x64, l'autre pour les machines ARM64.

Téléchargez et lancez le dernier installateur depuis la page [Releases](https://github.com/CosmosOS/Cosmos/releases) :

```
CosmosSetup-<version>-windows.exe
```

L'installateur met en place les binaires précompilés de la chaîne d'outils (Clang, LLD, xorriso, QEMU et GDB), puis installe le patcher Cosmos et les modèles de projet Dotnet.

L'installateur recherche vos IDE installés (Visual Studio Code, Visual Studio et Rider) et propose d'installer l'extension Cosmos dans chacun de ceux qu'il trouve (voir [Extensions pour IDE](install-ide-extensions.md)).

> [!WARNING]
> Visual Studio doit être fermé, et l'extension Visual Studio demande les droits d'administrateur, car elle s'installe pour tous les utilisateurs.

> [!WARNING]
> Rider n'est détecté qu'après avoir été lancé au moins une fois.

Après l'installation, ouvrez un nouveau terminal et vérifiez :

```powershell
cosmos check
```

Pour désinstaller Cosmos, utilisez l'option « **Ajouter ou supprimer des programmes** » dans les Paramètres Windows, sélectionnez le programme de désinstallation, puis lancez-le.

<a id="windows-on-arm"></a>

## Windows sur ARM

Une machine Windows à processeur ARM64, un Snapdragon par exemple, a son propre installateur sur la même page [Releases](https://github.com/CosmosOS/Cosmos/releases) :

```
CosmosSetup-<version>-windows-arm64.exe
```

> [!WARNING]
> La machine doit être sous Windows 11, où l'émulation x64 est apparue, car certains outils restent compilés en x64.
