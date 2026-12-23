---
source_hash: d3d34b064836346278149716ee4c9cf96c9b489b
---
<a id="installing-on-linux-and-macos"></a>

# 在 Linux 和 macOS 上安装

在 Linux 和 macOS 上，Cosmos 通过其命令行程序 `cosmos` 安装，该程序以 .NET 工具的形式分发。检查、更新和卸载安装也都由它完成。

在终端中，安装该命令行程序及其依赖项：

```bash
dotnet tool install -g Cosmos.Tools
cosmos install
```

该命令会下载工具链的预编译包（Clang、LLD、xorriso、QEMU 和 GDB），然后安装 Cosmos 补丁程序、Dotnet 项目模板以及 Visual Studio Code 扩展。

> [!NOTE]
> 如果 `PATH` 中已存在与该包版本相同的工具，则会优先使用该工具，而非该包。

安装完成后，请检查：

```bash
cosmos check
```

如需卸载：

```bash
cosmos uninstall
dotnet tool uninstall -g Cosmos.Tools
```

如需更新：

```bash
cosmos update
```

> [!NOTE]
> 在内核项目的文件夹中运行该命令，可将项目更新至Cosmos的最新版本。

该命令还支持以下选项：

| 选项 | 作用 |
|--------|--------|
| `cosmos update --check` | 报告可用的更新，但不安装任何内容 |
| `cosmos update --no-project` | 更新工具，但不改动项目文件 |
| `cosmos update --version <VERSION>` | 将 CLI、patcher、模板和项目中固定的版本切换到指定版本 |

<a id="macos-on-apple-silicon"></a>

## Apple Silicon 上的 macOS

在 Apple Silicon Mac 上，除了上述步骤之外，还需要执行以下步骤：

```bash
softwareupdate --install-rosetta
brew install sdl3
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-aarch64.real
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-x86_64.real
```

> [!WARNING]
> 工具捆绑包仅针对 Apple Silicon（`darwin-arm64`）构建，没有 Intel 版捆绑包。
