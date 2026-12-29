## Overview

`Cosmos.Patcher.Build` wires the [`Cosmos.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher) tool into the MSBuild pipeline. `Cosmos.Patcher` rewrites IL in candidate assemblies by applying CosmosOS-style plugs so that the .NET Core framework can run on NativeAOT targets. Static analysis is provided by [`Cosmos.Patcher.Analyzer`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Analyzer.Patcher), which reports plug errors during C# compilation before any IL is rewritten.

---

## .NET Assembly Structure

A .NET assembly (`.dll` or `.exe`) is a portable executable containing metadata and IL code. The patcher manipulates these structures using Mono.Cecil.

```
┌─────────────────────────────────────────────────────────────────────┐
│                        AssemblyDefinition                           │
│  ┌───────────────────────────────────────────────────────────────┐  │
│  │ Name: "MyAssembly"                                            │  │
│  │ Version: 1.0.0.0                                              │  │
│  │ CustomAttributes: [AssemblyInfo, ...]                         │  │
│  └───────────────────────────────────────────────────────────────┘  │
│                              │                                      │
│                              ▼                                      │
│  ┌───────────────────────────────────────────────────────────────┐  │
│  │                   ModuleDefinition[0]                         │  │
│  │  ┌─────────────────────────────────────────────────────────┐  │  │
│  │  │ Name: "MyAssembly.dll"                                  │  │  │
│  │  │ AssemblyReferences: [mscorlib, System.Runtime, ...]     │  │  │
│  │  │ TypeReferences: [external type tokens]                  │  │  │
│  │  └─────────────────────────────────────────────────────────┘  │  │
│  │                           │                                   │  │
│  │                           ▼                                   │  │
│  │  ┌─────────────────────────────────────────────────────────┐  │  │
│  │  │                  TypeDefinition[0]                      │  │  │
│  │  │  ┌───────────────────────────────────────────────────┐  │  │  │
│  │  │  │ FullName: "MyNamespace.MyClass"                   │  │  │  │
│  │  │  │ BaseType: System.Object                           │  │  │  │
│  │  │  │ Interfaces: [IDisposable, ...]                    │  │  │  │
│  │  │  │ CustomAttributes: [Plug, Serializable, ...]       │  │  │  │
│  │  │  │                                                   │  │  │  │
│  │  │  │  ┌─────────────────────────────────────────────┐  │  │  │  │
│  │  │  │  │            FieldDefinition[0]               │  │  │  │  │
│  │  │  │  │  Name, FieldType, Attributes, Constant      │  │  │  │  │
│  │  │  │  ├─────────────────────────────────────────────┤  │  │  │  │
│  │  │  │  │            FieldDefinition[n]               │  │  │  │  │
│  │  │  │  └─────────────────────────────────────────────┘  │  │  │  │
│  │  │  │                                                   │  │  │  │
│  │  │  │  ┌─────────────────────────────────────────────┐  │  │  │  │
│  │  │  │  │          PropertyDefinition[0]              │  │  │  │  │
│  │  │  │  │  Name, PropertyType, GetMethod, SetMethod   │  │  │  │  │
│  │  │  │  ├─────────────────────────────────────────────┤  │  │  │  │
│  │  │  │  │          PropertyDefinition[n]              │  │  │  │  │
│  │  │  │  └─────────────────────────────────────────────┘  │  │  │  │
│  │  │  │                                                   │  │  │  │
│  │  │  │  ┌─────────────────────────────────────────────┐  │  │  │  │
│  │  │  │  │           MethodDefinition[0]               │  │  │  │  │
│  │  │  │  │  Name, ReturnType, Parameters, Attributes   │  │  │  │  │
│  │  │  │  │                                             │  │  │  │  │
│  │  │  │  │  ┌───────────────────────────────────────┐  │  │  │  │  │
│  │  │  │  │  │           MethodBody                  │  │  │  │  │  │
│  │  │  │  │  │  Variables: [local0, local1, ...]     │  │  │  │  │  │
│  │  │  │  │  │  MaxStackSize: 8                      │  │  │  │  │  │
│  │  │  │  │  │  InitLocals: true                     │  │  │  │  │  │
│  │  │  │  │  │                                       │  │  │  │  │  │
│  │  │  │  │  │  Instructions:                        │  │  │  │  │  │
│  │  │  │  │  │   IL_0000: ldarg.0                    │  │  │  │  │  │
│  │  │  │  │  │   IL_0001: call .ctor                 │  │  │  │  │  │
│  │  │  │  │  │   IL_0006: ldstr "Hello"              │  │  │  │  │  │
│  │  │  │  │  │   IL_000B: call Console.WriteLine     │  │  │  │  │  │
│  │  │  │  │  │   IL_0010: ret                        │  │  │  │  │  │
│  │  │  │  │  │                                       │  │  │  │  │  │
│  │  │  │  │  │  ExceptionHandlers:                   │  │  │  │  │  │
│  │  │  │  │  │   [try/catch/finally blocks]          │  │  │  │  │  │
│  │  │  │  │  └───────────────────────────────────────┘  │  │  │  │  │
│  │  │  │  ├─────────────────────────────────────────────┤  │  │  │  │
│  │  │  │  │           MethodDefinition[n]               │  │  │  │  │
│  │  │  │  └─────────────────────────────────────────────┘  │  │  │  │
│  │  │  └───────────────────────────────────────────────────┘  │  │  │
│  │  ├─────────────────────────────────────────────────────────┤  │  │
│  │  │                  TypeDefinition[n]                      │  │  │
│  │  └─────────────────────────────────────────────────────────┘  │  │
│  └───────────────────────────────────────────────────────────────┘  │
│  ┌───────────────────────────────────────────────────────────────┐  │
│  │                   ModuleDefinition[n]                         │  │
│  └───────────────────────────────────────────────────────────────┘  │
└─────────────────────────────────────────────────────────────────────┘
```

## Flow chart

```mermaid
flowchart TD
    A[SetupPatcher] --> B[FindPluggedAssembliesTask]
    B --> Q[ComputePatchKeysTask]
    Q --> C{AssembliesToPatch}
    C -->|for each changed key| D[cosmos.patcher]
    D --> E[Program patch]
    E --> F[PatchCommand.Execute]
    F --> G[PlugScanner.LoadPlugs]
    G --> H[PlugPatcher.PatchAssembly]
    H --> I[ProcessPlugMembers]
    I --> J[MethodResolver.ResolveMethod]
    J --> K[MethodPatcher.PatchMethod]
    K --> L[ILCloner.CloneInstructions]
    L --> M[TypeImporter.SafeImport*]
    I --> N[PropertyPatcher.PatchProperty]
    I --> O[FieldPatcher.PatchField]
    K --> P[Patched assemblies]
    N --> P
    O --> P
    A --> X[CleanPatcher]
```

---

## Parameters

| Name | Description | Default |
| --- | --- | --- |
| `EnablePatching` | Enables or disables patching. | `true` |
| `CosmosPatcherExe` | Path to the `Cosmos.Patcher` executable. | `%USERPROFILE%\.dotnet\tools\cosmos.patcher.exe` on Windows, `cosmos.patcher` on Unix |
| `PatcherOutputPath` | Directory where patched assemblies are written. | `$(IntermediateOutputPath)/cosmos/ref/` |
| `PlugReference` | Names of plug assemblies to include. | none |

---

## Tasks

| Task | Description | Depends On |
| --- | --- | --- |
| `SetupPatcher` | Collects candidate assemblies, resolves plug references, and prepares output directories. | `Build`, `ResolveNAOTRuntimePack` |
| `RunPatcher` | Executes `Cosmos.Patcher` for each entry of `AssembliesToPatch` whose key changed, one run at a time, and fails the build on the first run that fails. | `SetupPatcher` |
| `CleanPatcher` | Removes files generated by the patcher. | `Clean` |
| `FindPluggedAssembliesTask` | Filters candidate assemblies to only those containing target types. | `SetupPatcher` |
| `ComputePatchKeysTask` | Keys each assembly to patch on the inputs of its patched output, and marks the ones the key file records with the same key. | `SetupPatcher` |
| `PatcherTask` | MSBuild wrapper around `Cosmos.Patcher` for custom scenarios. | none |

---

## Detailed workflow

1. **SetupPatcher** gathers output and reference assemblies, resolves plug references, and stores them in `$(IntermediateOutputPath)/cosmos`. From a package it takes the assembly of `lib/` or `runtimes/`, the one that holds the code. A package can also ship one under `ref/`, which only the C# compiler reads.

2. **FindPluggedAssembliesTask** uses [`PlugScanner.FindPluggedAssemblies`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/PlugScanner.cs) to cross-reference plug targets against the candidate assemblies and produces `AssembliesToPatch`.

3. **ComputePatchKeysTask** gives each assembly of `AssembliesToPatch` a SHA-256 key over what its patched output is made from: the assembly and its PDB, the plug assemblies whose plugs target one of its types (listed by [`PlugScanner.FindPluggedAssembliesWithPlugs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/PlugScanner.cs)), the target platform, the coverage switch and the `Cosmos.Patcher.dll` that ships with the build tasks. An assembly keeps its patched output when that output exists and `.patcher-hash` holds the same key for it; once every assembly does, the log says `Patcher cache hit`. An edit of the kernel therefore patches the kernel again and keeps `System.Private.CoreLib` and the other patched references, unless the kernel plugs one of their types. The key is made of inputs because two runs of the patcher on the same inputs do not write the same bytes. With `CosmosCoverage` set to `true`, no output is kept, since the coverage instrumentation rewrites the patched outputs in place.

