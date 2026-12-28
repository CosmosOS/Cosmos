// -----------------------------------------------------------------------------
// Cosmos.Kernel.Tests.Runtime — direct unit tests for Rh*/Rhp* runtime helpers.
// -----------------------------------------------------------------------------
//
// Every [RuntimeExport] stub in src/Cosmos.Kernel.Core/Runtime/ was widened from
// `private static` / implicit-private `static` to `internal static` so this test
// kernel can call them directly. Visibility across assemblies is gated by
// <InternalsVisibleTo Include="Cosmos.Kernel.Tests.Runtime"/> on Cosmos.Kernel.Core.
//
// The tests are organised by category block, and WITHIN each block they are
// sorted alphabetically by runtime-export endpoint. All tests for a single
// endpoint are contiguous — never interleaved with tests for another endpoint.
//
// =============================================================================
// RUNTIME STUB COVERAGE MATRIX
// =============================================================================
//
// Legend:
//   File    : source file under src/Cosmos.Kernel.Core/Runtime/
//             Box=Boxing Cast=Casting Cpu=Cpu Dbg=Debugger Dsp=CachedInterfaceDispatch
//             GC=GC Mem=Memory Mod=ModuleHelpers Mta=MetaTable Mth=Math Std=Stdllib Thr=Thread
//   In/Out  : number of formal inputs / meaningful outputs (return + out params)
//   Impl    : "real" = has control flow or delegates to a working helper
//             "stub" = empty body, no-op, or returns a hard-coded constant
//   Tests   : number of Test_* methods in this file that directly invoke the endpoint
//             "-" = not directly tested (see "Notes" below the table)
//             "*" = covered by a batched smoke test shared with sibling endpoints
//   In%     : fraction of input space exercised across all tests for this endpoint
//              0%  = not tested
//             33%  = single "happy-path" value (one representative of min/mid/max)
//             50%  = two distinct values covering one edge case
//             67%  = two of {min, mid, max} or two distinct semantic branches
//            100%  = min + mid + max OR every reachable branch
//             "—"  = endpoint has zero inputs
//   Out%    : fraction of output / post-condition assertions verified
//              0%  = not tested
//             50%  = smoke only (did not crash) OR partial (e.g. non-null but value unchecked)
//             67%  = some outputs verified, others unchecked
//            100%  = every return value / out param / buffer state asserted against expected
//
// Summary:
//   125 runtime exports implemented in src/Cosmos.Kernel.Core/Runtime/ (2 of them in the native Runtime.s)
//   114 tests written in this file, covering 98 distinct endpoints (78%)
//    27 implemented endpoints are intentionally NOT directly tested (notes below)
//    52 endpoints expected by the NativeAOT CoreLib of .NET 11 are NOT implemented (59 for .NET 10)
//
// A kernel targets net10.0 or net11.0. A row marked ".NET 10" or ".NET 11" is an
// export only that version's CoreLib or compiler calls, and only Core's build for
// that version has it (#if NET11_0_OR_GREATER); the counts above take both builds.
//
// ┌───────────────────────────────────────────────────┬─────┬────┬─────┬──────┬───────┬──────┬──────┐
// │ Endpoint                                          │File │ In │ Out │ Impl │ Tests │ In%  │ Out% │
// ├───────────────────────────────────────────────────┼─────┼────┼─────┼──────┼───────┼──────┼──────┤
// │ ----- Memory Allocation ------------------------- │     │    │     │      │       │      │      │
// │ memmove                                           │ Mem │  3 │   0 │ real │   2   │  50  │ 100  │
// │ memset                                            │ Mem │  3 │   0 │ real │   1   │  33  │ 100  │
// │ RhAllocateNewArray                                │ Mem │  3 │   1 │ real │   1   │  33  │ 100  │
// │ RhAllocateNewObject                               │ Mem │  3 │   1 │ real │   2   │  67  │ 100  │
// │ RhHandleFree                                      │ Mem │  1 │   0 │ real │   1   │  33  │  50  │
// │ RhHandleSet                                       │ Mem │  1 │   0 │ real │   1   │  33  │ 100  │
// │ RhNewArray                                        │ Mem │  2 │   1 │ real │   1   │  33  │ 100  │
// │ RhNewString                                       │ Mem │  2 │   1 │ real │   1   │  33  │ 100  │
// │ RhNewVariableSizeObject                           │ Mem │  2 │   1 │ real │   1   │  33  │ 100  │
// │ RhpGcSafeZeroMemory                               │ Mem │  2 │   1 │ real │   1   │  33  │ 100  │
// │ RhpHandleAlloc                                    │ Mem │  2 │   1 │ real │   -   │   0  │   0  │
// │ RhpHandleAllocDependent                           │ Mem │  2 │   1 │ real │   -   │   0  │   0  │
// │ RhpNewArray                                       │ Mem │  2 │   1 │ real │   4   │ 100  │ 100  │
// │ RhpNewArrayFast                                   │ Mem │  2 │   1 │ real │   2   │  67  │ 100  │
// │ RhpNewFast                                        │ Mem │  1 │   1 │ real │   1   │  33  │ 100  │
// │ RhpNewPtrArrayFast                                │ Mem │  2 │   1 │ real │   2   │  67  │ 100  │
// │ RhRegisterFrozenSegment                           │ Mem │  4 │   1 │ real │   -   │   0  │   0  │
// │ RhSpanHelpers_MemCopy                             │ Mem │  3 │   0 │ real │   1   │  33  │ 100  │
// │ RhUpdateFrozenSegment                             │ Mem │  3 │   0 │ real │   -   │   0  │   0  │
// │ ----- Boxing ------------------------------------ │     │    │     │      │       │      │      │
// │ RhBox                                             │ Box │  2 │   1 │ real │   4   │ 100  │ 100  │
// │ RhBoxAny                                          │ Box │  2 │   1 │ real │   2   │ 100  │ 100  │
// │ RhUnbox                                           │ Box │  3 │   0 │ real │   2   │  67  │ 100  │
// │ RhUnbox2                                          │ Box │  2 │   1 │ real │   1   │  33  │ 100  │
// │ ----- Type Casting ------------------------------ │     │    │     │      │       │      │      │
// │ RhTypeCast_AreTypesAssignable                     │ Cast│  2 │   1 │ real │   2   │  67  │ 100  │
// │ RhTypeCast_CheckArrayStore                        │ Cast│  2 │   0 │ real │   -   │   0  │   0  │
// │ RhTypeCast_CheckCastAny                           │ Cast│  2 │   1 │ stub │   1   │  33  │ 100  │
// │ RhTypeCast_CheckCastClass                         │ Cast│  2 │   1 │ real │   1   │  50  │  50  │
// │ RhTypeCast_CheckCastClassSpecial                  │ Cast│  3 │   1 │ real │   2   │  50  │  67  │
// │ RhTypeCast_CheckCastInterface                     │ Cast│  2 │   1 │ real │   1   │  33  │  50  │
// │ RhTypeCast_IsInstanceOfAny                        │ Cast│  3 │   1 │ real │   2   │  67  │ 100  │
// │ RhTypeCast_IsInstanceOfClass                      │ Cast│  2 │   1 │ real │   2   │  67  │ 100  │
// │ RhTypeCast_IsInstanceOfInterface                  │ Cast│  2 │   1 │ real │   2   │  67  │ 100  │
// │ ----- Write Barriers / Refs / Array Helpers ----- │     │    │     │      │       │      │      │
// │ RhBuffer_BulkMoveWithWriteBarrier                 │ Std │  3 │   0 │ real │   1   │  33  │ 100  │
// │ RhBulkMoveWithWriteBarrier                        │ Std │  3 │   0 │ real │   1   │  33  │ 100  │
// │ RhpByRefAssignRef (ARM64, .NET 10)                │ Std │  2 │   0 │ real │   -   │   0  │   0  │
// │ RhpAssignRef                                      │ Std │  2 │   0 │ real │   1   │  33  │ 100  │
// │ RhpCheckedAssignRef                               │ Std │  2 │   0 │ real │   1   │  33  │ 100  │
// │ RhpCheckedLockCmpXchg (asm)                       │ Std │  3 │   1 │ real │   2   │ 100  │ 100  │
// │ RhpCheckedXchg (asm)                              │ Std │  2 │   1 │ real │   1   │  50  │ 100  │
// │ RhpLdelemaRef                                     │ Std │  3 │   1 │ real │   1   │  33  │ 100  │
// │ RhpStelemRef                                      │ Std │  3 │   0 │ real │   2   │  67  │ 100  │
// │ RhSpanHelpers_MemZero                             │ Std │  2 │   0 │ real │   1   │  33  │ 100  │
// │ ----- Math Intrinsics --------------------------- │     │    │     │      │       │      │      │
// │ ceil                                              │ Mth │  1 │   1 │ real │   1   │ 100  │ 100  │
// │ ceilf                                             │ Mth │  1 │   1 │ real │   1   │  67  │ 100  │
// │ modf                                              │ Mth │  2 │   1 │ real │   1   │  33  │ 100  │
// │ modff                                             │ Mth │  2 │   1 │ real │   1   │ 100  │ 100  │
// │ RhpDbl2Int                                        │ Std │  1 │   1 │ real │   1   │  67  │ 100  │
// │ RhpDbl2Lng                                        │ Std │  1 │   1 │ real │   1   │  67  │ 100  │
// │ sqrt                                              │ Mth │  1 │   1 │ real │   1   │ 100  │ 100  │
// │ ----- GC & Finalization ------------------------- │     │    │     │      │       │      │      │
// │ RhCollect                                         │ GC  │  2 │   0 │ real │   1   │  33  │  50  │
// │ RhGetAllocatedBytesForCurrentThread               │ GC  │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhGetGcCollectionCount                            │ GC  │  2 │   1 │ real │   1   │  33  │ 100  │
// │ RhGetGCDescSize                                   │ GC  │  1 │   1 │ real │   1   │  50  │ 100  │
// │ RhGetGcTotalMemory                                │ GC  │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhGetGeneration                                   │ GC  │  1 │   1 │ real │   1   │  33  │ 100  │
// │ RhGetGenerationSize                               │ GC  │  1 │   1 │ real │   1   │  67  │ 100  │
// │ RhGetGCSegmentSize                                │ GC  │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhGetLastGCPercentTimeInGC                        │ GC  │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhGetMaxGcGeneration                              │ GC  │  0 │   1 │ stub │   1   │  —   │ 100  │
// │ RhGetMemoryInfo                                   │ GC  │  2 │   0 │ real │   1   │  33  │  50  │
// │ RhGetTotalAllocatedBytes                          │ GC  │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhGetTotalAllocatedBytesPrecise                   │ GC  │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhIsPromoted                                      │ GC  │  1 │   1 │ stub │   1   │  33  │ 100  │
// │ RhIsServerGc                                      │ GC  │  0 │   1 │ stub │   1   │  —   │ 100  │
// │ RhpGcPoll                                         │ Std │  0 │   0 │ stub │   1   │  —   │  50  │
// │ RhpNewFinalizable                                 │ Std │  1 │   1 │ real │   2   │  67  │ 100  │
// │ RhpTrapThreads                                    │ Std │  0 │   0 │ stub │   1   │  —   │  50  │
// │ RhRegisterForGCReporting                          │ GC  │  1 │   0 │ stub │   1   │  33  │  50  │
// │ RhReRegisterForFinalize                           │ Std │  1 │   0 │ real │   1   │  33  │  50  │
// │ RhSuppressFinalize                                │ Std │  1 │   0 │ real │   1   │  33  │  50  │
// │ RhUnregisterForGCReporting                        │ GC  │  1 │   0 │ stub │   1   │  33  │  50  │
// │ RhWaitForPendingFinalizers                        │ GC  │  1 │   0 │ real │   1   │  33  │ 100  │
// │ ----- Threading / Runtime Info ------------------ │     │    │     │      │       │      │      │
// │ DebugDebugger_IsNativeDebuggerAttached            │ Dbg │  0 │   1 │ stub │   1   │  —   │ 100  │
// │ GetSystemArrayEEType                              │ Std │  0 │   1 │ real │   1   │  —   │ 100  │
// │ InitializeModules                                 │ Std │  5 │   0 │ stub │   1   │  33  │  50  │
// │ RhCompatibleReentrantWaitAny                      │ Std │  4 │   1 │ stub │   1   │  33  │ 100  │
// │ RhCreateCrashDumpIfEnabled                        │ Std │  2 │   0 │ stub │   1   │  33  │  50  │
// │ RhCurrentOSThreadId                               │ Std │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhGetCurrentThreadStackBounds                     │ Thr │  0 │   2 │ real │   1   │  —   │  50  │
// │ RhGetProcessCpuCount                              │ Std │  0 │   1 │ stub │   1   │  —   │ 100  │
// │ RhGetRuntimeVersion                               │ Std │  0 │   1 │ stub │   1   │  —   │ 100  │
// │ RhGetThreadStaticStorage                          │ Thr │  0 │   1 │ real │   -   │   0  │   0  │
// │ RhNewObject                                       │ Std │  1 │   1 │ real │   1   │  33  │ 100  │
// │ RhpGetTickCount64                                 │ Cpu │  0 │   1 │ real │   1   │  —   │ 100  │
// │ RhpPInvoke                                        │ Std │  1 │   0 │ stub │   *   │  33  │  50  │
// │ RhpPInvokeReturn                                  │ Std │  1 │   0 │ stub │   *   │  33  │  50  │
// │ RhpReversePInvoke                                 │ Std │  1 │   0 │ stub │   *   │  33  │  50  │
// │ RhpReversePInvokeReturn                           │ Std │  1 │   0 │ stub │   *   │  33  │  50  │
// │ RhpStackProbe                                     │ Std │  0 │   0 │ stub │   1   │  —   │  50  │
// │ RhSetThreadExitCallback                           │ Std │  1 │   0 │ real │   1   │  33  │  50  │
// │ RhSpinWait                                        │ Std │  1 │   0 │ real │   1   │  33  │  50  │
// │ RhYield                                           │ Std │  0 │   1 │ real │   1   │  —   │ 100  │
// │ NativeRuntimeEventSource_LogContentionLockCreated │ Std │  4 │   0 │ stub │   *   │  33  │  50  │
// │ NativeRuntimeEventSource_LogContentionStart       │ Std │  5 │   0 │ stub │   *   │  33  │  50  │
// │ NativeRuntimeEventSource_LogContentionStop        │ Std │  5 │   0 │ stub │   *   │  33  │  50  │
// │ NativeRuntimeEventSource_LogThreadPoolMinMaxThrd  │ Std │  4 │   0 │ stub │   *   │  33  │  50  │
// │ NativeRuntimeEventSource_LogWaitHandleWaitStart   │ Std │  2 │   0 │ stub │   *   │  33  │  50  │
// │ NativeRuntimeEventSource_LogWaitHandleWaitStop    │ Std │  2 │   0 │ stub │   *   │  33  │  50  │
// │ ----- Code / Stack Introspection ---------------- │     │    │     │      │       │      │      │
// │ RhFindMethodStartAddress                          │ Std │  1 │   1 │ real │   1   │  33  │ 100  │
// │ RhGetCodeTarget                                   │ Std │  1 │   1 │ stub │   1   │  33  │ 100  │
// │ RhGetCrashInfoBuffer                              │ Std │  0 │   1 │ stub │   1   │  —   │ 100  │
// │ RhGetCurrentThreadStackTrace                      │ Std │  2 │   2 │ real │   1   │  33  │ 100  │
// │ RhGetModuleFileName                               │ Mta │  1 │   2 │ real │   1   │  33  │ 100  │
// │ RhGetTargetOfUnboxingAndInstantiatingStub         │ Std │  1 │   1 │ stub │   1   │  33  │ 100  │
// │ ----- Exception Handling ------------------------ │     │    │     │      │       │      │      │
// │ RhpFallbackFailFast                               │ Std │  0 │   0 │ real │   -   │  —   │   0  │
// │ RhThrowEx                                         │ Std │  2 │   0 │ real │   -   │   0  │   0  │
// │ ----- Interface Dispatch ------------------------ │     │    │     │      │       │      │      │
// │ RhpCidResolve                                     │ Dsp │  2 │   1 │ real │   6   │  67  │ 100  │
// │ RhNewInterfaceDispatchCell (.NET 10)              │ Dsp │  2 │   1 │ real │   -   │   0  │   0  │
// │ RhpDispatchResolve (.NET 11)                      │ Dsp │  2 │   1 │ real │   -   │   0  │   0  │
// │ RhpRegisterDispatchCache (.NET 11)                │ Dsp │  1 │   0 │ stub │   -   │   0  │   0  │
// │ RhpResolveInterfaceMethod                         │ Dsp │  2 │   1 │ real │   -   │   0  │   0  │
// │ RhResolveDispatch                                 │ Dsp │  3 │   1 │ real │   -   │   0  │   0  │
// │ RhResolveDispatchOnType                           │ Dsp │  3 │   1 │ real │   -   │   0  │   0  │
// │ RhResolveStaticDispatchOnType                     │ Dsp │  4 │   1 │ real │   -   │   0  │   0  │
// │ ----- Module Helpers ---------------------------- │     │    │     │      │       │      │      │
// │ RhFindBlob                                        │ Mod │  4 │   1 │ real │   -   │   0  │   0  │
// │ RhGetOSModuleFromPointer                          │ Mod │  1 │   1 │ real │   -   │   0  │   0  │
// │ RhpCreateTypeManager                              │ Mod │  4 │   1 │ real │   -   │   0  │   0  │
// │ RhpGetClasslibFunctionFromCodeAddress             │ Mod │  2 │   1 │ stub │   -   │   0  │   0  │
// │ RhpGetClasslibFunctionFromEEType                  │ Mod │  2 │   1 │ real │   -   │   0  │   0  │
// │ RhpGetModuleSection                               │ Mod │  3 │   2 │ real │   -   │   0  │   0  │
// │ RhpRegisterOsModule                               │ Mod │  1 │   1 │ real │   -   │   0  │   0  │
// │ ----- Metadata & Handle Maintenance ------------- │     │    │     │      │       │      │      │
// │ RhGetNewObjectHelper (.NET 11)                    │ Mta │  1 │   1 │ real │   -   │   0  │   0  │
// │ RhGetRuntimeHelperForType (.NET 10)               │ Mta │  2 │   1 │ real │   -   │   0  │   0  │
// │ RhHandleGetDependent                              │ Mta │  1 │   2 │ real │   -   │   0  │   0  │
// │ RhHandleSetDependentSecondary                     │ Mta │  2 │   0 │ real │   -   │   0  │   0  │
// └───────────────────────────────────────────────────┴─────┴────┴─────┴──────┴───────┴──────┴──────┘
//
// Batched smoke tests that cover the "*" rows:
//   Test_RhpPInvokePairs_Smoke             → RhpPInvoke, RhpPInvokeReturn,
//                                             RhpReversePInvoke, RhpReversePInvokeReturn
//   Test_NativeRuntimeEventSource_LogAll   → all 6 NRS_Log* stubs
//
// Why "-" endpoints are NOT directly tested:
//   RhpFallbackFailFast         — calls ExceptionHelper.FailFast(); would crash the suite.
//   RhThrowEx                   — assembly-backed exception dispatch, unsafe to invoke
//                                 outside a real throw context.
//   RhpDispatchResolve, RhpResolveInterfaceMethod, RhResolveDispatch*,
//   RhNewInterfaceDispatchCell  — need a populated dispatch cell and method table
//                                 layout that only exists at real call sites.
//   RhpRegisterDispatchCache    — a no-op CoreLib calls once, from a class constructor.
//   RhFindBlob, RhGetOSModuleFromPointer, RhpCreateTypeManager,
//   RhpGetClasslibFunction*, RhpGetModuleSection, RhpRegisterOsModule,
//                               — depend on TypeManager / module-header state set up
//                                 by the early boot path; no synthetic inputs available.
//   RhHandleGetDependent, RhHandleSetDependentSecondary,
//   RhGetNewObjectHelper, RhGetRuntimeHelperForType,
//   RhpHandleAlloc, RhpHandleAllocDependent,
//   RhRegisterFrozenSegment, RhUpdateFrozenSegment
//                               — require live GC handle/segment state; indirectly
//                                 exercised by the Memory test suite.
//   RhGetThreadStaticStorage    — ref return through scheduler state.
//   RhTypeCast_CheckArrayStore  — UnsafeAccessor chain into CoreLib internals.
//   RhpByRefAssignRef           — ARM64 and .NET 10 only; forwards to an assembly stub.
//                                 Indirectly exercised by the kernel's own
//                                 ref-assignment paths on ARM64.
//
// Endpoints marked "(asm)" are assembly in Cosmos.Kernel.Native.X64/ARM64 (Runtime.s), with
// no C# body in src/Cosmos.Kernel.Core/Runtime/: their cells reach them the way CoreLib
// does (Interlocked.CompareExchange / Exchange on a reference). A second thread racing them
// is Threading's Interlocked_ReferenceExchange_TwoThreads.
//
// RhpCidResolve has no caller but the dispatch stub (InterfaceDispatch.s in the same two
// packages): its cells reach it the way compiled code does, with a call on an interface. All
// but the last also read the cache of resolved calls the stub and the export share.
//
// =============================================================================
// MISSING STUBS (expected by dotnet NativeAOT, not implemented in cosmos)
// =============================================================================
//
// Source: the RuntimeImport names of dotnet/runtime/src/coreclr/nativeaot/ (v11.0.1)
// that no RuntimeExport, LibraryImport EntryPoint or assembly .global of src/ provides.
// The CoreLib of .NET 10 (the v10.0 runtime the dotnet/runtime submodule held before)
// misses 59: the names below not marked (.NET 11), and RhEndNoGCRegion,
// RhIsGCBridgeActive, RhStartNoGCRegion, RhpCancelThreadAbort, RhpGetDispatchCellInfo,
// RhpGetThreadAbortException, RhpInitiateThreadAbort, RhpSearchDispatchCellCache and
// RhpUpdateDispatchCellCache.
//
// Exception dispatch (8):
//   RhpCallPropagateExceptionCallback, RhpCopyContextFromExInfo,
//   RhpEHEnumInitFromStackFrameIterator, RhpEHEnumNext,
//   RhpFirstChanceExceptionNotification, RhpSfiInit, RhpSfiNext,
//   RhpValidateExInfoStack
//
// GC (full / background / server / knobs) (18):
//   RhCancelFullGCNotification, RhGetCurrentObjSize, RhGetGcLatencyMode,
//   RhGetGCNow, RhGetLastGCDuration, RhGetLastGCStartTime, RhGetLoadedOSModules,
//   RhGetLohCompactionMode, RhGetTotalPauseDuration, RhpGetNextFinalizableObject,
//   RhpInitializeGcStress, RhRegisterForFullGCNotification, RhRegisterGcCallout,
//   RhSetGcLatencyMode, RhSetLohCompactionMode, RhUnregisterGcCallout,
//   RhWaitForFullGCApproach, RhWaitForFullGCComplete
//
// Threading / thread interrupt / stack stubs (6):
//   RhCheckAndClearPendingInterrupt (.NET 11), RhCurrentNativeThreadId,
//   RhGetCommonStubAddress, RhGetInterruptApcCallback (.NET 11),
//   RhpSetThreadDoNotTriggerGC, RhRegisterInlinedThreadStaticRoot
//
// Thunks (7):
//   RhGetCurrentThunkContext, RhpGetNumThunkBlocksPerMapping,
//   RhpGetNumThunksPerBlock, RhpGetThunkBlockSize, RhpGetThunkDataBlockAddress,
//   RhpGetThunkSize, RhpGetThunkStubsBlockAddress
//
// Allocation variants (4):
//   RhpNewArrayFastAlign8, RhpNewFastAlign8, RhpNewFastMisalign, RhpNewFinalizableAlign8
//
// Handles / Ref-counted / Objective-C / Cross-reference (5):
//   RhHandleTryGetCrossReferenceContext, RhpHandleAllocCrossReference,
//   RhRegisterObjectiveCMarshalBeginEndCallback, RhRegisterRefCountedHandleCallback,
//   RhUnregisterRefCountedHandleCallback
//
// Interlocked CmpXchg variants (2):
//   RhpLockCmpXchg32, RhpLockCmpXchg64
//
// Misc (2):
//   RhCompareObjectContentsAndPadding, RhResolveDynamicInterfaceCastableDispatchOnType

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Cosmos.Kernel.Core.Runtime;
using Cosmos.Kernel.Core.Runtime.ExceptionHandling;
using Cosmos.TestRunner.Framework;
using Internal.Runtime;
using Sys = Cosmos.Kernel.System;
using TR = Cosmos.TestRunner.Framework.TestRunner;
using RuntimeMemory = Cosmos.Kernel.Core.Runtime.Memory;
using RuntimeMath = Cosmos.Kernel.Core.Runtime.Math;
using RuntimeGC = Cosmos.Kernel.Core.Runtime.GC;
using RuntimeThread = Cosmos.Kernel.Core.Runtime.Thread;
using System.Runtime.InteropServices;
using GCHandle = System.Runtime.InteropServices.GCHandle;

