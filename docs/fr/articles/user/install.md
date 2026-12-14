---
source_hash: 985b7a8138bf81e7a43e551fb5fb472e42720d07
---
<a id="installation-guide"></a>

# Guide d'installation

<a id="prerequisites"></a>

## Prérequis

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) ou une version ultérieure
- Un IDE avec son extension Cosmos : [Visual Studio Code](https://code.visualstudio.com/), [Visual Studio](https://visualstudio.microsoft.com/) ou [JetBrains Rider](https://www.jetbrains.com/rider/))
- [Homebrew](https://brew.sh/) sous macOS

## Windows

Téléchargez et lancez le dernier installateur depuis la page [Releases](https://github.com/CosmosOS/Cosmos/releases) :

```
CosmosSetup-<version>-windows.exe
```

L'installateur met en place les binaires précompilés de la chaîne d'outils (Clang, LLD, xorriso, QEMU et GDB), puis installe le patcher Cosmos et les modèles de projet Dotnet.

L'installateur recherche vos IDE installés (Visual Studio Code, Visual Studio et Rider) et propose d'installer l'extension Cosmos dans chacun de ceux qu'il trouve (voir [Extensions pour IDE](#ide-extensions)).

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

## Linux / macOS

Depuis un terminal, installez le programme en ligne de commande et ses dépendances :

```bash
dotnet tool install -g Cosmos.Tools
cosmos install
```

Cette commande télécharge les bundles précompilés de la chaîne d'outils (Clang, LLD, xorriso, QEMU et GDB), puis installe le patcher Cosmos, les modèles de projet Dotnet et l'extension Visual Studio Code.

> [!NOTE]
> Un outil déjà présent dans le `PATH` est utilisé à la place du bundle lorsque sa version correspond à celle du bundle.

Après l'installation, vérifiez :

```bash
cosmos check
```

Pour désinstaller :

```bash
cosmos uninstall
dotnet tool uninstall -g Cosmos.Tools
```

Pour mettre à jour :

```bash
cosmos update
```

> [!NOTE]
> Lancée dans le dossier d'un projet de noyau, elle passe le projet à la dernière version de Cosmos.

La commande accepte aussi ces options :

| Option | Effet |
|--------|--------|
| `cosmos update --check` | Signale les mises à jour disponibles sans rien installer |
| `cosmos update --no-project` | Met à jour les outils sans toucher aux fichiers du projet |
| `cosmos update --version <VERSION>` | Fait passer la CLI, le patcher, les modèles et les versions épinglées du projet à une version précise |

<a id="macos-on-apple-silicon"></a>

## macOS sur Apple Silicon

Un Mac Apple Silicon nécessite les étapes suivantes en plus de celles de Linux / macOS :

```bash
softwareupdate --install-rosetta
brew install sdl3
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-aarch64.real
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-x86_64.real
```

> [!WARNING]
> Les bundles d'outils sont compilés uniquement pour Apple Silicon (`darwin-arm64`) ; il n'existe pas de bundle Intel.

<a id="ide-extensions"></a>

## Extensions pour IDE

Chaque extension crée, compile, lance et débogue un noyau depuis l'IDE, et peut vérifier et installer elle-même la chaîne d'outils.

| IDE | Extension |
|-----|-----------|
| Visual Studio Code | [CosmosVsCodeExtension](https://github.com/CosmosOS/CosmosVsCodeExtension) |
| Visual Studio 2026 (ou 2022 17.14+) | [CosmosVsExtension](https://github.com/CosmosOS/CosmosVsExtension) |
| JetBrains Rider 2025.3+ | [CosmosRiderExtension](https://github.com/CosmosOS/CosmosRiderExtension) |

<a id="quick-start"></a>

## Démarrage rapide

Une fois l'installation terminée, consultez [Démarrage du noyau](startup.md) pour créer votre premier noyau et découvrir le déroulement du démarrage.

> [!NOTE]
> Pour l'écrire en Visual Basic, consultez [Noyaux en Visual Basic](visual-basic.md).
