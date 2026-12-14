# Installing on Linux and macOS

On Linux and macOS, Cosmos is installed with `cosmos`, its command-line program, which comes as a .NET tool. The same program checks, updates and removes the installation.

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

An Apple Silicon Mac needs the following steps in addition to the ones above:

```bash
softwareupdate --install-rosetta
brew install sdl3
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-aarch64.real
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-x86_64.real
```

> [!WARNING]
> The tool bundles are built for Apple Silicon only (`darwin-arm64`); there is no Intel bundle.