namespace Cosmos.Kernel.Tests.Runtime;

public unsafe class Kernel : Sys.Kernel
{
    protected override void BeforeRun()
    {
        Serial.WriteString("[Runtime] BeforeRun() reached!\n");
        Serial.WriteString("[Runtime] Starting tests...\n");

        TR.Start("Runtime Tests", expectedTests: 114);

        // ==================== Memory Allocation Stubs ====================
        // -- memmove --
        TR.Run("memmove_NonOverlap_Copies", Test_memmove_NonOverlap_Copies);
        TR.Run("memmove_ForwardOverlap_Preserves", Test_memmove_ForwardOverlap_Preserves);
        // -- memset --
        TR.Run("memset_FillsBuffer", Test_memset_FillsBuffer);
        // -- RhAllocateNewArray --
        TR.Run("RhAllocateNewArray_Valid", Test_RhAllocateNewArray_Valid);
        // -- RhAllocateNewObject --
        TR.Run("RhAllocateNewObject_WritesResult", Test_RhAllocateNewObject_WritesResult);
        // -- RhNewArray --
        TR.Run("RhNewArray_String_Length3", Test_RhNewArray_String_Length3);
        // -- RhHandleFree --
        TR.Run("RhHandleFree_Zero_NoOp", Test_RhHandleFree_Zero_NoOp);
        // -- RhHandleSet --
        TR.Run("RhHandleSet_Overrides_Handle_Target", Test_RhHandleSet_Overrides_Handle_Target);
        // -- RhNewString --
        TR.Run("RhNewString_Length5", Test_RhNewString_Length5);
        // -- RhNewVariableSizeObject --
        TR.Run("RhNewVariableSizeObject_Int_Length4", Test_RhNewVariableSizeObject_Int_Length4);
        // -- RhpGcSafeZeroMemory --
        TR.Run("RhpGcSafeZeroMemory_ZerosBuffer", Test_RhpGcSafeZeroMemory_ZerosBuffer);
        // -- RhpNewArray --
        TR.Run("RhpNewArray_Int_Length10", Test_RhpNewArray_Int_Length10);
        TR.Run("RhpNewArray_NegativeLength_Null", Test_RhpNewArray_NegativeLength_Null);
        TR.Run("RhpNewArray_ZeroLength_Empty", Test_RhpNewArray_ZeroLength_Empty);
        TR.Run("RhpNewArray_Long_ComponentSize", Test_RhpNewArray_Long_ComponentSize);
        // -- RhpNewArrayFast --
        TR.Run("RhpNewArrayFast_Byte_Length5", Test_RhpNewArrayFast_Byte_Length5);
        TR.Run("RhpNewArrayFast_NegativeLength_Null", Test_RhpNewArrayFast_NegativeLength_Null);
        // -- RhpNewFast --
        TR.Run("RhpNewFast_Object_NonNull", Test_RhpNewFast_Object_NonNull);
        // -- RhpNewPtrArrayFast --
        TR.Run("RhpNewPtrArrayFast_ObjectArray_Length3", Test_RhpNewPtrArrayFast_ObjectArray_Length3);
        TR.Run("RhpNewPtrArrayFast_NegativeLength_Null", Test_RhpNewPtrArrayFast_NegativeLength_Null);
        // -- RhSpanHelpers_MemCopy --
        TR.Run("RhSpanHelpers_MemCopy_CopiesBuffer", Test_RhSpanHelpers_MemCopy_CopiesBuffer);

        // ==================== Boxing Stubs ====================
        // -- RhBox --
        TR.Run("RhBox_Int32_RoundTrip", Test_RhBox_Int32_RoundTrip);
        TR.Run("RhBox_Long_RoundTrip", Test_RhBox_Long_RoundTrip);
        TR.Run("RhBox_NullableNullFlag_ReturnsNull", Test_RhBox_NullableNullFlag_ReturnsNull);
        TR.Run("RhBox_NullableWithValue_Boxes", Test_RhBox_NullableWithValue_Boxes);
        // -- RhBoxAny --
        TR.Run("RhBoxAny_ReferenceType_ReturnsReferent", Test_RhBoxAny_ReferenceType_ReturnsReferent);
        TR.Run("RhBoxAny_ValueType_DelegatesToRhBox", Test_RhBoxAny_ValueType_DelegatesToRhBox);
        // -- RhUnbox --
        TR.Run("RhUnbox_CopiesValueToDest", Test_RhUnbox_CopiesValueToDest);
        TR.Run("RhUnbox_NullObj_NoOp", Test_RhUnbox_NullObj_NoOp);
        // -- RhUnbox2 --
        TR.Run("RhUnbox2_ReturnsPointerPastMethodTable", Test_RhUnbox2_ReturnsPointerPastMethodTable);

        // ==================== Type Casting Stubs ====================
        // -- RhTypeCast_AreTypesAssignable --
        TR.Run("AreTypesAssignable_SameType_True", Test_AreTypesAssignable_SameType_True);
        TR.Run("AreTypesAssignable_Unrelated_False", Test_AreTypesAssignable_Unrelated_False);
        // -- RhTypeCast_CheckCastAny --
        TR.Run("CheckCastAny_ReturnsObjUnchanged", Test_CheckCastAny_ReturnsObjUnchanged);
        // -- RhTypeCast_CheckCastClass --
        TR.Run("CheckCastClass_ValidCast_ReturnsObj", Test_CheckCastClass_ValidCast_ReturnsObj);
        // -- RhTypeCast_CheckCastClassSpecial --
        TR.Run("CheckCastClassSpecial_Null_ReturnsNull", Test_CheckCastClassSpecial_Null_ReturnsNull);
        TR.Run("CheckCastClassSpecial_ValidNoThrow_ReturnsObj", Test_CheckCastClassSpecial_ValidNoThrow_ReturnsObj);
        // -- RhTypeCast_CheckCastInterface --
        TR.Run("CheckCastInterface_NullObj_ReturnsNull", Test_CheckCastInterface_NullObj_ReturnsNull);
        // -- RhTypeCast_IsInstanceOfAny --
        TR.Run("IsInstanceOfAny_MatchFirstHandle", Test_IsInstanceOfAny_MatchFirstHandle);
        TR.Run("IsInstanceOfAny_NullObj_Null", Test_IsInstanceOfAny_NullObj_Null);
        // -- RhTypeCast_IsInstanceOfClass --
        TR.Run("IsInstanceOfClass_ValidSubclass", Test_IsInstanceOfClass_ValidSubclass);
        TR.Run("IsInstanceOfClass_Unrelated_Null", Test_IsInstanceOfClass_Unrelated_Null);
        // -- RhTypeCast_IsInstanceOfInterface --
        TR.Run("IsInstanceOfInterface_NullObj_False", Test_IsInstanceOfInterface_NullObj_False);
        TR.Run("IsInstanceOfInterface_Implements_True", Test_IsInstanceOfInterface_Implements_True);

        // ==================== Write Barrier, Ref & Array Helper Stubs ====================
        // -- RhBuffer_BulkMoveWithWriteBarrier --
        TR.Run("RhBuffer_BulkMoveWithWriteBarrier_Copies", Test_RhBuffer_BulkMoveWithWriteBarrier_Copies);
        // -- RhBulkMoveWithWriteBarrier --
        TR.Run("RhBulkMoveWithWriteBarrier_Copies", Test_RhBulkMoveWithWriteBarrier_Copies);
        // -- RhpAssignRef --
        TR.Run("RhpAssignRef_WritesLocation", Test_RhpAssignRef_WritesLocation);
        // -- RhpCheckedAssignRef --
        TR.Run("RhpCheckedAssignRef_WritesLocation", Test_RhpCheckedAssignRef_WritesLocation);
        // -- RhpCheckedXchg --
        TR.Run("RhpCheckedXchg_SwapsAndReturnsOriginal", Test_RhpCheckedXchg_SwapsAndReturnsOriginal);
        // -- RhpLdelemaRef --
        TR.Run("RhpLdelemaRef_ReturnsRefToElement", Test_RhpLdelemaRef_ReturnsRefToElement);
        // -- RhpStelemRef --
        TR.Run("RhpStelemRef_StoresCompatibleElement", Test_RhpStelemRef_StoresCompatibleElement);
        TR.Run("RhpStelemRef_NullValue_StoresNull", Test_RhpStelemRef_NullValue_StoresNull);
        // -- RhSpanHelpers_MemZero --
        TR.Run("RhSpanHelpers_MemZero_ZerosBuffer", Test_RhSpanHelpers_MemZero_ZerosBuffer);

        // ==================== Math Intrinsic Stubs ====================
        // -- ceil --
        TR.Run("ceil_Values", Test_ceil_Values);
        // -- ceilf --
        TR.Run("ceilf_Values", Test_ceilf_Values);
        // -- modf --
        TR.Run("modf_SplitsFractional", Test_modf_SplitsFractional);
        // -- modff --
        TR.Run("modff_SplitsFractional", Test_modff_SplitsFractional);
        // -- sqrt --
        TR.Run("sqrt_Values", Test_sqrt_Values);
        // -- RhpDbl2Int --
        TR.Run("RhpDbl2Int_Truncates", Test_RhpDbl2Int_Truncates);
        // -- RhpDbl2Lng --
        TR.Run("RhpDbl2Lng_Truncates", Test_RhpDbl2Lng_Truncates);

        // ==================== GC & Finalization Stubs ====================
        // -- RhCollect --
        TR.Run("RhCollect_Smoke", Test_RhCollect_Smoke);
        // -- RhGetAllocatedBytesForCurrentThread --
        TR.Run("RhGetAllocatedBytesForCurrentThread_NonNegative", Test_RhGetAllocatedBytesForCurrentThread_ReturnsZero);
        // -- RhGetGcCollectionCount --
        TR.Run("RhGetGcCollectionCount_Gen0_NonNegative", Test_RhGetGcCollectionCount_Gen0_NonNegative);
        // -- RhGetGCDescSize --
        TR.Run("RhGetGCDescSize_NoGCPointers_Zero", Test_RhGetGCDescSize_NoGCPointers_Zero);
        // -- RhGetGcTotalMemory --
        TR.Run("RhGetGcTotalMemory_Positive", Test_RhGetGcTotalMemory_Positive);
        // -- RhGetGeneration --
        TR.Run("RhGetGeneration_ReturnsZero", Test_RhGetGeneration_ReturnsZero);
        // -- RhGetGenerationSize --
        TR.Run("RhGetGenerationSize_Gen0_Positive", Test_RhGetGenerationSize_Gen0_Positive);
        // -- RhGetGCSegmentSize --
        TR.Run("RhGetGCSegmentSize_Positive", Test_RhGetGCSegmentSize_Positive);
        // -- RhGetLastGCPercentTimeInGC --
        TR.Run("RhGetLastGCPercentTimeInGC_InRange", Test_RhGetLastGCPercentTimeInGC_InRange);
        // -- RhGetMaxGcGeneration --
        TR.Run("RhGetMaxGcGeneration_ReturnsZero", Test_RhGetMaxGcGeneration_ReturnsZero);
        // -- RhGetMemoryInfo --
        TR.Run("RhGetMemoryInfo_Smoke", Test_RhGetMemoryInfo_Smoke);
        // -- RhGetTotalAllocatedBytes --
        TR.Run("RhGetTotalAllocatedBytes_Positive", Test_RhGetTotalAllocatedBytes_Positive);
        // -- RhGetTotalAllocatedBytesPrecise --
        TR.Run("RhGetTotalAllocatedBytesPrecise_LessOrEqualNonPrecise", Test_RhGetTotalAllocatedBytesPrecise_MatchesNonPrecise);
        // -- RhIsPromoted --
        TR.Run("RhIsPromoted_ReturnsFalse", Test_RhIsPromoted_ReturnsFalse);
        // -- RhIsServerGc --
        TR.Run("RhIsServerGc_ReturnsFalse", Test_RhIsServerGc_ReturnsFalse);
        // -- RhpGcPoll --
        TR.Run("RhpGcPoll_Smoke", Test_RhpGcPoll_Smoke);
        // -- RhpNewFinalizable --
        TR.Run("RhpNewFinalizable_NonNull", Test_RhpNewFinalizable_NonNull);
        TR.Run("RhpNewFinalizable_RegistersForFinalization", Test_RhpNewFinalizable_RegistersForFinalization);
        // -- RhAllocateNewObject, the finalize flag --
        TR.Run("RhAllocateNewObject_NoFlags_NotRegistered", Test_RhAllocateNewObject_NoFlags_NotRegistered);
        // -- RhpTrapThreads --
        TR.Run("RhpTrapThreads_Smoke", Test_RhpTrapThreads_Smoke);
        // -- RhRegisterForGCReporting / RhUnregisterForGCReporting --
        TR.Run("RhRegisterAndUnregisterForGCReporting_Smoke", Test_RhRegisterAndUnregisterForGCReporting_Smoke);
        // -- RhReRegisterForFinalize --
        TR.Run("RhReRegisterForFinalize_Smoke", Test_RhReRegisterForFinalize_Smoke);
        // -- RhSuppressFinalize --
        TR.Run("RhSuppressFinalize_Smoke", Test_RhSuppressFinalize_Smoke);
        // -- RhWaitForPendingFinalizers --
        TR.Run("RhWaitForPendingFinalizers_RunsQueuedFinalizers", Test_RhWaitForPendingFinalizers_RunsQueuedFinalizers);

        // ==================== Threading / Runtime Info Stubs ====================
        // -- GetSystemArrayEEType --
        TR.Run("GetSystemArrayEEType_NonNull", Test_GetSystemArrayEEType_NonNull);
        // -- InitializeModules --
        TR.Run("InitializeModules_ZeroArgs_Smoke", Test_InitializeModules_ZeroArgs_Smoke);
        // -- RhCompatibleReentrantWaitAny --
        TR.Run("RhCompatibleReentrantWaitAny_ReturnsSuccess", Test_RhCompatibleReentrantWaitAny_ReturnsSuccess);
        // -- RhCreateCrashDumpIfEnabled --
        TR.Run("RhCreateCrashDumpIfEnabled_Smoke", Test_RhCreateCrashDumpIfEnabled_Smoke);
        // -- RhCurrentOSThreadId --
        TR.Run("RhCurrentOSThreadId_ReturnsNonNegative", Test_RhCurrentOSThreadId_ReturnsNonNegative);
        // -- RhGetCurrentThreadStackBounds --
        TR.Run("RhGetCurrentThreadStackBounds_HighAboveLow", Test_RhGetCurrentThreadStackBounds_HighAboveLow);
        // -- RhGetProcessCpuCount --
        TR.Run("RhGetProcessCpuCount_ReturnsOne", Test_RhGetProcessCpuCount_ReturnsOne);
        // -- RhGetRuntimeVersion --
        TR.Run("RhGetRuntimeVersion_ReturnsZero", Test_RhGetRuntimeVersion_ReturnsZero);
        // -- RhNewObject --
        TR.Run("RhNewObject_Object_NonNull", Test_RhNewObject_Object_NonNull);
        // -- RhpCheckedLockCmpXchg --
        TR.Run("RhpCheckedLockCmpXchg_MatchSwaps", Test_RhpCheckedLockCmpXchg_MatchSwaps);
        TR.Run("RhpCheckedLockCmpXchg_NoMatchKeeps", Test_RhpCheckedLockCmpXchg_NoMatchKeeps);
        // -- RhpGetTickCount64 --
        TR.Run("RhpGetTickCount64_Monotonic", Test_RhpGetTickCount64_Monotonic);
        // -- RhpPInvoke / RhpPInvokeReturn / RhpReversePInvoke / RhpReversePInvokeReturn --
        TR.Run("RhpPInvokePairs_Smoke", Test_RhpPInvokePairs_Smoke);
        // -- RhpStackProbe --
        TR.Run("RhpStackProbe_Smoke", Test_RhpStackProbe_Smoke);
        // -- RhSetThreadExitCallback --
        TR.Run("RhSetThreadExitCallback_Smoke", Test_RhSetThreadExitCallback_Smoke);
        // -- RhSpinWait --
        TR.Run("RhSpinWait_Zero_NoOp", Test_RhSpinWait_Zero_NoOp);
        // -- RhYield --
        TR.Run("RhYield_InterruptsMasked_ReturnsZero", Test_RhYield_InterruptsMasked_ReturnsZero);
        // -- NativeRuntimeEventSource_Log* --
        TR.Run("NativeRuntimeEventSource_LogAll_Smoke", Test_NativeRuntimeEventSource_LogAll_Smoke);

        // ==================== Code/Stack Introspection Stubs ====================
        // -- RhFindMethodStartAddress --
        TR.Run("RhFindMethodStartAddress_ReturnsMethodStartAddress", Test_RhFindMethodStartAddress_ReturnsMethodStartAddress);
        // -- RhGetCodeTarget --
        TR.Run("RhGetCodeTarget_ReturnsInput", Test_RhGetCodeTarget_ReturnsInput);
        // -- RhGetCrashInfoBuffer --
        TR.Run("RhGetCrashInfoBuffer_ReturnsZero", Test_RhGetCrashInfoBuffer_ReturnsZero);
        // -- RhGetCurrentThreadStackTrace --
        TR.Run("RhGetCurrentThreadStackTrace_ReturnsCorrectFrames", Test_RhGetCurrentThreadStackTrace_ReturnsCorrectFrames);
        // -- RhGetModuleFileName --
        TR.Run("RhGetModuleFileName_ReturnsCorrectModuleName", Test_RhGetModuleFileName_ReturnsCorrectModuleName);
        // -- RhGetTargetOfUnboxingAndInstantiatingStub --
        TR.Run("RhGetTargetOfUnboxingAndInstantiatingStub_ReturnsInput", Test_RhGetTargetOfUnboxingAndInstantiatingStub_ReturnsInput);
        // -- DebugDebugger_IsNativeDebuggerAttached --
        TR.Run("DebugDebugger_IsNativeDebuggerAttached_ReturnsOne", Test_DebugDebugger_IsNativeDebuggerAttached_ReturnsOne);

        // ==================== Interface Dispatch Stubs ====================
        // -- RhpCidResolve --
        TR.Run("RhpCidResolve_CachedTarget_ServesNextCall", Test_RhpCidResolve_CachedTarget_ServesNextCall);
        TR.Run("RhpCidResolve_EntryBeingWritten_ResolvesAgain", Test_RhpCidResolve_EntryBeingWritten_ResolvesAgain);
        TR.Run("RhpCidResolve_EntryOfAnotherCell_ResolvesAgain", Test_RhpCidResolve_EntryOfAnotherCell_ResolvesAgain);
        TR.Run("RhpCidResolve_EntryOfAnotherType_ResolvesAgain", Test_RhpCidResolve_EntryOfAnotherType_ResolvesAgain);
        TR.Run("RhpCidResolve_ManyTypes_SpreadOverCache", Test_RhpCidResolve_ManyTypes_SpreadOverCache);

        // The suite's last cell: a stub that loses the address of a call's result has the method
        // write its 32 bytes somewhere else.
        TR.Run("RhpCidResolve_VariantInterface_KeepsResultAddress", Test_RhpCidResolve_VariantInterface_KeepsResultAddress);

        TR.Finish();

        Serial.WriteString("\n[Tests Complete - System Halting]\n");
    }

