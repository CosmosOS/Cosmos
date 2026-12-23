---
source_hash: d3d34b064836346278149716ee4c9cf96c9b489b
---
<a id="installing-on-linux-and-macos"></a>

# Installation sous Linux et macOS

Sous Linux et macOS, Cosmos s'installe avec `cosmos`, son programme en ligne de commande, distribué comme outil .NET. C'est aussi lui qui vérifie l'installation, la met à jour et la désinstalle.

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

Un Mac Apple Silicon nécessite les étapes suivantes en plus de celles ci-dessus :

```bash
softwareupdate --install-rosetta
brew install sdl3
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-aarch64.real
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-x86_64.real
```

> [!WARNING]
> Les bundles d'outils sont compilés uniquement pour Apple Silicon (`darwin-arm64`) ; il n'existe pas de bundle Intel.
