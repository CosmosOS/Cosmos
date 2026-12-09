Cosmos Gen3 Multi-Kernel 6.7.3 - Source warning repair / GitHub commit command
============================================================================
Release type: changed-files update (apply on top of the previous Cosmos source)
Target: C:\OSDev\Cosmos-Git

COMMANDS
  UpdateAndRun.bat          Install the newest ZIP, rebuild, run QEMU only if build succeeds
  UpdateAndRun.bat run      Launch newest existing ISO, without updating or building
  UpdateAndRun.bat commit   Commit local source and push to GitHub, no build or QEMU
  UpdateAndBuild.bat        Install and build, without QEMU

COMMIT DETAILS
  Repository: https://github.com/ProjectLithos/Cosmos
  Branch: Multi-Kernel-Development (the command refuses an unexpected branch)
  Remote: origin (the command refuses an unexpected repository URL)
  Stages changed and new source files, respecting .gitignore and excluding
  build logs, generated artifacts and ISO/package files. Creates a local commit,
  then runs a normal push (never --force). If remote has changed, Git rejects
  the push and leaves the local commit untouched. Uses local Git for Windows
  credentials; it does not use the connected ChatGPT account.

SOURCE FIXES IN THIS RELEASE
  - Make the scheduler OnTick current-thread contract nullable; its policy
    already handled the null case.
  - Guard keyboard queues and routed keyboard events against null returns.
  - Move WAV format-field stack allocation outside the chunk walk loop.
  - Use the initialized graphics console instance in the DevKernel worker.
  - Make an RentedMemory disposal idempotent; correct ring enumerator init.
  - Implement bounds-checked overlapping upward memory moves; correct
    selected memory buffer bounds checks.
  - Correct a number of specific exception types in memory, networking and
    graphics without modifying their error condition triggers.
  - Fix MaskedAddress equality/hash members that threw unconditionally.
  - Correct nullable address comparisons and optional network diagnostic text.
  - Clarify third-party nullable *annotations* context without disabling
    analysis for the rest of the program.
  - Fix generated version source annotation, documentation, and unused
    RuntimeExportAttribute constructor input.
  - Correct Limine pack exclusions and attempt the NuGet multiarch empty-lib
    marker. The actual NuGet warning result requires a Windows build.

BUILD OUTPUT
  The PowerShell transcript remains at Logs\BuildOutput.txt. A new,
  independently captured Logs\BuildNativeOutput.txt records native compiler
  stdout and stderr. The native content is appended to BuildOutput.txt in a
  clearly marked section and a warning count is printed at the end. Some
  transcript lines may duplicate that appended native section.

IMPORTANT: ZERO-WARNING BUILD IS THE TARGET, NOT A CLAIM ABOUT THIS ZIP.
  The user-supplied 6.7.2 build emitted 697 warnings (358 distinct diagnostics).
  Many of those are runtime ABI parameter warnings, intentional runtime
  exception constructors, exposed mutable-array APIs, and vendored .NET
  runtime warnings. They have NOT all been resolved in 6.7.3; no global
  NoWarn or WarnAsError bypass was added. Do not mistake the build's success
  for complete runtime or architecture validation.

VERIFICATION PERFORMED
  - Offline XML, source-contract, ZIP manifest, launcher control-flow and
    GitHub commit-path checks passed.
  - Existing foundation verifier and all 10 runtime-audit tests passed.
  - Windows dotnet build/pack/publish and QEMU boot were NOT run here.
  - A clean 0-warning/0-error Windows build has NOT been confirmed.

Install: Place Cosmos-6-7-3.zip in Documents\Downloads or Downloads, then
run UpdateAndRun.bat (or UpdateAndBuild.bat for build-only).
