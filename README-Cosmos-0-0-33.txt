Cosmos OS incremental source update 0.0.33
==========================================
Base update: Cosmos-0-0-32.zip
Branch: Multi-Kernel-Development

This is a changed-files ZIP for the existing UpdateAndRun.bat updater.

Change:
  src/Cosmos.Kernel.Core/Runtime/.editorconfig
  Classify intentional CA2201 exceptions in four NativeAOT runtime files.
  Runtime exports and the exception-ID dispatcher must construct actual
  NullReferenceException, IndexOutOfRangeException and OutOfMemoryException
  instances. Replacing them would alter runtime semantics. The exception
  therefore applies to these four files only; CA2201 remains active elsewhere.

This does not modify runtime code, suppress IDE0060, or fix the NAOT0007
layering diagnostic. Compilation and QEMU have not been run here.

Verification: ZIP manifest layout checked against UpdateAndBuild.bat source.
