---
source_hash: 4ec03f780781e73716d45165e1abfd17b1902da0
---
<a id="installation-guide"></a>

# 安装指南

构建 Cosmos 内核时，除了 .NET SDK 之外还需要一些工具：Clang 编译器和 LLD 链接器、用于制作 ISO 的 xorriso、用于启动 ISO 的 QEMU 模拟器，以及 GDB 调试器。安装过程会为你配置好这些工具，以及 Cosmos 补丁程序和项目模板。具体步骤取决于你的系统：

- [Windows](install-windows.md)：安装程序，适用于 x64 和 ARM64 计算机。
- [Linux 和 macOS](install-linux-macos.md)：命令行程序 `cosmos`，在终端中安装。
- [IDE 扩展](install-ide-extensions.md)：适用于 Visual Studio Code、Visual Studio 和 Rider 的 Cosmos 扩展。

<a id="prerequisites"></a>

## 前提条件

- [.NET SDK](https://dotnet.microsoft.com/download) 10 或 11（见 [.NET 版本](#net-versions)）
- 建议使用集成开发环境（IDE）：[Visual Studio Code](https://code.visualstudio.com/)、[Visual Studio](https://visualstudio.microsoft.com/) 或 [JetBrains Rider](https://www.jetbrains.com/rider/)）
- 在 macOS 上还需要 [Homebrew](https://brew.sh/)

<a id="net-versions"></a>

## .NET 版本

内核以 .NET 10 或 .NET 11 为目标：项目把 `<TargetFramework>` 设为 `net10.0` 或 `net11.0`，两者使用相同的 Cosmos 包。每个包都含有分别为这两个版本编译的 Cosmos，构建时会选用与内核版本一致的那一份。.NET 10 SDK 可以编译 `net10.0` 内核。.NET 11 SDK 两者都能编译，`net11.0` 内核需要它。

| 目的 | 做法 |
|----|----|
| 创建与 SDK 的 .NET 版本一致的内核 | `cosmos new MyKernel`（或 `dotnet new cosmos-kernel-csharp`） |
| 用 .NET 11 SDK 创建 .NET 10 内核 | `cosmos new MyKernel -f net10.0`（或 `dotnet new cosmos-kernel-csharp -f net10.0`） |
| 切换现有内核 | 修改其 `<TargetFramework>`，或在 IDE 扩展的内核属性中选择 .NET 版本 |

不加 `-f` 时，如果安装的是 .NET 10 SDK，新内核以 `net10.0` 为目标；如果安装的是 .NET 11 SDK 或两者都有，则以 `net11.0` 为目标。

在 Cosmos 支持 .NET 11 之前创建的内核以 `net10.0` 为目标，编译方式不变。其他任何目标框架都会使编译停止，并给出一条列出这两个版本的错误。

<a id="quick-start"></a>

## 快速入门

安装完成后，请参阅[内核启动](startup.md)，创建你的第一个内核并了解启动流程。
