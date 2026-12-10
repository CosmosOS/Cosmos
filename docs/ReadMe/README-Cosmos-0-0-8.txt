Cosmos 0.0.8 — Source-based warning repairs and patcher correctness

Changes in this incremental package
-----------------------------------
- Cosmos.Patcher: correct nullable FindType/FindField/FindMethod return
  contracts, validate core library search directory before using it,
  and fail explicitly when a nested type's parent is missing.
- Cosmos.Patcher: use protected collection properties instead of exposing
  mutable public instance fields (CA1051); use specific invalid-IL
  exceptions (CA2201), guard cast optimisation from invalid operands.
- Cosmos.Patcher: remap cloned exception-handler instruction endpoints by the
  existing cloned-instruction dictionary, including valid null end markers.
  Remove a genuinely unused private parameter instead of mutating an ABI.
- Patcher code fix provider: protect nullable diagnostic properties and
  project paths, handle project metadata correctly, and correct the
  PlugReference XML selector (previously selected no references).
- Cosmos.Tools: use IReadOnlyList<string> for tool lookup commands; preserve
  the string[] type used by repeatable Spectre.Console CLI options.

Intentionally unchanged
-----------------------
- Runtime/interop ABI signatures, NativeAOT target settings and kernel linker.
- Tooling diagnostic severity and compiler warning rules (no NoWarn changes).
- The existing 0.0.z updater/commit/run modes and DEBUG log separation.

Validation limits
-----------------
Source-level and packaging checks can run without Windows. Compilation for
.NET 10 and the actual Windows/QEMU toolchain must be run on your PC to
measure remaining warnings and confirm no regressions.

To install: place Cosmos-0-0-8.zip in Downloads and run UpdateAndRun.bat.
