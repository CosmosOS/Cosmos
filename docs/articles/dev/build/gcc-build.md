`Cosmos.Build.CC` compiles C sources with **clang** into object files that are linked with the NativeAOT output.

---

## Flow chart

```mermaid
flowchart TD
    A[GetCC] --> B[FindCSourceFilesForCC]
    B --> C[BuildCC]
    C --> D[.o/.obj files under cosmos/cobj]
```

---

## Parameters

| Name | Description | Default |
| --- | --- | --- |
| `CCPath` | Full path to the `clang` executable. Auto-detected by `GetCC` if not set. | Resolved via `ResolveCosmosToolTask` (system PATH + Cosmos tools bundle) |
| `GCCProject` | One or more directories to scan (non-recursive) for `*.c`. Supports arch subfolder override. | none |
| `CCOutputPath` | Directory for compiled object files. Set by `BuildCC`, not overridable. | `$(IntermediateOutputPath)/cosmos/cobj/` |
| `CCCompilerFlags` | Flags for every C source of the kernel, those of the Cosmos packages included. A value set in your project replaces the default. The flags of the target architecture are always added. | `-O2 -fno-stack-protector -nostdinc -fno-builtin` |

Notes:
- When `RuntimeIdentifier` is set (e.g., `linux-x64`), `FindCSourceFilesForCC` prefers an architecture subfolder if present (e.g., `<dir>/x64/`).
- The target triple comes from `TargetArchitecture`: `x86_64-elf` for x64 and `aarch64-none-elf` for ARM64.

---

## Tasks

| Task | Description | Depends On |
| --- | --- | --- |
| `GetCC` | Resolves `CCPath` to the clang binary via `ResolveCosmosToolTask`. | none |
| `FindCSourceFilesForCC` | Cleans `@(GCCProject)` inputs and applies arch overrides. | `Build` |
| `BuildCC` | Invokes `CCBuildTask` to compile each `*.c` in every `@(GCCProject)` directory. | `FindCSourceFilesForCC; GetCC` |
| `CleanCC` | Removes `$(IntermediateOutputPath)/cosmos/cobj/`. | `Clean` |

---

## Detailed workflow

1. `GetCC` resolves `CCPath` to a `clang` binary (override / system / Cosmos tools bundle).
2. `FindCSourceFilesForCC`:
   - Removes any nonexistent paths from `@(GCCProject)` (emits warnings).
   - If `RuntimeIdentifier` is set and a matching arch subfolder exists (e.g., `x64`), the folder is replaced with that subfolder.
   - Logs the final list of C project directories.
3. `BuildCC`:
   - Ensures `CCOutputPath` (`$(IntermediateOutputPath)/cosmos/cobj/`) exists.
   - Calls `CCBuildTask` once with every `*.c` file of the `@(GCCProject)` directories (non-recursive).
   - Each file is compiled individually to an object named `<name>-<sha1>.(obj|o)` where the hash is derived from the file contents and the compiler flags; extension is `.obj` on Windows, `.o` elsewhere.
   - An object that already exists under its name is kept, and the objects no file produces any more are removed.
4. `CleanCC` removes the `cosmos/cobj` directory during `Clean`.

---

## Outputs

- Object files in `$(IntermediateOutputPath)/cosmos/cobj/` named as `<sourceName>-<sha1>.(obj|o)`.

---

## Related components

- [`Cosmos.Build.CC`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.CC)
