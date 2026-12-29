# Installation Guide

Building a Cosmos kernel takes a few tools besides the .NET SDK: the Clang compiler and the LLD linker, xorriso to make the ISO, the QEMU emulator to boot it and the GDB debugger. The installation sets them up for you, along with the Cosmos patcher and the project templates. The steps depend on your system:

- [Windows](install-windows.md): an installer, for x64 and ARM64 machines.
- [Linux and macOS](install-linux-macos.md): the `cosmos` command-line program, installed from a terminal.
- [IDE Extensions](install-ide-extensions.md): the Cosmos extensions for Visual Studio Code, Visual Studio and Rider.

## Prerequisites

- The [.NET SDK](https://dotnet.microsoft.com/download) 10 or 11 (see [.NET versions](#net-versions))
- An IDE is recommended: [Visual Studio Code](https://code.visualstudio.com/), [Visual Studio](https://visualstudio.microsoft.com/) or [JetBrains Rider](https://www.jetbrains.com/rider/)
- [Homebrew](https://brew.sh/) on macOS

## .NET versions

A kernel targets .NET 10 or .NET 11: its project sets `<TargetFramework>` to `net10.0` or `net11.0`, and the Cosmos packages are the same for both. Each package holds Cosmos built for both versions, and the build takes the one that matches the kernel. The .NET 10 SDK builds a `net10.0` kernel. The .NET 11 SDK builds both, and a `net11.0` kernel needs it.

| To | Do |
|----|----|
| Create a kernel for the .NET version of your SDK | `cosmos new MyKernel` (or `dotnet new cosmos-kernel-csharp`) |
| Create a .NET 10 kernel with the .NET 11 SDK | `cosmos new MyKernel -f net10.0` (or `dotnet new cosmos-kernel-csharp -f net10.0`) |
| Switch an existing kernel | Change its `<TargetFramework>`, or pick the .NET version in the kernel properties of the IDE extension |

Without `-f`, a new kernel targets `net10.0` when you have the .NET 10 SDK, and `net11.0` when you have the .NET 11 SDK or both.

A kernel created before Cosmos supported .NET 11 targets `net10.0` and builds as it did. Any other target framework stops the build with an error that names the two.

## Quick Start

Once installed, see [Kernel Startup](startup.md) to create your first kernel and learn the boot flow.
