## Overview

`Cosmos.ilc.Build` integrates the native AOT [ILCompiler](https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/botr/ilc-architecture.md) into the MSBuild pipeline. It consumes patched assemblies emitted by [`Cosmos.Build.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Patcher) and transforms them into native object files later linked with platform libraries for CosmosOS.

---

## Flow chart

```mermaid
flowchart TD
    A[ResolveIlcToolsPath] --> B[WriteIlcRsp]
    B --> C[CompileWithIlc]
    C --> D[Native binary]
```

---

## Parameters

| Name | Description | Default |
| --- | --- | --- |
| `IlcToolsPath` | Path to the `ilc` executable, resolved from the host compiler pack when unset. | auto-resolved |
| `IlcIntermediateOutputPath` | Directory where `.ilc.rsp` and `.o` files are written. | `$(IntermediateOutputPath)/cosmos/native/` |
| `IlcSystemModule` | System module used as ILCompiler entry point. | `System.Private.CoreLib` |
| `UnmanagedEntryPointsAssembly` | Assemblies whose methods are exported via `--generateunmanagedentrypoints`. | `Cosmos.Kernel.Runtime` |
| `IlcResilient` | Passes `--resilient` to `ilc`, so that a library method it cannot compile does not stop the build. With `false`, any such method is an error. | `true` |

---

## Tasks

| Task | Description | Depends On |
| --- | --- | --- |
| `ResolveIlcToolsPath` | Resolves the host ILCompiler pack only when `IlcToolsPath` is unset. | `ResolvePackageAssets` |
| `WriteIlcRsp` | Produces the ILCompiler response file listing inputs, references, and options. | `ResolveIlcToolsPath` |
| `CheckIlcCache` | Hashes the inputs, the references and the response file and compares the hash with the one of the last compilation. | `WriteIlcRsp` |
| `CompileWithIlc` | Runs `ilc` using the response file to emit a native object file, unless `CheckIlcCache` found the object up to date. | `WriteIlcRsp`, `CheckIlcCache` |

---

## Detailed workflow

1. **ResolveIlcToolsPath** resolves the host `Microsoft.DotNet.ILCompiler` pack and sets `IlcToolsPath` only when that property is unset.
2. **WriteIlcRsp** creates `$(IlcIntermediateOutputPath)$(AssemblyName).ilc.rsp`, gathering patched assemblies from `$(IntermediateOutputPath)/cosmos`, references from `cosmos/ref`, and ILCompiler options such as `--runtimeknob` and `--feature` flags.
3. **CheckIlcCache** computes one SHA-256 over the input assemblies, the reference assemblies and the response file, and compares it with `.ilc-hash` from the last compilation. The response file is part of the key on purpose: a feature switch flipped in the kernel's `.csproj` changes no assembly, only the `--runtimeknob` arguments in the response file, and a key over the assemblies alone would keep the object compiled for the old value.
4. **CompileWithIlc** executes `ilc` with the generated response file, producing `$(AssemblyName).o` in `$(IlcIntermediateOutputPath)`, and writes the new hash. When the hash matched, the step is skipped and the log says `ILC cache hit`.
5. **CheckThrowingMethods**, a task of the same step, reads what `ilc` printed about the methods it could not compile, for example one that needs an assembly the kernel does not have. `ilc` gives such a method a body that throws when it is called. In a library the kernel references, that is the warning `IL1005`, because a kernel that never calls the method runs without it. In the kernel, a plug assembly, a Cosmos assembly or a .NET one, it is the error `IL1005`, and the build fails. A build that skips the compilation does not repeat the warnings.
6. The native binary is ready for further packaging, such as bootloader integration.

---

## Outputs

- Response file: `$(IntermediateOutputPath)/cosmos/native/$(AssemblyName).ilc.rsp` listing inputs, references, and ILCompiler options.
- Native object: `$(IntermediateOutputPath)/cosmos/native/$(AssemblyName).o` produced by `CompileWithIlc` for linking.
- Cache key: `$(IntermediateOutputPath)/cosmos/native/.ilc-hash`, the hash of the inputs the object was compiled from.

Notes:
- Reference assemblies resolved by ILC are located under `$(IntermediateOutputPath)/cosmos/ref/` and come from the Patcher step.

---

## Related components

- [`Cosmos.Build.Ilc`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Ilc)
- [`Cosmos.Build.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Build.Patcher)
- [`Cosmos.Patcher`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Patcher)
