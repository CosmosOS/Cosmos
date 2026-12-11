Cosmos OS 0.0.68 — Brace native SMP verification conditions

Fix nine IDE0011 diagnostics from 0.0.67 in examples/DevKernel/Commands/SmpCommands.cs.
All conditional statements in VerifyNativeSmp now have explicit braces.
The SMP tests, hardware IPI implementation, public API, runtime, and on-disk
state remain unchanged. No diagnostic rules are suppressed.

Install this delta with UpdateAndRun.bat from C:\OSDev\Cosmos-Git.
Automatic QEMU launch remains gated by the zero-warning diagnostics audit.

Suggested commit: Cosmos 0.0.68: Fix IDE0011 brace errors in SMP verification

Validation: source review, ZIP CRC and SHA-256 manifest only. No Windows build
or QEMU test was performed for this delta.
