---
source_hash: 8d24a8dc1b51735811d35da5fdb002922ea6bdce
---
<a id="installation-guide"></a>

# Guide d'installation

Pour compiler un noyau Cosmos, il faut quelques outils en plus du SDK .NET : le compilateur Clang et l'éditeur de liens LLD, xorriso pour créer l'ISO, l'émulateur QEMU pour la démarrer et le débogueur GDB. L'installation les met en place pour vous, avec le patcher Cosmos et les modèles de projet. Les étapes dépendent de votre système :

- [Windows](install-windows.md) : un installateur, pour les machines x64 et ARM64.
- [Linux et macOS](install-linux-macos.md) : le programme en ligne de commande `cosmos`, installé depuis un terminal.
- [Extensions pour IDE](install-ide-extensions.md) : les extensions Cosmos pour Visual Studio Code, Visual Studio et Rider.

<a id="prerequisites"></a>

## Prérequis

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) ou une version ultérieure
- Un IDE avec son extension Cosmos : [Visual Studio Code](https://code.visualstudio.com/), [Visual Studio](https://visualstudio.microsoft.com/) ou [JetBrains Rider](https://www.jetbrains.com/rider/)
- [Homebrew](https://brew.sh/) sous macOS

<a id="quick-start"></a>

## Démarrage rapide

Une fois l'installation terminée, consultez [Démarrage du noyau](startup.md) pour créer votre premier noyau et découvrir le déroulement du démarrage.

> [!NOTE]
> Pour l'écrire en Visual Basic, consultez [Noyaux en Visual Basic](visual-basic.md).
