# Installation Guide

Building a Cosmos kernel takes a few tools besides the .NET SDK: the Clang compiler and the LLD linker, xorriso to make the ISO, the QEMU emulator to boot it and the GDB debugger. The installation sets them up for you, along with the Cosmos patcher and the project templates. The steps depend on your system:

- [Windows](install-windows.md): an installer, for x64 and ARM64 machines.
- [Linux and macOS](install-linux-macos.md): the `cosmos` command-line program, installed from a terminal.
- [IDE Extensions](install-ide-extensions.md): the Cosmos extensions for Visual Studio Code, Visual Studio and Rider.

## Prerequisites

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) or later
- An IDE with its Cosmos extension: [Visual Studio Code](https://code.visualstudio.com/), [Visual Studio](https://visualstudio.microsoft.com/) or [JetBrains Rider](https://www.jetbrains.com/rider/)
- [Homebrew](https://brew.sh/) on macOS

## Quick Start

Once installed, see [Kernel Startup](startup.md) to create your first kernel and learn the boot flow.

> [!NOTE]
> To write it in Visual Basic, see [Visual Basic kernels](visual-basic.md).
