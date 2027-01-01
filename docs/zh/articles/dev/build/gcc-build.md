---
source_hash: 4146284e81bbd688eac3d1697ce706cd6ba9101b
---
`Cosmos.Build.CC` 使用 **clang** 将 C 源文件编译为目标文件，这些目标文件随后与 NativeAOT 的输出链接在一起。

---

<a id="flow-chart"></a>

## 流程图

```mermaid
flowchart TD
    A[GetCC] --> B[FindCSourceFilesForCC]
    B --> C[BuildCC]
    C --> D[.o/.obj files under cosmos/cobj]
```

---

<a id="parameters"></a>

## 参数

| 名称 | 说明 | 默认值 |
| --- | --- | --- |
| `CCPath` | `clang` 可执行文件的完整路径。未设置时由 `GetCC` 自动检测。 | 通过 `ResolveCosmosToolTask` 解析（系统 PATH + Cosmos 工具捆绑包） |
| `GCCProject` | 一个或多个要在其中查找 `*.c` 文件的目录（不递归）。支持用架构子文件夹覆盖。 | 无 |
| `CCOutputPath` | 存放编译后目标文件的目录。由 `BuildCC` 设置，不可覆盖。 | `$(IntermediateOutputPath)/cosmos/cobj/` |
| `CCCompilerFlags` | 内核所有 C 源文件（包括 Cosmos 包中的源文件）的编译器标志。在你的项目中设置的值会替换默认值。目标架构的标志始终会添加。 | `-O2 -fno-stack-protector -nostdinc -fno-builtin` |

注：
- 设置了 `RuntimeIdentifier`（例如 `linux-x64`）时，如果存在架构子文件夹（例如 `<dir>/x64/`），`FindCSourceFilesForCC` 会优先使用它。
- 目标三元组由 `TargetArchitecture` 决定：x64 为 `x86_64-elf`，ARM64 为 `aarch64-none-elf`。

---

<a id="tasks"></a>

## 任务

| 任务 | 说明 | 依赖于 |
| --- | --- | --- |
| `GetCC` | 通过 `ResolveCosmosToolTask` 将 `CCPath` 解析为 clang 二进制文件。 | 无 |
| `FindCSourceFilesForCC` | 清理 `@(GCCProject)` 的输入并应用架构覆盖。 | `Build` |
| `BuildCC` | 调用 `CCBuildTask`，编译每个 `@(GCCProject)` 目录中的每个 `*.c` 文件。 | `FindCSourceFilesForCC; GetCC` |
| `CleanCC` | 删除 `$(IntermediateOutputPath)/cosmos/cobj/`。 | `Clean` |

---

<a id="detailed-workflow"></a>

## 详细工作流程

1. `GetCC` 将 `CCPath` 解析为一个 `clang` 二进制文件（显式指定 / 系统 / Cosmos 工具捆绑包）。
2. `FindCSourceFilesForCC`：
   - 从 `@(GCCProject)` 中移除所有不存在的路径（并发出警告）。
   - 如果设置了 `RuntimeIdentifier`，并且存在匹配的架构子文件夹（例如 `x64`），就用该子文件夹替换原文件夹。
   - 记录最终的 C 项目目录列表。
3. `BuildCC`：
   - 确保 `CCOutputPath`（`$(IntermediateOutputPath)/cosmos/cobj/`）存在。
   - 只调用一次 `CCBuildTask`，传入所有 `@(GCCProject)` 目录中的 `*.c` 文件（不递归）。
   - 每个文件单独编译为一个名为 `<name>-<sha1>.(obj|o)` 的目标文件，其中哈希由文件内容和编译器标志计算得出；扩展名在 Windows 上为 `.obj`，在其他系统上为 `.o`。
   - 已以该名称存在的目标文件会保留，不再由任何文件生成的目标文件会被删除。
4. `CleanCC` 在 `Clean` 期间删除 `cosmos/cobj` 目录。

---

<a id="outputs"></a>

## 输出

- 位于 `$(IntermediateOutputPath)/cosmos/cobj/` 中的目标文件，命名为 `<sourceName>-<sha1>.(obj|o)`。

---

<a id="related-components"></a>

## 相关组件

- [`Cosmos.Build.CC`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.CC)