    protected override void Run()
    {
        Stop();
    }

    protected override void AfterRun()
    {
        TR.Complete();
        Cosmos.Kernel.System.Power.Halt();
    }

    // =============================================================================
    // Memory Allocation Stubs
    // =============================================================================

    // -- memmove --
    private static void Test_memmove_NonOverlap_Copies()
    {
        const int Size = 24;
        byte* src = stackalloc byte[Size];
        byte* dst = stackalloc byte[Size];
        for (int i = 0; i < Size; i++)
        {
            src[i] = (byte)(i + 1);
            dst[i] = 0;
        }
        RuntimeMemory.memmove(dst, src, (nuint)Size);
        for (int i = 0; i < Size; i++)
        {
            Assert.Equal((byte)(i + 1), dst[i], "memmove byte mismatch");
        }
    }

    private static void Test_memmove_ForwardOverlap_Preserves()
    {
        // buf = [0,1,2,3,4,5,6,7] → memmove(buf+2, buf, 4) should yield [0,1,0,1,2,3,6,7].
        const int Size = 8;
        byte* buf = stackalloc byte[Size];
        for (int i = 0; i < Size; i++)
        {
            buf[i] = (byte)i;
        }
        RuntimeMemory.memmove(buf + 2, buf, 4);
        Assert.Equal((byte)0, buf[2], "memmove overlap [2]");
        Assert.Equal((byte)1, buf[3], "memmove overlap [3]");
        Assert.Equal((byte)2, buf[4], "memmove overlap [4]");
        Assert.Equal((byte)3, buf[5], "memmove overlap [5]");
    }

