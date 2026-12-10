Cosmos OS 0.0.23 - NativeAOT ABI-preserving runtime and interop corrections
==========================================================================

Incremental update for an installed Cosmos Gen3 Multi-Kernel checkout that has
applied releases up to 0.0.22. Place Cosmos-0-0-23.zip in Downloads and run
the existing UpdateAndRun.bat. The updater and its run/commit modes are not
modified. Base packages must be rebuilt because the Core and Plugs sources
change. No .gitignore, QEMU, fixed-disk or Users volume settings are changed.

Meaningful runtime corrections
-----------------------------
1. RhTypeCast_CheckCastAny now checks actual assignability, including the
   existing NativeAOT variance rules, before accepting an object. Null still
   passes a castclass check; incompatible non-null values throw InvalidCast.
2. RhUnbox2 now rejects null and incompatible boxed types using the same
   primitive/enum equivalence cases as the vendored NativeAOT Runtime.Base.
   Its original calling convention and return-data layout remain unchanged.
3. RhpGetClasslibFunctionFromCodeAddress now consults the initialised kernel
   image's TypeManager callback table instead of always returning null. A
   null code address or uninitialised module registry still returns null.
   Cosmos currently links one native kernel image; separate dynamically
   loaded executable code ranges would need additional address lookup.
4. RhGetOSModuleFromPointer no longer claims a null pointer has an owner.
5. RhGetGcCollectionCount distinguishes the currently unsupported special/
   background collection counter from regular generation-0 collections.
6. Frozen heap reserve/commit now reject zero-length and >32-bit-size
   requests. The current backing Heap.Alloc takes a 32-bit size, so blindly
   casting a larger reservation could underallocate memory.

Native interoperability hardening
---------------------------------
7. SystemNative_Socket rejects null output pointers and malformed family,
   type and protocol values; it still reports EAFNOSUPPORT for otherwise
   valid requests because Cosmos has no native BSD-socket backing service.
   This is NOT a claim of native socket support. The separate managed socket
   plugs remain unchanged.
8. Socket event-port creation, buffer allocation and wait/poll operations
   validate pointer/count/timeout arguments. Close/free no longer falsely
   report that nonexistent non-null resources were released successfully.
9. Native network-interface enumeration returns EFAULT instead of writing
   through null output pointers. An empty interface table remains supported.

Warnings and validation
-----------------------
This release changes real logic rather than inserting `_ = parameter` or
suppressing warnings. It targets at least 18 IDE0060 parameter sites seen in
the partial 0.0.17 build logs, but there has been no full Windows compile
against 0.0.22 or this delta in the delivery environment. Do not consider
any warning reduction verified until UpdateAndRun.bat builds the full tree.
Many fixed-signature native BSD-socket and memory-mapping exports remain
intentionally unimplemented: they require real backend work, not fake uses of
parameters. No warning category is hidden.

Source validation: 11 new NativeAOT contract tests passed; the carried-forward
release checks passed except for one which needs UpdateAndRun.bat (not present
in the archived source snapshot). Foundation structural verification passed.
Windows C# compilation, linking and QEMU boot have NOT been run here.

IMPORTANT: Preserve the native runtime ABI. Do not strip required parameter
lists or substitute incorrect exception types to remove diagnostics.