4. **RunPatcher** runs the [`Cosmos.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher) CLI, the `cosmos.patcher` global tool ([`Program`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Program.cs) → [`PatchCommand.Execute`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/PatchCommand.cs)), once for each assembly whose key changed. It checks the exit code of each run before starting the next one, so a run that fails fails the build. The keys of the assemblies it patches leave `.patcher-hash` before the first run and come back after the last one, so the output a failed run left behind is patched again by the next build. Inside `Execute`:
   - The target assembly and the plug assemblies are read through [`PatcherAssemblyLoader`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Resolution/PatcherAssemblyLoader.cs) with a [`PatcherAssemblyResolver`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Resolution/PatcherAssemblyResolver.cs) that searches the directories of the target, the plugs and the output, plus the ones `RunPatcher` passes with `--search` (`cosmos/ref` and the directory of every candidate assembly). Writing a patched assembly back resolves the types its constants are typed with: a `const` field or a default parameter typed as an enum from another Cosmos assembly needs that assembly found, and Mono.Cecil's default resolver looks only in the current directory and the host runtime.
   - [`PlugScanner.LoadPlugs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/PlugScanner.cs) discovers plug types in those assemblies.
   - [`PlugPatcher.PatchAssembly`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Patching/PlugPatcher.cs) groups plugs by their `[Plug]` target and patches each target type using:
       - [`MethodResolver`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Resolution/MethodResolver.cs) matches plug signatures (including constructors and `aThis` parameters) by name and parameter types.
       - [`PlugPatcher.Method`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Patching/PlugPatcher.Method.cs) swaps or clones IL and strips P/Invoke metadata.
       - [`ILCloner`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/IL/ILCloner.cs) clones instructions, remaps parameters, and fixes branch targets.
       - [`TypeImporter`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/IL/TypeImporter.cs) safely imports type/method/field references, fixing self-references that would cause invalid IL metadata.
       - [`PlugPatcher.Property`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Patching/PlugPatcher.Property.cs) wires getters and setters to plug implementations.
       - [`PlugPatcher.Field`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher/Patching/PlugPatcher.Field.cs) copies constant values and redirects field accesses.
   - The patched assembly is written to `PatcherOutputPath`.

5. **CleanPatcher** deletes the patched output when the project is cleaned.

6. [`Cosmos.Patcher.Analyzer`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Analyzer.Patcher) validates plug rules during compilation to catch errors before patching.

---

## Outputs

- Patched app assembly: `$(IntermediateOutputPath)/cosmos/$(AssemblyName)_patched.dll`, the main project output after plug application.
- Reference assemblies for ILC: `$(IntermediateOutputPath)/cosmos/ref/*.dll`, patched where plugs apply; otherwise copied unmodified for resolution. An assembly that has a PDB has it beside it here too: ILC writes no debug information for a method whose symbols it does not find.
- Cache keys: `$(IntermediateOutputPath)/cosmos/.patcher-hash`, one line per patched output, with the key of the inputs it was patched from.
- Intermediate directories are created on demand under `$(IntermediateOutputPath)/cosmos/`.

Notes:
- `RunPatcher` only runs when `EnablePatching` is `true` and after `SetupPatcher` computes `@(AssembliesToPatch)` and destinations.

---

## Related components

- [`Cosmos.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher)
- [`Cosmos.Patcher.Analyzer`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Analyzer.Patcher)