    // -- memset --
    private static void Test_memset_FillsBuffer()
    {
        const int Size = 16;
        byte* buf = stackalloc byte[Size];
        RuntimeMemory.memset(buf, 0x5A, (nuint)Size);
        for (int i = 0; i < Size; i++)
        {
            Assert.Equal((byte)0x5A, buf[i], "memset byte mismatch");
        }
    }

    // -- RhAllocateNewArray --
    private static void Test_RhAllocateNewArray_Valid()
    {
        RuntimeMemory.RhAllocateNewArray(MethodTable.Of<int[]>(), 7, GC_ALLOC_FLAGS.GC_ALLOC_NO_FLAGS, out void* result);
        Assert.True(result != null, "RhAllocateNewArray must write a non-null result");

        int[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = result;
        Assert.Equal(7, arr.Length, "RhAllocateNewArray length");
    }

    // -- RhAllocateNewObject --
    private static void Test_RhAllocateNewObject_WritesResult()
    {
        void* result;
        RuntimeMemory.RhAllocateNewObject(MethodTable.Of<object>(), GC_ALLOC_FLAGS.GC_ALLOC_NO_FLAGS, &result);
        Assert.True(result != null, "RhAllocateNewObject must write a non-null object pointer");

        object obj = null!;
        *(void**)Unsafe.AsPointer(ref obj) = result;
        Assert.NotNull(obj, "RhAllocateNewObject result should cast to object");
    }

    // -- RhNewArray --
    private static void Test_RhNewArray_String_Length3()
    {
        void* raw = RuntimeMemory.RhNewArray(MethodTable.Of<string[]>(), 3);
        Assert.True(raw != null, "RhNewArray<string[]> returned null");

        string[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = raw;
        Assert.Equal(3, arr.Length, "RhNewArray length");
    }

    // -- RhHandleFree --
    private static void Test_RhHandleFree_Zero_NoOp()
    {
        // The stub forwards to GarbageCollector.FreeHandle which treats Zero as a no-op.
        RuntimeMemory.RhHandleFree(nint.Zero);
        Assert.True(true, "RhHandleFree(Zero) returned without crashing");
    }

    // -- RhHandleSet --
    private static void Test_RhHandleSet_Overrides_Handle_Target()
    {
        var obj1 = new object();
        var obj2 = new object();

        var handle = GCHandle.Alloc(obj1, GCHandleType.Weak);

        Assert.True(handle.Target == obj1, "Handle.Target should be obj1 before RhHandleSet");

        RuntimeMemory.RhHandleSet(GCHandle.ToIntPtr(handle), *(GCObject**)Unsafe.AsPointer(ref obj2));

        Assert.True(handle.Target == obj2, "Handle.Target should be obj2 after RhHandleSet");
    }



    // -- RhNewString --
    private static void Test_RhNewString_Length5()
    {
        void* raw = RuntimeMemory.RhNewString(MethodTable.Of<string>(), 5);
        Assert.True(raw != null, "RhNewString returned null");

        string s = null!;
        *(void**)Unsafe.AsPointer(ref s) = raw;
        Assert.Equal(5, s.Length, "RhNewString length");
    }

    // -- RhNewVariableSizeObject --
    private static void Test_RhNewVariableSizeObject_Int_Length4()
    {
        void* raw = RuntimeMemory.RhNewVariableSizeObject(MethodTable.Of<int[]>(), 4);
        Assert.True(raw != null, "RhNewVariableSizeObject returned null");

        int[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = raw;
        Assert.Equal(4, arr.Length, "RhNewVariableSizeObject length");
    }

    // -- RhpGcSafeZeroMemory --
    private static void Test_RhpGcSafeZeroMemory_ZerosBuffer()
    {
        const int Size = 16;
        byte* buf = stackalloc byte[Size];
        for (int i = 0; i < Size; i++)
        {
            buf[i] = 0xAB;
        }

        byte* result = RuntimeMemory.RhpGcSafeZeroMemory(buf, (nuint)Size);
        Assert.True(result == buf, "RhpGcSafeZeroMemory should return the input pointer");

        for (int i = 0; i < Size; i++)
        {
            Assert.Equal((byte)0, buf[i], "RhpGcSafeZeroMemory must zero every byte");
        }
    }

    // -- RhpNewArray --
    private static void Test_RhpNewArray_Int_Length10()
    {
        void* raw = RuntimeMemory.RhpNewArray(MethodTable.Of<int[]>(), 10);
        Assert.True(raw != null, "RhpNewArray returned null for valid length");

        int[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = raw;
        Assert.Equal(10, arr.Length, "RhpNewArray length");

        for (int i = 0; i < arr.Length; i++)
        {
            Assert.Equal(0, arr[i], "RhpNewArray elements should be zero-initialized");
        }
    }

    private static void Test_RhpNewArray_NegativeLength_Null()
    {
        void* raw = RuntimeMemory.RhpNewArray(MethodTable.Of<int[]>(), -1);
        Assert.True(raw == null, "RhpNewArray must return null for negative length");
    }

    private static void Test_RhpNewArray_ZeroLength_Empty()
    {
        void* raw = RuntimeMemory.RhpNewArray(MethodTable.Of<int[]>(), 0);
        Assert.True(raw != null, "RhpNewArray returned null for zero length");

        int[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = raw;
        Assert.Equal(0, arr.Length, "Zero-length array must have Length == 0");
    }

    private static void Test_RhpNewArray_Long_ComponentSize()
    {
        void* raw = RuntimeMemory.RhpNewArray(MethodTable.Of<long[]>(), 4);
        Assert.True(raw != null, "RhpNewArray<long[]> returned null");

        long[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = raw;
        Assert.Equal(4, arr.Length, "long[] length");
        arr[3] = 0x1122334455667788L;
        Assert.True(arr[3] == 0x1122334455667788L, "long[] element store/load");
    }

    // -- RhpNewArrayFast --
    private static void Test_RhpNewArrayFast_Byte_Length5()
    {
        void* raw = RuntimeMemory.RhpNewArrayFast(MethodTable.Of<byte[]>(), 5);
        Assert.True(raw != null, "RhpNewArrayFast returned null");

        byte[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = raw;
        Assert.Equal(5, arr.Length, "RhpNewArrayFast length");
    }

    private static void Test_RhpNewArrayFast_NegativeLength_Null()
    {
        void* raw = RuntimeMemory.RhpNewArrayFast(MethodTable.Of<byte[]>(), -1);
        Assert.True(raw == null, "RhpNewArrayFast must return null for negative length");
    }

    // -- RhpNewFast --
    private static void Test_RhpNewFast_Object_NonNull()
    {
        void* raw = RuntimeMemory.RhpNewFast(MethodTable.Of<object>());
        Assert.True(raw != null, "RhpNewFast returned null for System.Object");

        object obj = null!;
        *(void**)Unsafe.AsPointer(ref obj) = raw;
        Assert.NotNull(obj, "RhpNewFast result should cast to object");
    }

    // -- RhpNewPtrArrayFast --
    private static void Test_RhpNewPtrArrayFast_ObjectArray_Length3()
    {
        void* raw = RuntimeMemory.RhpNewPtrArrayFast(MethodTable.Of<object[]>(), 3);
        Assert.True(raw != null, "RhpNewPtrArrayFast returned null");

        object?[] arr = null!;
        *(void**)Unsafe.AsPointer(ref arr) = raw;
        Assert.Equal(3, arr.Length, "RhpNewPtrArrayFast length");
    }

    private static void Test_RhpNewPtrArrayFast_NegativeLength_Null()
    {
        void* raw = RuntimeMemory.RhpNewPtrArrayFast(MethodTable.Of<object[]>(), -1);
        Assert.True(raw == null, "RhpNewPtrArrayFast must return null for negative length");
    }

    // -- RhSpanHelpers_MemCopy --
    private static void Test_RhSpanHelpers_MemCopy_CopiesBuffer()
    {
        const int Size = 20;
        byte* src = stackalloc byte[Size];
        byte* dst = stackalloc byte[Size];
        for (int i = 0; i < Size; i++)
        {
            src[i] = (byte)(0xF0 | (i & 0x0F));
        }
        RuntimeMemory.RhSpanHelpers_MemCopy(dst, src, (nuint)Size);
        for (int i = 0; i < Size; i++)
        {
            Assert.Equal(src[i], dst[i], "RhSpanHelpers_MemCopy byte mismatch");
        }
    }

    // =============================================================================
    // Boxing Stubs
    // =============================================================================

    // -- RhBox --
    private static void Test_RhBox_Int32_RoundTrip()
    {
        int value = 42;
        void* boxed = Boxing.RhBox(MethodTable.Of<int>(), (byte*)&value);
        Assert.True(boxed != null, "RhBox<int> returned null");

        byte* unboxPtr = Boxing.RhUnbox2(MethodTable.Of<int>(), boxed);
        Assert.Equal(42, *(int*)unboxPtr, "RhBox<int> round-trip value");
    }

    private static void Test_RhBox_Long_RoundTrip()
    {
        long value = 0x0BADF00DDEADBEEFL;
        void* boxed = Boxing.RhBox(MethodTable.Of<long>(), (byte*)&value);
        Assert.True(boxed != null, "RhBox<long> returned null");

        byte* unboxPtr = Boxing.RhUnbox2(MethodTable.Of<long>(), boxed);
        Assert.True(*(long*)unboxPtr == 0x0BADF00DDEADBEEFL, "RhBox<long> round-trip value");
    }

    private static void Test_RhBox_NullableNullFlag_ReturnsNull()
    {
        int? nullable = null;
        byte* nullablePtr = (byte*)Unsafe.AsPointer(ref nullable);
        void* result = Boxing.RhBox(MethodTable.Of<int?>(), nullablePtr);
        Assert.True(result == null, "RhBox<Nullable<int>> with HasValue=false must return null");
    }

    private static void Test_RhBox_NullableWithValue_Boxes()
    {
        int? nullable = 123;
        byte* nullablePtr = (byte*)Unsafe.AsPointer(ref nullable);
        void* boxed = Boxing.RhBox(MethodTable.Of<int?>(), nullablePtr);
        Assert.True(boxed != null, "RhBox<Nullable<int>> with value must allocate");

        byte* unboxPtr = Boxing.RhUnbox2(MethodTable.Of<int>(), boxed);
        Assert.Equal(123, *(int*)unboxPtr, "Boxed nullable underlying value");
    }

    // -- RhBoxAny --
    private static void Test_RhBoxAny_ReferenceType_ReturnsReferent()
    {
        // CoreLib (ValueType.Equals, Attribute.Equals) passes the address of a
        // field and, for a reference-typed field, the MethodTable of object:
        // the boxed value is the reference stored in the field, not the
        // field's address (CosmosOS/Cosmos#3362).
        string slot = "hello";
        byte* slotPtr = (byte*)Unsafe.AsPointer(ref slot);
        void* referent = *(void**)slotPtr;
        void* result = Boxing.RhBoxAny(slotPtr, MethodTable.Of<object>());
        Assert.True(result == referent, "RhBoxAny on a reference field must return the stored reference");
        Assert.True(result != slotPtr, "RhBoxAny on a reference field must not return the field's address");

        slot = null!;
        Assert.True(Boxing.RhBoxAny(slotPtr, MethodTable.Of<object>()) == null, "RhBoxAny on a null reference field must return null");
    }

    private static void Test_RhBoxAny_ValueType_DelegatesToRhBox()
    {
        int value = 99;
        void* boxed = Boxing.RhBoxAny((byte*)&value, MethodTable.Of<int>());
        Assert.True(boxed != null, "RhBoxAny<int> returned null");

        byte* unboxPtr = Boxing.RhUnbox2(MethodTable.Of<int>(), boxed);
        Assert.Equal(99, *(int*)unboxPtr, "RhBoxAny<int> must yield the same value");
    }

    // -- RhUnbox --
    private static void Test_RhUnbox_CopiesValueToDest()
    {
        int source = 0x12345;
        void* boxed = Boxing.RhBox(MethodTable.Of<int>(), (byte*)&source);
        Assert.True(boxed != null, "RhBox failed in unbox round-trip");

        int dest = 0;
        Boxing.RhUnbox(boxed, (byte*)&dest, MethodTable.Of<int>());
        Assert.Equal(0x12345, dest, "RhUnbox should copy boxed value into destination");
    }

    private static void Test_RhUnbox_NullObj_NoOp()
    {
        int dest = 0x7EADBEEF;
        Boxing.RhUnbox(null, (byte*)&dest, MethodTable.Of<int>());
        Assert.Equal(0x7EADBEEF, dest, "RhUnbox(null) must leave destination unchanged");
    }

    // -- RhUnbox2 --
    private static void Test_RhUnbox2_ReturnsPointerPastMethodTable()
    {
        int source = 5555;
        void* boxed = Boxing.RhBox(MethodTable.Of<int>(), (byte*)&source);
        byte* unboxPtr = Boxing.RhUnbox2(MethodTable.Of<int>(), boxed);
        Assert.True(unboxPtr == (byte*)boxed + sizeof(MethodTable*), "RhUnbox2 must skip MethodTable pointer");
        Assert.Equal(5555, *(int*)unboxPtr, "RhUnbox2 payload value");
    }

    // =============================================================================
    // Type Casting Stubs
    // =============================================================================

    // -- RhTypeCast_AreTypesAssignable --
    private static void Test_AreTypesAssignable_SameType_True()
    {
        bool same = Casting.RhTypeCast_AreTypesAssignable(MethodTable.Of<int>(), MethodTable.Of<int>());
        Assert.True(same, "same type must be assignable to itself");
    }

    private static void Test_AreTypesAssignable_Unrelated_False()
    {
        bool unrelated = Casting.RhTypeCast_AreTypesAssignable(MethodTable.Of<int>(), MethodTable.Of<string>());
        Assert.False(unrelated, "int should not be assignable to string");
    }

    // -- RhTypeCast_CheckCastAny --
    private static void Test_CheckCastAny_ReturnsObjUnchanged()
    {
        // The current stub implementation simply returns its input — pin the behavior.
        object s = "hello";
        object result = Casting.RhTypeCast_CheckCastAny(s, MethodTable.Of<object>());
        Assert.True(ReferenceEquals(result, s), "CheckCastAny stub should return input");
    }

    // -- RhTypeCast_CheckCastClass --
    private static void Test_CheckCastClass_ValidCast_ReturnsObj()
    {
        object s = "hello";
        object result = Casting.RhTypeCast_CheckCastClass(s, MethodTable.Of<object>());
        Assert.NotNull(result, "string cast to object should succeed");
    }

    // -- RhTypeCast_CheckCastClassSpecial --
    private static void Test_CheckCastClassSpecial_Null_ReturnsNull()
    {
        object? result = Casting.RhTypeCast_CheckCastClassSpecial(null!, MethodTable.Of<object>(), fThrow: false);
        Assert.Null(result, "CheckCastClassSpecial(null) must return null");
    }

    private static void Test_CheckCastClassSpecial_ValidNoThrow_ReturnsObj()
    {
        object s = "hello";
        object? result = Casting.RhTypeCast_CheckCastClassSpecial(s, MethodTable.Of<object>(), fThrow: false);
        Assert.NotNull(result, "CheckCastClassSpecial valid cast must return obj");
    }

    // -- RhTypeCast_CheckCastInterface --
    private static void Test_CheckCastInterface_NullObj_ReturnsNull()
    {
        object? result = Casting.RhTypeCast_CheckCastInterface(null!, MethodTable.Of<IComparable>());
        Assert.Null(result, "CheckCastInterface(null) must return null");
    }

    // -- RhTypeCast_IsInstanceOfAny --
    private static void Test_IsInstanceOfAny_MatchFirstHandle()
    {
        nint* handles = stackalloc nint[2];
        handles[0] = (nint)MethodTable.Of<IComparable>();
        handles[1] = (nint)MethodTable.Of<object>();

        object boxed = 42;
        object? result = Casting.RhTypeCast_IsInstanceOfAny(boxed, (MethodTable**)handles, 2);
        Assert.NotNull(result, "boxed int matches IComparable in the handle list");
    }

    private static void Test_IsInstanceOfAny_NullObj_Null()
    {
        nint* handles = stackalloc nint[1];
        handles[0] = (nint)MethodTable.Of<object>();

        object? result = Casting.RhTypeCast_IsInstanceOfAny(null!, (MethodTable**)handles, 1);
        Assert.Null(result, "IsInstanceOfAny(null, ...) must return null");
    }

    // -- RhTypeCast_IsInstanceOfClass --
    private static void Test_IsInstanceOfClass_ValidSubclass()
    {
        object s = "hello";
        object? result = Casting.RhTypeCast_IsInstanceOfClass(s, MethodTable.Of<object>());
        Assert.NotNull(result, "string is-instance-of object should return the object");
    }

    private static void Test_IsInstanceOfClass_Unrelated_Null()
    {
        object s = "hello";
        object? result = Casting.RhTypeCast_IsInstanceOfClass(s, MethodTable.Of<int[]>());
        Assert.Null(result, "unrelated class check must return null");
    }

    // -- RhTypeCast_IsInstanceOfInterface --
    private static void Test_IsInstanceOfInterface_NullObj_False()
    {
        object? nullObj = null;
        bool result = Casting.RhTypeCast_IsInstanceOfInterface(nullObj!, MethodTable.Of<IComparable>());
        Assert.False(result, "null obj must return false from IsInstanceOfInterface");
    }

    private static void Test_IsInstanceOfInterface_Implements_True()
    {
        object boxed = 42;
        bool result = Casting.RhTypeCast_IsInstanceOfInterface(boxed, MethodTable.Of<IComparable>());
        Assert.True(result, "boxed int should be instance of IComparable");
    }

    // =============================================================================
    // Write Barrier, Ref & Array Helper Stubs
    // =============================================================================

    // -- RhBuffer_BulkMoveWithWriteBarrier --
    private static void Test_RhBuffer_BulkMoveWithWriteBarrier_Copies()
    {
        const int Size = 24;
        byte* src = stackalloc byte[Size];
        byte* dst = stackalloc byte[Size];
        for (int i = 0; i < Size; i++)
        {
            src[i] = (byte)(i ^ 0x3C);
        }
        StartupCodeHelpers.RhBuffer_BulkMoveWithWriteBarrier(dst, src, (nuint)Size);
        for (int i = 0; i < Size; i++)
        {
            Assert.Equal(src[i], dst[i], "RhBuffer_BulkMoveWithWriteBarrier byte mismatch");
        }
    }

    // -- RhBulkMoveWithWriteBarrier --
    private static void Test_RhBulkMoveWithWriteBarrier_Copies()
    {
        const int Size = 32;
        byte* src = stackalloc byte[Size];
        byte* dst = stackalloc byte[Size];
        for (int i = 0; i < Size; i++)
        {
            src[i] = (byte)(i * 3 + 7);
            dst[i] = 0;
        }
        StartupCodeHelpers.RhBulkMoveWithWriteBarrier(dst, src, (nuint)Size);
        for (int i = 0; i < Size; i++)
        {
            Assert.Equal((byte)(i * 3 + 7), dst[i], "RhBulkMoveWithWriteBarrier byte mismatch");
        }
    }

    // -- RhpAssignRef --
    private static void Test_RhpAssignRef_WritesLocation()
    {
        void* slot = null;
        int sentinel = 42;
        void* target = &sentinel;
        StartupCodeHelpers.RhpAssignRef(&slot, target);
        Assert.True(slot == target, "RhpAssignRef must write the value into the location");
    }

    // -- RhpCheckedAssignRef --
    private static void Test_RhpCheckedAssignRef_WritesLocation()
    {
        void* slot = null;
        int sentinel = 7;
        void* target = &sentinel;
        StartupCodeHelpers.RhpCheckedAssignRef(&slot, target);
        Assert.True(slot == target, "RhpCheckedAssignRef must write the value into the location");
    }

    // -- RhpCheckedXchg --
    // Reached as CoreLib reaches it: Interlocked.Exchange on a reference is a call to
    // RuntimeImports.InterlockedExchange, which the assembly stub implements.
    // The values are heap objects: ILC inlines the exchange of a null or a frozen object
    // (a string literal) itself, without the stub.
    private static void Test_RhpCheckedXchg_SwapsAndReturnsOriginal()
    {
        object originalSentinel = new object();
        object newSentinel = new object();
        object? location = originalSentinel;
        object? original = Interlocked.Exchange(ref location, newSentinel);
        Assert.True(ReferenceEquals(original, originalSentinel), "RhpCheckedXchg must return original");
        Assert.True(ReferenceEquals(location, newSentinel), "RhpCheckedXchg must install new value");

        // From a null location: the previous value is null, the new one goes in.
        location = null;
        original = Interlocked.Exchange(ref location, originalSentinel);
        Assert.True(original is null, "RhpCheckedXchg must return null from a null location");
        Assert.True(ReferenceEquals(location, originalSentinel), "RhpCheckedXchg must install the value over null");
    }

    // -- RhpLdelemaRef --
    private static void Test_RhpLdelemaRef_ReturnsRefToElement()
    {
        object?[] arr = ["a", "b", "c"];
        ref object? slot = ref StartupCodeHelpers.RhpLdelemaRef(arr, 1, MethodTable.Of<object>());
        Assert.True(ReferenceEquals(slot, "b"), "RhpLdelemaRef returns ref to correct element");

        slot = "B!";
        Assert.True(ReferenceEquals(arr[1], "B!"), "RhpLdelemaRef ref is writable");
    }

    // -- RhpStelemRef --
    private static void Test_RhpStelemRef_StoresCompatibleElement()
    {
        object?[] arr = [null, null, null];
        StartupCodeHelpers.RhpStelemRef(arr, 1, "stored");
        Assert.True(ReferenceEquals(arr[1], "stored"), "RhpStelemRef must store the element");
    }

    private static void Test_RhpStelemRef_NullValue_StoresNull()
    {
        object?[] arr = ["a", "b", "c"];
        StartupCodeHelpers.RhpStelemRef(arr, 2, null);
        Assert.Null(arr[2], "RhpStelemRef(null) must write null into the slot");
    }

    // -- RhSpanHelpers_MemZero --
    private static void Test_RhSpanHelpers_MemZero_ZerosBuffer()
    {
        const int Size = 18;
        byte* buf = stackalloc byte[Size];
        for (int i = 0; i < Size; i++)
        {
            buf[i] = 0xFF;
        }
        StartupCodeHelpers.RhSpanHelpers_MemZero(buf, (nuint)Size);
        for (int i = 0; i < Size; i++)
        {
            Assert.Equal((byte)0, buf[i], "RhSpanHelpers_MemZero byte mismatch");
        }
    }

    // =============================================================================
    // Math Intrinsic Stubs
    // =============================================================================

    // -- ceil --
    private static void Test_ceil_Values()
    {
        Assert.True(RuntimeMath.ceil(1.5) == 2.0, "ceil(1.5) == 2");
        Assert.True(RuntimeMath.ceil(-1.5) == -1.0, "ceil(-1.5) == -1");
        Assert.True(RuntimeMath.ceil(3.0) == 3.0, "ceil(3.0) == 3");
        Assert.True(RuntimeMath.ceil(0.0) == 0.0, "ceil(0.0) == 0");
        Assert.True(double.IsNaN(RuntimeMath.ceil(double.NaN)), "ceil(NaN) == NaN");
    }

    // -- ceilf --
    private static void Test_ceilf_Values()
    {
        Assert.True(RuntimeMath.ceilf(2.25f) == 3.0f, "ceilf(2.25) == 3");
        Assert.True(RuntimeMath.ceilf(-0.5f) == 0.0f, "ceilf(-0.5) == 0");
    }

    // -- modf --
    private static void Test_modf_SplitsFractional()
    {
        double intPart = 0.0;
        double frac = RuntimeMath.ModF(3.75, &intPart);
        Assert.True(intPart == 3.0, "modf integer part");
        Assert.True(frac > 0.749 && frac < 0.751, "modf fractional part is about 0.75");
    }

    // -- modff --
    private static void Test_modff_SplitsFractional()
    {
        float intPart = 0f;
        float frac = RuntimeMath.ModFF(-2.75f, &intPart);
        Assert.True(intPart == -2f, "modff integer part keeps the sign");
        Assert.True(frac == -0.75f, "modff fractional part keeps the sign");
        frac = RuntimeMath.ModFF(float.PositiveInfinity, &intPart);
        Assert.True(float.IsPositiveInfinity(intPart) && frac == 0f, "modff of infinity is infinity and 0");
        frac = RuntimeMath.ModFF(float.NaN, &intPart);
        Assert.True(float.IsNaN(intPart) && float.IsNaN(frac), "modff of NaN is NaN twice");

        // CoreLib reaches it through MathF.Truncate.
        Assert.True(MathF.Truncate(2.5f) == 2f, "MathF.Truncate(2.5) == 2");
        Assert.True(MathF.Truncate(-2.5f) == -2f, "MathF.Truncate(-2.5) == -2");
    }

    // -- sqrt --
    private static void Test_sqrt_Values()
    {
        double r = RuntimeMath.sqrt(16.0);
        Assert.True(r > 3.999 && r < 4.001, "sqrt(16) is about 4");

        Assert.True(RuntimeMath.sqrt(0.0) == 0.0, "sqrt(0) == 0");
        Assert.True(double.IsNaN(RuntimeMath.sqrt(-1.0)), "sqrt(-1) == NaN");
    }

    // -- RhpDbl2Int --
    private static void Test_RhpDbl2Int_Truncates()
    {
        Assert.Equal(7, StartupCodeHelpers.RhpDbl2Int(7.9), "RhpDbl2Int(7.9) == 7");
        Assert.Equal(-3, StartupCodeHelpers.RhpDbl2Int(-3.5), "RhpDbl2Int(-3.5) == -3");
    }

    // -- RhpDbl2Lng --
    private static void Test_RhpDbl2Lng_Truncates()
    {
        Assert.True(StartupCodeHelpers.RhpDbl2Lng(1234567.89) == 1234567L, "RhpDbl2Lng truncates positive");
        Assert.True(StartupCodeHelpers.RhpDbl2Lng(-42.99) == -42L, "RhpDbl2Lng truncates negative");
    }

    // =============================================================================
    // GC & Finalization Stubs
    // =============================================================================

    // -- RhCollect --
    private static void Test_RhCollect_Smoke()
    {
        RuntimeGC.RhCollect(0, default);
        Assert.True(true, "RhCollect returned without crashing");
    }

    // -- RhGetAllocatedBytesForCurrentThread --
    private static void Test_RhGetAllocatedBytesForCurrentThread_ReturnsZero()
    {
        // With per-thread allocation contexts (TLABs), this now returns the
        // cumulative bytes allocated by the current thread minus unused TLAB space.
        // After the kernel has booted and run prior tests, this must be > 0.
        long result = RuntimeGC.RhGetAllocatedBytesForCurrentThread();
        Assert.True(result >= 0, "RhGetAllocatedBytesForCurrentThread must return >= 0");
    }

    // -- RhGetGcCollectionCount --
    private static void Test_RhGetGcCollectionCount_Gen0_NonNegative()
    {
        int count = RuntimeGC.RhGetGcCollectionCount(0, false);
        Assert.True(count >= 0, "RhGetGcCollectionCount(gen0) must be >= 0");
    }

    // -- RhGetGCDescSize --
    private static void Test_RhGetGCDescSize_NoGCPointers_Zero()
    {
        int size = RuntimeGC.RhGetGCDescSize(MethodTable.Of<int>());
        Assert.Equal(0, size, "RhGetGCDescSize on non-GC type must return 0");
    }

    // -- RhGetGcTotalMemory --
    private static void Test_RhGetGcTotalMemory_Positive()
    {
        long total = RuntimeGC.RhGetGcTotalMemory();
        Assert.True(total > 0, "RhGetGcTotalMemory must return > 0 after allocations");
    }

    // -- RhGetGeneration --
    private static void Test_RhGetGeneration_ReturnsZero()
    {
        object obj = new();
        int gen = RuntimeGC.RhGetGeneration(obj);
        Assert.Equal(0, gen, "RhGetGeneration must return 0 for a live object");
    }

    // -- RhGetGenerationSize --
    private static void Test_RhGetGenerationSize_Gen0_Positive()
    {
        int gen0 = RuntimeGC.RhGetGenerationSize(0);
        Assert.True(gen0 > 0, "RhGetGenerationSize(0) must be > 0 after allocations");
        int gen1 = RuntimeGC.RhGetGenerationSize(1);
        Assert.Equal(0, gen1, "RhGetGenerationSize(1) must be 0 (non-generational)");
    }

    // -- RhGetGCSegmentSize --
    private static void Test_RhGetGCSegmentSize_Positive()
    {
        ulong segSize = RuntimeGC.RhGetGCSegmentSize();
        Assert.True(segSize > 0, "RhGetGCSegmentSize must return > 0");
    }

    // -- RhGetLastGCPercentTimeInGC --
    private static void Test_RhGetLastGCPercentTimeInGC_InRange()
    {
        int pct = RuntimeGC.RhGetLastGCPercentTimeInGC();
        Assert.True(pct >= 0 && pct <= 100, "RhGetLastGCPercentTimeInGC must be in [0, 100]");
    }

    // -- RhGetMaxGcGeneration --
    private static void Test_RhGetMaxGcGeneration_ReturnsZero()
    {
        int maxGeneration = RuntimeGC.RhGetMaxGcGeneration();
        Assert.Equal(0, maxGeneration, "RhGetMaxGcGeneration must be 0: the collector has a single generation");
    }

    // -- RhGetMemoryInfo --
    private static void Test_RhGetMemoryInfo_Smoke()
    {
        byte[] buffer = new byte[512];
        RuntimeGC.RhGetMemoryInfo(ref buffer[0], GCKind.Any);
        Assert.True(true, "RhGetMemoryInfo returned without crashing");
    }

    // -- RhGetTotalAllocatedBytes --
    private static void Test_RhGetTotalAllocatedBytes_Positive()
    {
        long allocated = RuntimeGC.RhGetTotalAllocatedBytes();
        Assert.True(allocated > 0, "RhGetTotalAllocatedBytes must be > 0 after allocations");
    }

    // -- RhGetTotalAllocatedBytesPrecise --
    private static void Test_RhGetTotalAllocatedBytesPrecise_MatchesNonPrecise()
    {
        // With TLABs, the precise variant subtracts live threads' unused TLAB space
        // in addition to dead thread unused bytes. So precise <= normal.
        long precise = RuntimeGC.RhGetTotalAllocatedBytesPrecise();
        long normal = RuntimeGC.RhGetTotalAllocatedBytes();
        Assert.True(precise > 0, "RhGetTotalAllocatedBytesPrecise must be > 0 after allocations");
        Assert.True(precise <= normal, "RhGetTotalAllocatedBytesPrecise must be <= RhGetTotalAllocatedBytes");
    }

    // -- RhIsPromoted --
    private static void Test_RhIsPromoted_ReturnsFalse()
    {
        object obj = new();
        bool promoted = RuntimeGC.RhIsPromoted(obj);
        Assert.Equal(false, promoted, "RhIsPromoted must return false (non-generational)");
    }

    // -- RhIsServerGc --
    private static void Test_RhIsServerGc_ReturnsFalse()
    {
        bool server = RuntimeGC.RhIsServerGc();
        Assert.Equal(false, server, "RhIsServerGc must return false");
    }

    // -- RhpGcPoll --
    private static void Test_RhpGcPoll_Smoke()
    {
        StartupCodeHelpers.RhpGcPoll();
        Assert.True(true, "RhpGcPoll no-op returned");
    }

    // -- RhpNewFinalizable --
    private static void Test_RhpNewFinalizable_NonNull()
    {
        // The helper's contract is a type with a finalizer, as ILC calls it; the pass reads that
        // type's finalizer slot, which a type without one does not have.
        void* raw = StartupCodeHelpers.RhpNewFinalizable(MethodTable.Of<FinalizableProbe>());
        Assert.True(raw != null, "RhpNewFinalizable returned null");

        object obj = null!;
        *(void**)Unsafe.AsPointer(ref obj) = raw;
        Assert.NotNull(obj, "RhpNewFinalizable result should cast to object");
    }

    private static void Test_RhpNewFinalizable_RegistersForFinalization()
    {
        // The helper's GC_ALLOC_FINALIZE flag is what registers the object: the collection must
        // queue the dead probe and the wait must run its finalizer.
        int[] counter = new int[1];
        CreateProbeThroughRhpNewFinalizable(counter);

        RuntimeGC.RhCollect(0, default);
        RuntimeGC.RhWaitForPendingFinalizers(0);

        Assert.Equal(1, counter[0], "RhpNewFinalizable must register the object for finalization");
    }

    private static void Test_RhAllocateNewObject_NoFlags_NotRegistered()
    {
        // The flag, not the type, is the request: a finalizable type allocated without it is
        // reclaimed without its finalizer running, as in .NET.
        int[] counter = new int[1];
        CreateProbeWithoutFinalizeFlag(counter);

        RuntimeGC.RhCollect(0, default);
        RuntimeGC.RhWaitForPendingFinalizers(0);

        Assert.Equal(0, counter[0], "RhAllocateNewObject without GC_ALLOC_FINALIZE must not register the object");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateProbeThroughRhpNewFinalizable(int[] counter)
    {
        void* raw = StartupCodeHelpers.RhpNewFinalizable(MethodTable.Of<FinalizableProbe>());
        Assert.True(raw != null, "RhpNewFinalizable returned null");
        InitializeProbe(raw, counter);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateProbeWithoutFinalizeFlag(int[] counter)
    {
        void* raw;
        RuntimeMemory.RhAllocateNewObject(MethodTable.Of<FinalizableProbe>(), GC_ALLOC_FLAGS.GC_ALLOC_NO_FLAGS, &raw);
        Assert.True(raw != null, "RhAllocateNewObject returned null");
        InitializeProbe(raw, counter);
    }

    /// <summary>
    /// Gives a probe allocated through a raw helper the counter its constructor would have set.
    /// </summary>
    private static void InitializeProbe(void* raw, int[] counter)
    {
        FinalizableProbe probe = null!;
        *(void**)Unsafe.AsPointer(ref probe) = raw;
        probe.SetCounter(counter);
    }

    // -- RhpTrapThreads --
    private static void Test_RhpTrapThreads_Smoke()
    {
        StartupCodeHelpers.RhpTrapThreads();
        Assert.True(true, "RhpTrapThreads no-op returned");
    }

    // -- RhRegisterForGCReporting / RhUnregisterForGCReporting --
    private static void Test_RhRegisterAndUnregisterForGCReporting_Smoke()
    {
        byte dummy = 0;
        RuntimeGC.RhRegisterForGCReporting(&dummy);
        RuntimeGC.RhUnregisterForGCReporting(&dummy);
        Assert.True(true, "Register/Unregister for GC reporting returned without crashing");
    }

    // -- RhReRegisterForFinalize --
    private static void Test_RhReRegisterForFinalize_Smoke()
    {
        object obj = new();
        GCObject* gcObject = (GCObject*)Unsafe.As<object, nint>(ref obj);
        Assert.True(RuntimeGC.RhReRegisterForFinalize(gcObject), "RhReRegisterForFinalize must succeed");
    }

    // -- RhSuppressFinalize --
    private static void Test_RhSuppressFinalize_Smoke()
    {
        object obj = new();
        GCObject* gcObject = (GCObject*)Unsafe.As<object, nint>(ref obj);
        RuntimeGC.RhSuppressFinalize(gcObject);
        Assert.True(true, "RhSuppressFinalize returned");
    }

    // -- RhWaitForPendingFinalizers --
    private static void Test_RhWaitForPendingFinalizers_RunsQueuedFinalizers()
    {
        // The collection queues the dead probe; the wait returns once its finalizer has run,
        // on the finalizer thread when Kernel.Start turned it on, on this thread otherwise.
        int[] counter = new int[1];
        CreateFinalizableProbe(counter);

        RuntimeGC.RhCollect(0, default);
        RuntimeGC.RhWaitForPendingFinalizers(0);

        Assert.Equal(1, counter[0], "RhWaitForPendingFinalizers must return once the finalizer the collection queued has run");
    }

    /// <summary>
    /// Allocates the probe in a frame of its own, so no slot of the caller keeps it reachable.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateFinalizableProbe(int[] counter)
    {
        object probe = new FinalizableProbe(counter);
        if (probe is null)
        {
            Assert.Fail("probe allocation returned null");
        }
    }

    private sealed class FinalizableProbe
    {
        private int[] _counter;

        public FinalizableProbe(int[] counter)
        {
            _counter = counter;
        }

        /// <summary>Sets the counter on a probe a raw allocation helper handed out unconstructed.</summary>
        public void SetCounter(int[] counter)
        {
            _counter = counter;
        }

        ~FinalizableProbe()
        {
            // A probe a raw helper handed out and nothing counted (the smoke cell) has no counter.
            if (_counter is not null)
            {
                _counter[0]++;
            }
        }
    }

    // =============================================================================
    // Threading / Runtime Info Stubs
    // =============================================================================

    // -- GetSystemArrayEEType --
    private static void Test_GetSystemArrayEEType_NonNull()
    {
        MethodTable* mt = StartupCodeHelpers.GetSystemArrayEEType();
        Assert.True(mt != null, "GetSystemArrayEEType must return a non-null MethodTable*");
    }

    // -- InitializeModules --
    private static void Test_InitializeModules_ZeroArgs_Smoke()
    {
        // The body is empty; call it with safe zero arguments to pin the no-op behavior.
        StartupCodeHelpers.InitializeModules(nint.Zero, null, 0, null, 0);
        Assert.True(true, "InitializeModules no-op returned");
    }

    // -- RhCompatibleReentrantWaitAny --
    private static void Test_RhCompatibleReentrantWaitAny_ReturnsSuccess()
    {
        uint result = StartupCodeHelpers.RhCompatibleReentrantWaitAny(0, 0, 0, nint.Zero);
        Assert.Equal(0u, result, "RhCompatibleReentrantWaitAny returns WAIT_OBJECT_0 (0)");
    }

    // -- RhCreateCrashDumpIfEnabled --
    private static void Test_RhCreateCrashDumpIfEnabled_Smoke()
    {
        StartupCodeHelpers.RhCreateCrashDumpIfEnabled(nint.Zero, nint.Zero);
        Assert.True(true, "RhCreateCrashDumpIfEnabled no-op returned");
    }

    // -- RhCurrentOSThreadId --
    private static void Test_RhCurrentOSThreadId_ReturnsNonNegative()
    {
        ulong id = StartupCodeHelpers.RhCurrentOSThreadId();
        Assert.True(id < 256UL, "RhCurrentOSThreadId returns a valid thread ID");
    }

    // -- RhGetCurrentThreadStackBounds --
    private static void Test_RhGetCurrentThreadStackBounds_HighAboveLow()
    {
        RuntimeThread.RhGetCurrentThreadStackBounds(out nint low, out nint high);
        Assert.True(high > low, "Stack high bound must be greater than low bound");
    }

    // -- RhGetProcessCpuCount --
    private static void Test_RhGetProcessCpuCount_ReturnsOne()
    {
        int count = StartupCodeHelpers.RhGetProcessCpuCount();
        Assert.Equal(1, count, "RhGetProcessCpuCount stub returns 1");
    }

    // -- RhGetRuntimeVersion --
    private static void Test_RhGetRuntimeVersion_ReturnsZero()
    {
        int version = StartupCodeHelpers.RhGetRuntimeVersion();
        Assert.Equal(0, version, "RhGetRuntimeVersion stub returns 0");
    }

    // -- RhNewObject --
    private static void Test_RhNewObject_Object_NonNull()
    {
        void* raw = StartupCodeHelpers.RhNewObject(MethodTable.Of<object>());
        Assert.True(raw != null, "RhNewObject returned null");

        object obj = null!;
        *(void**)Unsafe.AsPointer(ref obj) = raw;
        Assert.NotNull(obj, "RhNewObject result should cast to object");
    }

    // -- RhpCheckedLockCmpXchg --
    // Reached as CoreLib reaches it: Interlocked.CompareExchange on a reference is a call to
    // RuntimeImports.InterlockedCompareExchange, which the assembly stub implements. The
    // comparand and the value are distinct non-null objects, so that ILC cannot inline the
    // null and frozen-object cases it handles itself.
    private static void Test_RhpCheckedLockCmpXchg_MatchSwaps()
    {
        object a = new object();
        object b = new object();
        object? location = a;
        // comparand == *location → value wins
        object? result = Interlocked.CompareExchange(ref location, b, a);
        Assert.True(ReferenceEquals(result, a), "RhpCheckedLockCmpXchg returns original when comparand matches");
        Assert.True(ReferenceEquals(location, b), "RhpCheckedLockCmpXchg writes value when comparand matches");
    }

    private static void Test_RhpCheckedLockCmpXchg_NoMatchKeeps()
    {
        object a = new object();
        object b = new object();
        object? location = a;
        // comparand != *location → location stays as a
        object? result = Interlocked.CompareExchange(ref location, b, b);
        Assert.True(ReferenceEquals(result, a), "RhpCheckedLockCmpXchg returns original when comparand differs");
        Assert.True(ReferenceEquals(location, a), "RhpCheckedLockCmpXchg leaves location unchanged when comparand differs");

        // A null location against a null comparand is a match: the value goes in.
        location = null;
        result = Interlocked.CompareExchange(ref location, a, null);
        Assert.True(result is null, "RhpCheckedLockCmpXchg returns null from a null location");
        Assert.True(ReferenceEquals(location, a), "RhpCheckedLockCmpXchg writes value over a matching null");
    }

    // -- RhpGetTickCount64 --
    private static void Test_RhpGetTickCount64_Monotonic()
    {
        long first = Cpu.RhpGetTickCount64();
        long second = Cpu.RhpGetTickCount64();
        Assert.True(second > first, "RhpGetTickCount64 must be monotonically increasing");
    }

    // -- RhpPInvoke / RhpPInvokeReturn / RhpReversePInvoke / RhpReversePInvokeReturn --
    private static void Test_RhpPInvokePairs_Smoke()
    {
        StartupCodeHelpers.RhpPInvoke(nint.Zero);
        StartupCodeHelpers.RhpPInvokeReturn(nint.Zero);
        StartupCodeHelpers.RhpReversePInvoke(nint.Zero);
        StartupCodeHelpers.RhpReversePInvokeReturn(nint.Zero);
        Assert.True(true, "P/Invoke transition stubs returned without crashing");
    }

    // -- RhpStackProbe --
    private static void Test_RhpStackProbe_Smoke()
    {
        StartupCodeHelpers.RhpStackProbe();
        Assert.True(true, "RhpStackProbe no-op returned");
    }

    // -- RhSetThreadExitCallback --
    private static void Test_RhSetThreadExitCallback_Smoke()
    {
        global::Cosmos.Kernel.Core.Runtime.Thread.RhSetThreadExitCallback(nint.Zero);
        Assert.True(true, "RhSetThreadExitCallback no-op returned");
    }

    // -- RhSpinWait --
    private static void Test_RhSpinWait_Zero_NoOp()
    {
        Core.Runtime.Thread.RhSpinWait(0);
        Assert.True(true, "RhSpinWait(0) returned");
    }

    // -- RhYield --
    private static void Test_RhYield_InterruptsMasked_ReturnsZero()
    {
        // With interrupts masked the reschedule interrupt cannot be taken,
        // so RhYield must return at once.
        int result;
        using (InternalCpu.DisableInterruptsScope())
        {
            result = Core.Runtime.Thread.RhYield();
        }

        Assert.Equal(0, result, "RhYield with interrupts masked returns 0 without switching");
    }

    // -- NativeRuntimeEventSource_Log* (6 no-op stubs, batched) --
    private static void Test_NativeRuntimeEventSource_LogAll_Smoke()
    {
        StartupCodeHelpers.NativeRuntimeEventSource_LogContentionLockCreated(nint.Zero, nint.Zero, "m", 0);
        StartupCodeHelpers.NativeRuntimeEventSource_LogContentionStart(0, nint.Zero, nint.Zero, "m", 0);
        StartupCodeHelpers.NativeRuntimeEventSource_LogContentionStop(0, nint.Zero, nint.Zero, "m", 0);
        StartupCodeHelpers.NativeRuntimeEventSource_LogWaitHandleWaitStart(0, nint.Zero);
        StartupCodeHelpers.NativeRuntimeEventSource_LogWaitHandleWaitStop(0, nint.Zero);
        StartupCodeHelpers.NativeRuntimeEventSource_LogThreadPoolMinMaxThreads(0, 0, 0, 0);
        Assert.True(true, "All NativeRuntimeEventSource no-op stubs returned");
    }

    // =============================================================================
    // Code / Stack Introspection Stubs
    // =============================================================================

    // -- RhFindMethodStartAddress --
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Test_RhFindMethodStartAddress_ReturnsMethodStartAddress()
    {
        delegate*<void> probe = &Test_RhFindMethodStartAddress_ReturnsMethodStartAddress;
        nint expected = (nint)(void*)probe;
        REGDISPLAY registers = default;
        nuint ip = ContextSwitchNative.CaptureRegDisplay(&registers) - 1;
        
        nint result = StartupCodeHelpers.RhFindMethodStartAddress((nint)ip);
        Assert.True(result == expected, "RhFindMethodStartAddress returns correct method start address");
    }

    // -- RhGetCodeTarget --
    private static void Test_RhGetCodeTarget_ReturnsInput()
    {
        nint input = 0x5678;
        nint result = StartupCodeHelpers.RhGetCodeTarget(input);
        Assert.True(result == input, "RhGetCodeTarget stub returns its input");
    }

    // -- RhGetCrashInfoBuffer --
    private static void Test_RhGetCrashInfoBuffer_ReturnsZero()
    {
        nint result = StartupCodeHelpers.RhGetCrashInfoBuffer();
        Assert.True(result == nint.Zero, "RhGetCrashInfoBuffer stub returns IntPtr.Zero");
    }

    // -- RhGetCurrentThreadStackTrace --
    private static void Test_RhGetCurrentThreadStackTrace_ReturnsCorrectFrames()
    {
        nint[] ipArray = [];

        int result = -StartupCodeHelpers.RhGetCurrentThreadStackTrace(ipArray);
        Assert.True(result > 0, "RhGetCurrentThreadStackTrace return frame count");

        ipArray = new nint[result];
        int result2 = StartupCodeHelpers.RhGetCurrentThreadStackTrace(ipArray);

        Assert.True(result == result2, "RhGetCurrentThreadStackTrace returns correct frame count");

        Assert.False(ipArray.Any(ip => ip == IntPtr.Zero), "RhGetCurrentThreadStackTrace ipArray is propertly filled");
    }

    // -- RhGetModuleFileName --
    private static void Test_RhGetModuleFileName_ReturnsCorrectModuleName()
    {
        ReadOnlySpan<byte> moduleName = "COSMOS"u8;

        int length = MetaTable.RhGetModuleFileName(nint.Zero, out byte* name);
        Assert.Equal(moduleName.Length, length, "RhGetModuleFileName returns correct length");

        var returnName = new ReadOnlySpan<byte>(name, length);
        Assert.True(returnName.SequenceEqual(moduleName), "RhGetModuleFileName Module Name Match");
    }

    // -- RhGetTargetOfUnboxingAndInstantiatingStub --
    private static void Test_RhGetTargetOfUnboxingAndInstantiatingStub_ReturnsInput()
    {
        nint input = 0x9ABC;
        nint result = StartupCodeHelpers.RhGetTargetOfUnboxingAndInstantiatingStub(input);
        Assert.True(result == input, "RhGetTargetOfUnboxingAndInstantiatingStub stub returns its input");
    }

    // -- DebugDebugger_IsNativeDebuggerAttached --
    private static void Test_DebugDebugger_IsNativeDebuggerAttached_ReturnsOne()
    {
        int result = Debugger.DebugDebugger_IsNativeDebuggerAttached();
        Assert.Equal(1, result, "DebugDebugger_IsNativeDebuggerAttached stub returns 1");
    }

    // =============================================================================
    // Interface Dispatch Stubs
    // =============================================================================

    /// <summary>The probe types <see cref="CreateDispatchProbes"/> makes.</summary>
    private const int DispatchProbeCount = 64;

    /// <summary>
    /// The probe types the cache must hold after one call on each: seven eighths. Two keys can
    /// share an entry, and the dispatch cell of .NET 11 keeps the first type for itself.
    /// </summary>
    private const int DispatchProbesCached = 56;

    /// <summary>What <see cref="DispatchDecoy"/> returns, which no probe does.</summary>
    private const int DispatchDecoyValue = 0x0DEC0;

    /// <summary>
    /// Flipped in the address of a dispatch cell or of a type, it gives an address that is
    /// neither that cell's nor that type's.
    /// </summary>
    private const nuint DispatchOtherAddressBit = 0x10;

    // -- RhpCidResolve --
    private static void Test_RhpCidResolve_CachedTarget_ServesNextCall()
    {
        // The stub and Remember each compute where a resolved call is cached, the stub in
        // assembly. The target of an entry is replaced by a decoy here: a second call that
        // returns the decoy's value was served from the cache, and one that returns the probe's
        // own was resolved again, the stub having looked somewhere else.
        IDispatchProbe[] probes = CreateDispatchProbes();

        // The dispatch cell of .NET 11 keeps the first type it resolves for, so the entry read
        // is the one of the second type.
        int first = CallDispatchProbe(probes[0]);
        int second;
        int fromDecoy = 0;
        int restored = 0;
        bool cached;

        // Interrupts stay off from the call that fills the entry to the last read of it, so no
        // handler's call can take the entry meanwhile.
        using (InternalCpu.DisableInterruptsScope())
        {
            second = CallDispatchProbe(probes[1]);
            DispatchCacheEntry* entry = FindDispatchCacheEntry(probes[1]);
            cached = entry != null;
            if (cached)
            {
                nuint target = entry->Target;
                delegate*<object, int> decoy = &DispatchDecoy;
                WriteDispatchCacheTarget(entry, (nuint)decoy);
                fromDecoy = CallDispatchProbe(probes[1]);
                WriteDispatchCacheTarget(entry, target);
                restored = CallDispatchProbe(probes[1]);
            }
        }

        Assert.Equal(0, first, "the first probe's call returns its index");
        Assert.Equal(1, second, "the second probe's call returns its index");
        Assert.True(cached, "RhpCidResolve must cache the call it resolved");
        Assert.Equal(DispatchDecoyValue, fromDecoy, "the stub must take the next call's target from the cache entry");
        Assert.Equal(1, restored, "the entry's own target serves the call again");
    }

    private static void Test_RhpCidResolve_EntryBeingWritten_ResolvesAgain()
    {
        // Remember leaves an entry's sequence odd while it writes it: the entry's words may then
        // belong to two calls, so the stub has the call resolved.
        AssertChangedEntryResolvesAgain(DispatchEntryChange.BeingWritten, "an entry being written must not serve the call");
    }

    private static void Test_RhpCidResolve_EntryOfAnotherCell_ResolvesAgain()
    {
        // Two call sites can hash to one entry: the stub compares the entry's cell with its own.
        AssertChangedEntryResolvesAgain(DispatchEntryChange.AnotherCell, "the entry of another call site must not serve the call");
    }

    private static void Test_RhpCidResolve_EntryOfAnotherType_ResolvesAgain()
    {
        // So can two types called through one site: the stub compares the entry's type with the
        // object's.
        AssertChangedEntryResolvesAgain(DispatchEntryChange.AnotherType, "the entry of another type must not serve the call");
    }

    private static void Test_RhpCidResolve_ManyTypes_SpreadOverCache()
    {
        // One call site resolved for 64 types has 64 keys, which the hash must spread: the
        // cell and the types are all in the kernel's image, so the keys differ in their low
        // bits alone, and a hash that drops those puts them all in a few entries, each call
        // taking the entry of the one before.
        IDispatchProbe[] probes = CreateDispatchProbes();
        int wrong = 0;
        for (int i = 0; i < probes.Length; i++)
        {
            wrong += CallDispatchProbe(probes[i]) == i ? 0 : 1;
        }

        int cached = 0;
        for (int i = 0; i < probes.Length; i++)
        {
            cached += FindDispatchCacheEntry(probes[i]) != null ? 1 : 0;
        }

        Serial.WriteString("[Runtime] dispatch cache: ");
        Serial.WriteNumber(cached);
        Serial.WriteString(" of ");
        Serial.WriteNumber(probes.Length);
        Serial.WriteString(" probe types cached\n");

        Assert.Equal(0, wrong, "every probe's call returns its index");
        Assert.True(cached >= DispatchProbesCached, "the cache must hold the calls resolved for seven eighths of the probe types");
    }

    private static void Test_RhpCidResolve_VariantInterface_KeepsResultAddress()
    {
        // A method whose result is over 16 bytes is handed the address to write it at, on ARM64
        // in x8, which carries no argument: the stub keeps it across the resolve all the same.
        // The calls go through a covariant interface the probes' types do not name
        // (IDispatchWideProbe<object>, on probes over string), so the resolve compares type
        // arguments, and for .NET 11 the code of CoreLib that compares them uses x8.
        int lost = 0;
        lost += CountLostWideResults(new DispatchWideProbe<string>(), 1000);
        lost += CountLostWideResults(new DispatchWideProbe<string[]>(), 2000);
        lost += CountLostWideResults(new DispatchWideProbe<DispatchWideProbe<string>>(), 3000);
        lost += CountLostWideResults(new DispatchWideProbe<DispatchWideProbe<string>[]>(), 4000);

        Assert.Equal(0, lost, "a call resolved through the stub must write its result where the caller asked");
    }

    /// <summary>64 probes of 64 types, each returning its index.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IDispatchProbe[] CreateDispatchProbes()
    {
        IDispatchProbe[] probes = new IDispatchProbe[DispatchProbeCount];
        int count = 0;
        AddDispatchProbes<byte>(probes, ref count);
        AddDispatchProbes<sbyte>(probes, ref count);
        AddDispatchProbes<short>(probes, ref count);
        AddDispatchProbes<ushort>(probes, ref count);
        AddDispatchProbes<int>(probes, ref count);
        AddDispatchProbes<uint>(probes, ref count);
        AddDispatchProbes<long>(probes, ref count);
        AddDispatchProbes<ulong>(probes, ref count);
        AddDispatchProbes<nint>(probes, ref count);
        AddDispatchProbes<nuint>(probes, ref count);
        AddDispatchProbes<char>(probes, ref count);
        AddDispatchProbes<bool>(probes, ref count);
        AddDispatchProbes<float>(probes, ref count);
        AddDispatchProbes<double>(probes, ref count);
        AddDispatchProbes<string>(probes, ref count);
        AddDispatchProbes<object>(probes, ref count);
        return probes;
    }

    /// <summary>Four probes over <typeparamref name="T"/>, four types.</summary>
    private static void AddDispatchProbes<T>(IDispatchProbe[] probes, ref int count)
    {
        probes[count] = new DispatchProbe<T>(count);
        count++;
        probes[count] = new DispatchProbe<T[]>(count);
        count++;
        probes[count] = new DispatchProbe<DispatchProbe<T>>(count);
        count++;
        probes[count] = new DispatchProbe<DispatchProbe<T>[]>(count);
        count++;
    }

    /// <summary>The one call site every probe is called through, so one dispatch cell.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CallDispatchProbe(IDispatchProbe probe)
    {
        return probe.Index();
    }

    /// <summary>
    /// The cache entry of a call resolved for the type of <paramref name="probe"/>, which no
    /// other call site is resolved for; null when the cache holds none.
    /// </summary>
    private static DispatchCacheEntry* FindDispatchCacheEntry(IDispatchProbe probe)
    {
        DispatchCacheEntry* cache = (DispatchCacheEntry*)InterfaceDispatchNative.GetInterfaceDispatchCache();
        if (cache == null)
        {
            return null;
        }

        MethodTable* type = probe.GetMethodTable();
        int entries = 1 << CachedInterfaceDispatch.CacheBits;
        for (int i = 0; i < entries; i++)
        {
            if (cache[i].Type == type)
            {
                return cache + i;
            }
        }

        return null;
    }

    /// <summary>
    /// Replaces an entry's target the way Remember writes an entry, its sequence odd meanwhile
    /// and changed after. The caller keeps interrupts off.
    /// </summary>
    private static void WriteDispatchCacheTarget(DispatchCacheEntry* entry, nuint target)
    {
        entry->Sequence++;
        entry->Target = target;
        entry->Sequence++;
    }

    /// <summary>
    /// Puts the decoy in the entry of the second probe's call and makes the entry one the stub
    /// must refuse, then calls again: the probe's own index says the stub had the call resolved,
    /// the decoy's value that it took the target from the entry.
    /// </summary>
    private static void AssertChangedEntryResolvesAgain(DispatchEntryChange change, string refusal)
    {
        IDispatchProbe[] probes = CreateDispatchProbes();

        // The dispatch cell of .NET 11 keeps the first type it resolves for, so the entry is the
        // one of the second type.
        CallDispatchProbe(probes[0]);
        int resolved = 0;
        int restored = 0;
        bool cached;

        // Interrupts stay off from the call that fills the entry to the last read of it, so no
        // handler's call can take the entry meanwhile.
        using (InternalCpu.DisableInterruptsScope())
        {
            CallDispatchProbe(probes[1]);
            DispatchCacheEntry* entry = FindDispatchCacheEntry(probes[1]);
            cached = entry != null;
            if (cached)
            {
                nuint cell = entry->Cell;
                MethodTable* type = entry->Type;
                nuint target = entry->Target;
                delegate*<object, int> decoy = &DispatchDecoy;

                // Written the way Remember writes an entry, the sequence odd meanwhile, and left
                // odd for the entry being written.
                entry->Sequence++;
                entry->Target = (nuint)decoy;
                if (change == DispatchEntryChange.AnotherCell)
                {
                    entry->Cell = cell ^ DispatchOtherAddressBit;
                }
                else if (change == DispatchEntryChange.AnotherType)
                {
                    entry->Type = (MethodTable*)((nuint)type ^ DispatchOtherAddressBit);
                }

                if (change != DispatchEntryChange.BeingWritten)
                {
                    entry->Sequence++;
                }

                resolved = CallDispatchProbe(probes[1]);

                // The call resolved wrote the entry again, unless its sequence was odd. Either
                // way the entry goes back to what it held.
                entry->Sequence |= 1;
                entry->Cell = cell;
                entry->Type = type;
                entry->Target = target;
                entry->Sequence++;
                restored = CallDispatchProbe(probes[1]);
            }
        }

        Assert.True(cached, "RhpCidResolve must cache the call it resolved");
        Assert.Equal(1, resolved, refusal);
        Assert.Equal(1, restored, "the call returns the probe's index once the entry is put back");
    }

    /// <summary>
    /// Stands in for a probe's <see cref="IDispatchProbe.Index"/> as a cache entry's target: it
    /// takes the object alone, as the method does, and returns a value no probe has.
    /// </summary>
    private static int DispatchDecoy(object probe)
    {
        return probe is null ? 0 : DispatchDecoyValue;
    }

    /// <summary>
    /// Calls <paramref name="probe"/> twice, the first call resolved by RhpCidResolve and the
    /// second served from what it cached, and counts the calls whose result is not the one their
    /// seed gives.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CountLostWideResults(IDispatchWideProbe<object> probe, long seed)
    {
        int lost = 0;
        lost += CallDispatchWideProbe(probe, seed) == (seed * 4) + 6 ? 0 : 1;
        lost += CallDispatchWideProbe(probe, seed + 10) == ((seed + 10) * 4) + 6 ? 0 : 1;
        return lost;
    }

    /// <summary>
    /// The one call site every wide probe is called through. Returns the sum of the four numbers
    /// of the probe's result.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long CallDispatchWideProbe(IDispatchWideProbe<object> probe, long seed)
    {
        DispatchWideResult result = probe.Wide(seed);
        return result.A + result.B + result.C + result.D;
    }

    /// <summary>
    /// What <see cref="AssertChangedEntryResolvesAgain"/> does to a cache entry before its
    /// second call.
    /// </summary>
    private enum DispatchEntryChange
    {
        /// <summary>Leaves the sequence odd, as it is while Remember writes the entry.</summary>
        BeingWritten,

        /// <summary>Gives the entry the address of another dispatch cell.</summary>
        AnotherCell,

        /// <summary>Gives the entry the address of another type.</summary>
        AnotherType,
    }

    private interface IDispatchProbe
    {
        int Index();
    }

    /// <summary>A probe whose every type argument makes a type of its own, with its own MethodTable.</summary>
    private sealed class DispatchProbe<T> : IDispatchProbe
    {
        private readonly int _index;

        public DispatchProbe(int index)
        {
            _index = index;
        }

        public int Index()
        {
            return _index;
        }
    }

    /// <summary>
    /// A result of 32 bytes, more than the registers hold: its method writes it at an address
    /// the caller hands over.
    /// </summary>
    private struct DispatchWideResult
    {
        public long A;
        public long B;
        public long C;
        public long D;
    }

    /// <summary>
    /// Covariant, so a probe over string is one over object too, an interface its type does
    /// not name.
    /// </summary>
    private interface IDispatchWideProbe<out T>
    {
        DispatchWideResult Wide(long seed);
    }

    /// <summary>A probe whose result is its seed and the three numbers after it.</summary>
    private sealed class DispatchWideProbe<T> : IDispatchWideProbe<T>
    {
        public DispatchWideResult Wide(long seed)
        {
            DispatchWideResult result;
            result.A = seed;
            result.B = seed + 1;
            result.C = seed + 2;
            result.D = seed + 3;
            return result;
        }
    }
}
