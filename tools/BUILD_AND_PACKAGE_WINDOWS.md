# Cosmos Gen3 Windows package and ISO build

Run from your Git-managed Cosmos directory (`C:\OSDev\Cosmos-Git`).

This helper uses the Cosmos repository's existing multi-architecture packaging
rules. It does not change `global.json`, delete prior artifacts, commit, push,
or launch QEMU. It **does** download Limine if absent, generate/update local
NuGet packages, and invalidate cached copies of only the current Cosmos package
version when publishing DevKernel.

## Full build and ISO

In Windows PowerShell (or from CMD invoking `powershell.exe`):

```powershell
cd C:\OSDev\Cosmos-Git
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\BuildCosmos-Windows.ps1
```

Use the following when both Release RID-specific builds have already succeeded
and remain in `artifacts/bin/<Project>/release_linux-x64/` and
`artifacts/bin/<Project>/release_linux-arm64/`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\BuildCosmos-Windows.ps1 -UseExistingArchitectureBuilds
```

Use `-PackagesOnly` to create local NuGet packages without publishing an ISO.

Expected ISO on success: `output-x64/DevKernel.iso`.

## Dependencies

- The .NET SDK version specified by `global.json` (or its permitted roll-forward)
- `git submodule update --init --recursive` for dotnet/runtime and uACPI
- Windows native build tools (as required by Cosmos Gen3's SDK targets)
- NuGet network access for external dependencies
- Limine bootloader distribution; automatically fetched if absent

The helper packages all relevant architecture-independent build components,
`Cosmos.BCL` and `Cosmos.Kernel.Contracts`, native source bundles, x64/ARM64
bridges, both architecture variants of Core/HAL/System/Plugs/Kernel, and
`Cosmos.Sdk` before restoring/publishing DevKernel. It fails if a required
architecture DLL or package is missing rather than packaging wrong-arch files.

The helper also removes non-existent directories from the `LIB` environment
variable **for its own process only**, reporting each omitted path once.
It does not change persistent user/system settings. Missing required native
libraries will still cause a build failure if used.

## Parameter convention: avoid unused inputs

For application and driver code, remove parameters that the implementation does
not need, update call sites, and introduce meaningful overloads where different
argument sets are genuinely useful. Preserve externally required signatures
when unavoidable, using registration adapters for internal parameterless
handlers. In particular, the HD Audio interrupt handler uses `OnInterrupt()`;
its interrupt registration adapts the mandatory external context argument.
The closure is created at registration, not during interrupt delivery.

## Verification scope

The source and script were inspected and the patch's applicability checked.
No Windows `dotnet` compile or QEMU boot test has been executed by the artifact
builder. Compilation, package restoration, ISO creation and booting must be
validated on the host system. Report the first full error if a build fails.
