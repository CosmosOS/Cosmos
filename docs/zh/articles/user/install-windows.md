---
source_hash: a96e9a032e45be4d1071a2ab0c820d6b9f3cff1d
---
<a id="installing-on-windows"></a>

# 在 Windows 上安装

在 Windows 上，Cosmos 通过安装程序安装，x64 计算机和 ARM64 计算机各有一个安装程序。

从 [Releases](https://github.com/CosmosOS/Cosmos/releases) 页面下载并运行最新的安装程序：

```
CosmosSetup-<version>-windows.exe
```

安装程序会部署工具链（Clang、LLD、xorriso、QEMU 和 GDB）的预编译二进制文件，随后安装 Cosmos 补丁程序和 Dotnet 项目模板。

安装程序会扫描您已安装的IDE（Visual Studio Code、Visual Studio 和 Rider），并建议在检测到的每个IDE中安装Cosmos扩展（参见[IDE扩展](install-ide-extensions.md)）。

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
