# Installation Guide

## Prerequisites

- The [.NET SDK](https://dotnet.microsoft.com/download) 10 or 11 (see [.NET versions](#net-versions))
- An IDE with its Cosmos extension: [Visual Studio Code](https://code.visualstudio.com/), [Visual Studio](https://visualstudio.microsoft.com/) or [JetBrains Rider](https://www.jetbrains.com/rider/) (see [IDE Extensions](#ide-extensions))
- [Homebrew](https://brew.sh/) on macOS

## .NET versions

A kernel targets .NET 10 or .NET 11: its project sets `<TargetFramework>` to `net10.0` or `net11.0`, and the Cosmos packages are the same for both. Each package holds Cosmos built for both versions, and the build takes the one that matches the kernel. The .NET 10 SDK builds a `net10.0` kernel. The .NET 11 SDK builds both, and a `net11.0` kernel needs it.

| To | Do |
|----|----|
| Create a .NET 11 kernel | `cosmos new MyKernel` (or `dotnet new cosmos-kernel-csharp`), which targets `net11.0` |
| Create a .NET 10 kernel | `cosmos new MyKernel -f net10.0` (or `dotnet new cosmos-kernel-csharp -f net10.0`) |
| Switch an existing kernel | Change its `<TargetFramework>`, or pick the .NET version in the kernel properties of the IDE extension |

A kernel created before Cosmos supported .NET 11 targets `net10.0` and builds as it did. Any other target framework stops the build with an error that names the two.

## Windows

Download and run the latest installer from the [Releases](https://github.com/CosmosOS/Cosmos/releases) page:

```
CosmosSetup-<version>-windows.exe
```

The installer looks for VS Code, Visual Studio and Rider and offers to install the Cosmos extension in each one it finds (see [IDE Extensions](#ide-extensions)). Visual Studio must be closed, and the Visual Studio extension asks for administrator rights because it installs for all users. Rider is found only once it has been started at least once.

After installation, open a new terminal and verify:

```powershell
cosmos check
```

To uninstall, use **Add or Remove Programs** in Windows Settings.

## Windows on ARM

A Windows machine with an ARM64 processor, such as a Snapdragon one, has an installer of its own on the same [Releases](https://github.com/CosmosOS/Cosmos/releases) page:

```
CosmosSetup-<version>-windows-arm64.exe
```

It installs Clang, LLD, QEMU and GDB built for ARM64, and is used like the x64 installer. That one runs on an ARM64 machine too, with every tool under the x64 emulation of Windows. `cosmos install --tools` then replaces those tools with the ARM64 ones.

The machine needs Windows 11, where the x64 emulation arrived, because two programs stay x64 on it:

| Program | Why |
|---------|-----|
| xorriso | It is built on the MSYS2 runtime, which exists for x64 only, so the ARM64 installer carries the x64 build. |
| ILCompiler | The SDK runs the x64 one (`runtime.win-x64.Microsoft.DotNet.ILCompiler`) on every Windows host. |

## Linux / macOS

Install the Cosmos CLI and all dependencies:

```bash
dotnet tool install -g Cosmos.Tools
cosmos install
```

This downloads the prebuilt toolchain bundles (Clang and LLD, xorriso, QEMU, GDB) from the `tools-latest` GitHub release into `~/.cosmos/tools/`, then installs the Cosmos patcher, the project templates, and the VS Code extension. A tool already on `PATH` is used instead of the bundle when its version matches the bundled one.

Verify installation:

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

Run it inside a kernel project directory to also move the project's Cosmos version pins (the `Sdk="Cosmos.Sdk/..."` attribute and the `Cosmos.Kernel*` and `Cosmos.Build.*` package references) to the latest release. Other `Cosmos.*` packages, such as `Cosmos.Executable.Lua`, keep their own version. Additional options:

| Option | Effect |
|--------|--------|
| `cosmos update --check` | Report available updates without installing anything |
| `cosmos update --no-project` | Update the tools but leave project files untouched |
| `cosmos update --version <VERSION>` | Move the CLI, patcher, templates, and project pins to a specific version (system tools always follow the `tools-latest` bundles) |

## macOS on Apple Silicon

The tool bundles are built for Apple Silicon only (`darwin-arm64`); there is no Intel bundle. An Apple Silicon Mac needs the following steps in addition to the Linux / macOS steps. `cosmos check` does not report a missing Rosetta 2 or SDL 3.

| Step | Why |
|------|-----|
| Install Rosetta 2 | The SDK runs the x64 ILCompiler (`runtime.osx-x64.Microsoft.DotNet.ILCompiler`) on every macOS host. Without Rosetta 2, `cosmos build` fails with `error MSB3073` and ILC exit code 126. |
| Install SDL 3 with Homebrew | The bundled QEMU loads SDL 3 from Homebrew for its display window and aborts at startup when the library is missing. `cosmos run --headless` does not need it. |
| Re-sign the bundled QEMU | macOS kills the bundled binary at launch when its code signature is missing or invalid. The same applies to `qemu-system-x86_64.real` when running x64 kernels. |
| Pass `-a arm64` to `cosmos run` | `cosmos build` targets arm64 by default on Apple Silicon, but `cosmos run` defaults to x64 and looks for the ISO in `output-x64/`. |

```bash
softwareupdate --install-rosetta
brew install sdl3
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-aarch64.real
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-x86_64.real
```

Then build and run:

```bash
cosmos build
cosmos run -a arm64
```

If a build failed before Rosetta 2 was installed, delete the project's `obj/` folder before building again.

## IDE Extensions

Each extension creates, builds, runs and debugs a kernel from the IDE, and can check and install the toolchain itself.

| IDE | Extension | Install |
|-----|-----------|---------|
| Visual Studio Code | [CosmosVsCodeExtension](https://github.com/CosmosOS/CosmosVsCodeExtension) | The Windows installer or `cosmos install` |
| Visual Studio 2026 (or 2022 17.14+) | [CosmosVsExtension](https://github.com/CosmosOS/CosmosVsExtension) | The Windows installer, or the `.vsix` from the [releases page](https://github.com/CosmosOS/CosmosVsExtension/releases) |
| JetBrains Rider 2025.3+ | [CosmosRiderExtension](https://github.com/CosmosOS/CosmosRiderExtension) | The Windows installer, or the plugin from the [releases page](https://github.com/CosmosOS/CosmosRiderExtension/releases) |

## Quick Start

Once installed, see [Kernel Startup](startup.md) to create your first kernel and learn the boot flow. To write it in Visual Basic, see [Visual Basic kernels](visual-basic.md).
