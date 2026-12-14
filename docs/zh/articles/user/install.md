---
source_hash: 985b7a8138bf81e7a43e551fb5fb472e42720d07
---
<a id="installation-guide"></a>

# 安装指南

<a id="prerequisites"></a>

## 前提条件

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) 或更高版本
- 一个装有 Cosmos 扩展的 IDE：[Visual Studio Code](https://code.visualstudio.com/)、[Visual Studio](https://visualstudio.microsoft.com/) 或 [JetBrains Rider](https://www.jetbrains.com/rider/)）
- 在 macOS 上还需要 [Homebrew](https://brew.sh/)

## Windows

从 [Releases](https://github.com/CosmosOS/Cosmos/releases) 页面下载并运行最新的安装程序：

```
CosmosSetup-<version>-windows.exe
```

安装程序会部署工具链（Clang、LLD、xorriso、QEMU 和 GDB）的预编译二进制文件，随后安装 Cosmos 补丁程序和 Dotnet 项目模板。

安装程序会扫描您已安装的IDE（Visual Studio Code、Visual Studio 和 Rider），并建议在检测到的每个IDE中安装Cosmos扩展（参见[IDE扩展](#ide-extensions)）。

> [!WARNING]
> Visual Studio 必须处于关闭状态，且 Visual Studio 扩展会请求管理员权限，因为它将安装给所有用户。

> [!WARNING]
> Rider 只有在至少启动过一次后才会被检测到。

安装完成后，打开一个新的终端并验证：

```powershell
cosmos check
```

要卸载 Cosmos，请在 Windows 设置中使用“**添加或删除程序**”选项，选择要卸载的程序，然后运行该程序。

<a id="windows-on-arm"></a>

## ARM 上的 Windows

采用 ARM64 处理器（例如 Snapdragon）的 Windows 计算机在同一 [Releases](https://github.com/CosmosOS/Cosmos/releases) 页面上有专用的安装程序：

```
CosmosSetup-<version>-windows-arm64.exe
```

> [!WARNING]
> 计算机必须运行 Windows 11 系统，因为该系统已支持 x64 模拟，而某些工具仍以 x64 架构编译。

## Linux / macOS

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

在 Apple Silicon Mac 上，除了 Linux / macOS 的步骤之外，还需要执行以下步骤：

```bash
softwareupdate --install-rosetta
brew install sdl3
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-aarch64.real
codesign --force --deep --sign - ~/.cosmos/tools/qemu/qemu-system-x86_64.real
```

> [!WARNING]
> 工具捆绑包仅针对 Apple Silicon（`darwin-arm64`）构建，没有 Intel 版捆绑包。

<a id="ide-extensions"></a>

## IDE 扩展

每个扩展都可以在 IDE 中创建、构建、运行和调试内核，并能自行检查和安装工具链。

| IDE | 扩展 |
|-----|-----------|
| Visual Studio Code | [CosmosVsCodeExtension](https://github.com/CosmosOS/CosmosVsCodeExtension) |
| Visual Studio 2026（或 2022 17.14+） | [CosmosVsExtension](https://github.com/CosmosOS/CosmosVsExtension) |
| JetBrains Rider 2025.3+ | [CosmosRiderExtension](https://github.com/CosmosOS/CosmosRiderExtension)

<a id="quick-start"></a>

## 快速入门

安装完成后，请参阅[内核启动](startup.md)，创建你的第一个内核并了解启动流程。

> [!NOTE]
> 如果想用 Visual Basic 编写内核，请参阅 [Visual Basic 内核](visual-basic.md)。
