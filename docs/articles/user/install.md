# Installation Guide

## Prerequisites

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) or later
- An IDE with its Cosmos extension: [Visual Studio Code](https://code.visualstudio.com/), [Visual Studio](https://visualstudio.microsoft.com/) or [JetBrains Rider](https://www.jetbrains.com/rider/))
- [Homebrew](https://brew.sh/) on macOS

## Windows

Download and run the latest installer from the [Releases](https://github.com/CosmosOS/Cosmos/releases) page:

```
CosmosSetup-<version>-windows.exe
```

The installer sets up the precompiled binaries for the toolchain (Clang, LLD, xorriso, QEMU, and GDB), then installs the Cosmos patcher and the Dotnet project templates.

The installer scans for your installed IDEs (Visual Studio Code, Visual Studio, and Rider) and offers to install the Cosmos extension in each one it finds (see [IDE Extensions](#ide-extensions)).

> [!WARNING]
> Visual Studio must be closed, and the Visual Studio extension requires administrator privileges because it installs for all users.

> [!WARNING]
> Rider is only detected after it has been launched at least once.

After installation, open a new terminal and verify:

```powershell
cosmos check
```

To uninstall Cosmos, use the “**Add or Remove Programs**” option in Windows Settings, select the program you want to uninstall, and then run it.

## Windows on ARM

A Windows machine with an ARM64 processor, such as a Snapdragon one, has an installer of its own on the same [Releases](https://github.com/CosmosOS/Cosmos/releases) page:

```
CosmosSetup-<version>-windows-arm64.exe
```

> [!WARNING]
> The machine must be running Windows 11, which introduced x64 emulation, because some tools stays x64 compiled.

## Linux / macOS

From a terminal, install the command-line program and its dependencies:

```bash
dotnet tool install -g Cosmos.Tools
cosmos install
```

This command downloads the precompiled toolchain bundles (Clang, LLD, xorriso, QEMU, and GDB), then installs the Cosmos patcher, the Dotnet project templates, and the Visual Studio Code extension.

> [!NOTE]
> A tool already on `PATH` is used instead of the bundle when its version matches the bundled one.

After installation, check the following:

```bash
cosmos check
```

To uninstall:

```bash
cosmos uninstall
dotnet tool uninstall -g Cosmos.Tools
```

To update:

```bash
cosmos update
```

> [!NOTE]
> When run in a kernel project directory, it updates the project to the latest version of Cosmos.

The command also accepts these options:

| Option | Effect |
|--------|--------|
| `cosmos update --check` | Report available updates without installing anything |
| `cosmos update --no-project` | Update the tools but leave project files untouched |
| `cosmos update --version <VERSION>` | Move the CLI, patcher, templates, and project pins to a specific version |

## macOS on Apple Silicon

An Apple Silicon Mac needs the following steps in addition to the Linux / macOS steps:

```bash
softwareupdate --install-rosetta
brew install sdl3
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-aarch64.real
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-x86_64.real
```

> [!WARNING]
> The tool bundles are built for Apple Silicon only (`darwin-arm64`); there is no Intel bundle.

## IDE Extensions

Each extension creates, builds, runs and debugs a kernel from the IDE, and can check and install the toolchain itself.

| IDE | Extension |
|-----|-----------|
| Visual Studio Code | [CosmosVsCodeExtension](https://github.com/CosmosOS/CosmosVsCodeExtension) |
| Visual Studio 2026 (or 2022 17.14+) | [CosmosVsExtension](https://github.com/CosmosOS/CosmosVsExtension)
| JetBrains Rider 2025.3+ | [CosmosRiderExtension](https://github.com/CosmosOS/CosmosRiderExtension) |

## Quick Start

Once installed, see [Kernel Startup](startup.md) to create your first kernel and learn the boot flow.

> [!NOTE]
> To write it in Visual Basic, see [Visual Basic kernels](visual-basic.md).
