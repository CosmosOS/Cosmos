# Installing on Windows

Cosmos is installed on Windows with an installer, one for x64 machines and one for ARM64 machines.

Download and run the latest installer from the [Releases](https://github.com/CosmosOS/Cosmos/releases) page:

```
CosmosSetup-<version>-windows.exe
```

The installer sets up the precompiled binaries for the toolchain (Clang, LLD, xorriso, QEMU, and GDB), then installs the Cosmos patcher and the Dotnet project templates.

The installer scans for your installed IDEs (Visual Studio Code, Visual Studio, and Rider) and offers to install the Cosmos extension in each one it finds (see [IDE Extensions](install-ide-extensions.md)).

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
