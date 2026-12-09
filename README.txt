Cosmos v6.2: multi-arch staging correction (apply AFTER v6.1)

Problem: `dotnet build ... -r linux-x64` writes only the top-level
Cosmos.Kernel DLL to release_linux-x64. Referenced kernel libraries
(Cosmos.Kernel.Core/HAL/System/Plugs) are built into `release`.
The prior staging script incorrectly looked for release_linux-x64 for all.

Changes:
- Stages references from release/; top-level Cosmos.Kernel from release_<RID>.
- Rebuilds and stages x64 before rebuilding and staging ARM64, avoiding
  cross-architecture mixing of shared release/ outputs.
- Adds -ResumeFromStaging to skip the lengthy base-package build stage.
- Deprecates -UseExistingArchitectureBuilds safely (ignored, forces rebuild).

Apply in Windows CMD:
  cd /d C:\OSDev\Cosmos-Git
  git apply --check "C:\Users\daves\Documents\Downloads\Cosmos_v6_2_output_path_fix.patch"
  git apply "C:\Users\daves\Documents\Downloads\Cosmos_v6_2_output_path_fix.patch"

Resume the build:
  powershell -NoProfile -ExecutionPolicy Bypass -File ".\tools\BuildCosmos-Windows.ps1" -ResumeFromStaging

If git apply reports a conflict, instead copy BuildCosmos-Windows.ps1 from
this ZIP into C:\OSDev\Cosmos-Git\tools\ to replace the existing script.
Keep a backup if you made independent edits.

No QEMU auto-start. The packaging and ISO workflow must be validated
on Windows; the patch has only been statically and git-apply tested here.
