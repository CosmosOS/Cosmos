---
source_hash: 8d24a8dc1b51735811d35da5fdb002922ea6bdce
---
<a id="installation-guide"></a>

# 安装指南

构建 Cosmos 内核时，除了 .NET SDK 之外还需要一些工具：Clang 编译器和 LLD 链接器、用于制作 ISO 的 xorriso、用于启动 ISO 的 QEMU 模拟器，以及 GDB 调试器。安装过程会为你配置好这些工具，以及 Cosmos 补丁程序和项目模板。具体步骤取决于你的系统：

- [Windows](install-windows.md)：安装程序，适用于 x64 和 ARM64 计算机。
- [Linux 和 macOS](install-linux-macos.md)：命令行程序 `cosmos`，在终端中安装。
- [IDE 扩展](install-ide-extensions.md)：适用于 Visual Studio Code、Visual Studio 和 Rider 的 Cosmos 扩展。

<a id="prerequisites"></a>

## 前提条件

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) 或更高版本
- 一个装有 Cosmos 扩展的 IDE：[Visual Studio Code](https://code.visualstudio.com/)、[Visual Studio](https://visualstudio.microsoft.com/) 或 [JetBrains Rider](https://www.jetbrains.com/rider/)）
- 在 macOS 上还需要 [Homebrew](https://brew.sh/)

<a id="quick-start"></a>

## 快速入门

安装完成后，请参阅[内核启动](startup.md)，创建你的第一个内核并了解启动流程。

> [!NOTE]
> 如果想用 Visual Basic 编写内核，请参阅 [Visual Basic 内核](visual-basic.md)。
