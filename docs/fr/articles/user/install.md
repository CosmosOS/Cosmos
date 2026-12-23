---
source_hash: 74cad1f01503c26c2e96415a801b4ebac1ca8523
---
<a id="installation-guide"></a>

# Guide d'installation

Pour compiler un noyau Cosmos, il faut quelques outils en plus du SDK .NET : le compilateur Clang et l'éditeur de liens LLD, xorriso pour créer l'ISO, l'émulateur QEMU pour la démarrer et le débogueur GDB. L'installation les met en place pour vous, avec le patcher Cosmos et les modèles de projet. Les étapes dépendent de votre système :

- [Windows](install-windows.md) : un installateur, pour les machines x64 et ARM64.
- [Linux et macOS](install-linux-macos.md) : le programme en ligne de commande `cosmos`, installé depuis un terminal.
- [Extensions pour IDE](install-ide-extensions.md) : les extensions Cosmos pour Visual Studio Code, Visual Studio et Rider.

<a id="prerequisites"></a>

## Prérequis

- Le [SDK .NET](https://dotnet.microsoft.com/download) 10 ou 11 (voir [Versions de .NET](#net-versions))
- Un IDE est recommandé : [Visual Studio Code](https://code.visualstudio.com/), [Visual Studio](https://visualstudio.microsoft.com/) ou [JetBrains Rider](https://www.jetbrains.com/rider/)
- [Homebrew](https://brew.sh/) sous macOS

<a id="net-versions"></a>

## Versions de .NET

Un noyau cible .NET 10 ou .NET 11 : son projet donne à `<TargetFramework>` la valeur `net10.0` ou `net11.0`, et les packages Cosmos sont les mêmes pour les deux. Chaque package contient Cosmos compilé pour les deux versions, et le build prend celle du noyau. Le SDK .NET 10 compile un noyau `net10.0`. Le SDK .NET 11 compile les deux, et un noyau `net11.0` en a besoin.

| Pour | Faire |
|----|----|
| Créer un noyau .NET 11 | `cosmos new MyKernel` (ou `dotnet new cosmos-kernel-csharp`), qui cible `net11.0` |
| Créer un noyau .NET 10 | `cosmos new MyKernel -f net10.0` (ou `dotnet new cosmos-kernel-csharp -f net10.0`) |
| Changer la version d'un noyau existant | Modifier son `<TargetFramework>`, ou choisir la version de .NET dans les propriétés du noyau de l'extension de l'IDE |

Un noyau créé avant que Cosmos ne prenne en charge .NET 11 cible `net10.0` et se compile comme avant. Tout autre framework cible arrête la compilation sur une erreur qui nomme les deux.

<a id="quick-start"></a>

## Démarrage rapide

Une fois l'installation terminée, consultez [Démarrage du noyau](startup.md) pour créer votre premier noyau et découvrir le déroulement du démarrage.

> [!NOTE]
> Pour l'écrire en Visual Basic, consultez [Noyaux en Visual Basic](visual-basic.md).
