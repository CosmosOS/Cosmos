![A 212-hour exposure of the Orion constellation](images/orion-gc.jpg)

*OrionGC's namesake. Image credit & copyright: [Stanislav Volskiy](https://apod.nasa.gov/apod/ap151123.html), APOD 2015 November 23.*

## Overview

The garbage collector (it identifies itself as **OrionGC** in the runtime configuration table) is a [stop-the-world](gc-concepts/stop-the-world.md), [non-moving](gc-concepts/non-moving.md), [mark-and-sweep](gc-concepts/mark-and-sweep.md) collector with a [single generation](gc-concepts/gc-generations.md). Every collection pauses all threads, marks the objects that are still reachable, frees the rest in place, and never changes a live object's address. Each linked term has a short background note in the [glossary](garbage-collector-glossary.md). The collector manages four kinds of memory:

- the [regular GC heap](#regular-heap), where every `new` allocates,
- the [pinned object heap](#pinned-heap), for objects whose address must never change,
- the [GC handle store](#handle-store), references to heap objects held from outside the heap,
- [frozen segments](#frozen-segments), read-only objects baked into the kernel binary, never collected.

The GC usually operates in a threaded kernel, but does not require one. When the [scheduler](scheduler.md) is running, it preempts threads from the timer interrupt, keeps every live thread in a global registry the GC scans from, and stores each thread's allocation state on its `SchedulerThread` control block; interrupt handlers allocate too (the scheduler tick, input drivers). Before the scheduler starts, or in kernels that compile it out, the GC works the same way with a single static allocation context and the current stack as the only stack root. In either mode there is no dedicated GC thread: a collection runs on whichever thread triggered it, with interrupts masked on its CPU and every other CPU held in the stop rendezvous ([Stopping the world](#stopping-the-world)), so no thread switch, interrupt handler or other CPU can observe the heap mid-collection.

Since every thread and interrupt handler can allocate, allocation goes through per-thread [TLABs](gc-concepts/tlab.md) (thread-local allocation buffers): each thread bumps a pointer inside its own buffer and touches shared state, under the heap lock, only when the buffer runs out and needs a refill, or to register an object whose type has a finalizer. Collection is a last resort. When a refill fails, the collector first grows the heap; `Collect()` runs only when the page allocator itself has nothing left to give, or when called explicitly.

Marking starts from the [roots](gc-concepts/gc-roots.md), the reference-holding locations that exist outside the heap. OrionGC scans three groups: the stack of the thread that triggered the collection, scanned [precisely](gc-concepts/conservative-vs-precise.md) from NativeAOT GCInfo (see [Precise Stack Scanning (GCInfo)](garbage-collector-gcinfo.md)); the stacks and saved registers of every other registered thread, scanned conservatively; and the strong GC handles (the handle types that keep their target alive). Static fields need no separate scan: during module initialization, the objects that hold each module's static fields are gathered into spine arrays kept alive by a strong handle, so the handle scan reaches every static field transitively.

That scanning split constrains the whole design. A preempted thread can be stopped at any instruction, so its stack can only be scanned conservatively, and a conservative reference pins its target: a word that merely looks like a heap pointer might be an integer, so the collector may never relocate the object it appears to point to. Non-moving in turn keeps the rest simple: object addresses are stable for life, and pinning costs nothing. A single generation means no [write barriers or remembered sets](gc-concepts/gc-generations.md); reference stores compile to plain writes. The recurring trade is throughput for simplicity and verifiability: every collection scans the whole heap, but every structure can be walked by hand and the accounting is exact, down to the freed-object counts the [test suite](#tests) asserts. What the design gives up is collected in [Limitations and evolution](#limitations-and-evolution).

The code lives in `src/Cosmos.Kernel.Core/Memory/GarbageCollector/`. The `GarbageCollector` class itself is a static partial class split by phase (`.Alloc`, `.Tlab`, `.Mark`, `.Sweep`, and so on); segments, handles, and the TLAB struct sit in their own types, and the `GcInfo/` folder holds the decoder for the precise stack scan. The full file map is in [Source files](#source-files) at the end of this article.

---

## Core structures

Four data shapes underpin everything else in this article: the type descriptor the compiler emits for every managed type, the object as the GC sees it, the free block that describes dead space, and the per-thread allocation state. Every later section builds on these.

### MethodTable

Every managed type has a `MethodTable`, a type descriptor that is never on the GC heap. ILC (the NativeAOT ahead-of-time compiler; see [Kernel Compilation Steps](build/kernel-compilation-steps.md)) emits one for every type it compiles, into the kernel's data sections. The GC reads a handful of its fields:

| Field | Purpose |
|-------|---------|
| `RawBaseSize` | Size of a fixed-size object in bytes |
| `BaseSize` / `ComponentSize` | Base size plus per-element size for arrays and strings |
| `HasComponentSize` | True for arrays and strings |
| `ContainsGCPointers` | True if instances contain references the GC must trace |

A few types get their `MethodTable` while the kernel runs. ILC compiles a generic virtual method once for all the reference types it can be called with, and the runtime's type loader builds the types that shared code names when the call is first made: the iterator behind LINQ's `Where(...).Select(...)` over reference types is the common case. The type loader takes that memory from the unmanaged heap, which is in the higher half on x64 and at its physical addresses on ARM64, so no address bound tells such a `MethodTable` from data.

The GC uses those two places as a validity filter (`IsMethodTable`): the first word of a candidate object is a `MethodTable` when it points into the kernel image or into the unmanaged heap. A candidate whose first word is null, points inside the GC heap or has a clear low half cannot be a real object. The clear low half is how the [runtime object header](gc-concepts/object-header.md) of a neighbor reads when a walk lands on the slot that holds it (see [Sweep phase](#sweep-phase)): a thin lock's thread id there is that many times 4 GiB, which on ARM64 can be an address in the unmanaged heap.

The one thing these fields do not describe is where the references inside an instance sit. That layout lives in the GCDesc stored just before the `MethodTable` (see [GCDesc](#gcdesc)).

### Object header

Every object on the GC heap starts with a [`GCObject`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCObject.cs) header:

| Offset | Size (x64) | Contents | Notes |
|--------|------------|----------|-------|
| 0 | 8 bytes | `MethodTable*` | Bit 0 doubles as the mark bit |
| 8 | 4 bytes | `Length` | Element count; only arrays and strings have this slot |
| 8, 12 or 16 | rest of the object | Fields or elements | Fields start at 8 for fixed-size objects; string characters at 12; array elements at 16 (4 padding bytes after `Length`) |

`MethodTable` pointers are aligned, so bit 0 is normally zero. `Mark()` sets it, `Unmark()` clears it, and `GetMethodTable()` masks it off before dereferencing. `ComputeSize()` returns `BaseSize + Length * ComponentSize` for arrays and strings, `RawBaseSize` for everything else.

### FreeBlock

Dead space is described by `FreeBlock` entries linked into size-class free lists. A `FreeBlock` is laid out so the sweep can walk over it like an object, with the marker `MethodTable` at offset 0 and `Size` where `GCObject.Length` sits:

| Offset | Size (x64) | Contents | Notes |
|--------|------------|----------|-------|
| 0 | 8 bytes | `MethodTable*` | Points at the `s_freeMethodTable` marker that identifies free blocks |
| 8 | 4 bytes | `Size` | Total size of this free block (4 bytes of padding follow) |
| 16 | 8 bytes | `Next*` | Next free block in the same size class |

The header is 24 bytes, which is why `MinBlockSize` is 24: every allocation is rounded up to at least that, so any object can later be turned into a free block in place.

### AllocContext (TLAB)

[`AllocContext`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/AllocContext.cs) is the per-thread allocation state (the [TLAB](gc-concepts/tlab.md) itself), stored inline on each `SchedulerThread` (with a static fallback context used before the scheduler runs, and for the whole kernel lifetime when the scheduler is compiled out):

| Field | Meaning |
|-------|---------|
| `AllocPtr` | Current allocation pointer, advances toward `AllocLimit` |
| `AllocLimit` | End of the TLAB; reaching it forces a refill |
| `AllocBytes` | Cumulative bytes this thread allocated on the regular heap |
| `AllocBytesUoh` | Cumulative bytes this thread allocated on the pinned heap |

---

## Memory layout

This section answers where managed memory lives and how the GC finds its way around it: the anatomy of one segment and its brick table, how segments chain into the two heaps, then the two structures that sit beside the heaps (the handle store and the frozen segments), and finally what deliberately stays outside the GC's reach.

### Segments

A segment is a contiguous range of pages from the page allocator (`PageType.GCHeap`). The [`GCSegment`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCSegment.cs) header sits at the base of the allocation, followed by the segment's brick table, then 8 reserved bytes, then the usable region:

<div style="overflow-x:auto">
<img src="images/diagrams/gc-segment-layout.svg" alt="Memory layout of one GC segment: the GCSegment header, the brick table, 8 reserved bytes, then the usable region. Start points at the first usable byte, Bump at the boundary between allocated objects and free space, End one past the last byte, Next at the following segment." style="width:100%;min-width:620px;max-width:760px">
</div>

The strip is one contiguous allocation in address order, page-aligned base on the left. `Start` points at the first byte after the reserved slot, `Bump` at the boundary where the next allocation lands (it advances toward `End`, one past the segment's last byte), and `Next` links the segments into the chains shown below. `TotalSize` is `End - Start`; `UsedSize` counts the bytes in use before sweep.

- `Start` to `Bump` holds allocated objects and free blocks left behind by earlier collections.
- `Bump` to `End` is untouched space; [bump allocation](gc-concepts/bump-allocation.md) hands out memory from `Bump` and advances it.
- The 8 reserved bytes before `Start` exist because the runtime writes a [runtime object header](gc-concepts/object-header.md) (identity hash or thin lock) at `objRef - 4`. For the first object in a segment that write must land in reserved filler instead of the segment's own metadata.

Segment allocation lives in [`GCSegmentManager`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCSegmentManager.cs). `AllocateSegment(requestedSize)` clamps the request to at least one page, sizes the brick table, rounds the total up to whole pages, and appends the new segment to its manager's linked list. Page rounding slack is given to the usable region, so `TotalSize` is usually a bit larger than the request.

### Brick table

During marking the GC sometimes holds an address that points into the middle of an object rather than at its start: a `ref` to an array element, or the reference inside a `Span<T>` (see [Interior pointers](#interior-pointers)). To mark the object it must first find where the object starts, and heap memory offers no way back: objects sit end to end with no back-pointers, so the only guaranteed way to find a start from an arbitrary interior address is to walk the segment from `Start`, object by object, until reaching the one that contains the address.

The brick table was meant to shorten that walk: a coarse per-segment index of where objects start, so a lookup could jump close to the target and walk forward only a short distance. The standard .NET GC keeps a brick table for the same job, which is where the name comes from.

The mechanics: the usable region is divided into chunks of 255 pointer-sized slots (about 2 KiB, sized so a slot index fits in one byte), and the table stores one byte per chunk holding the 1-based slot index of the last recorded object start in that chunk (0 means none). `GCSegment.MarkObject(addr)` records starts at allocation time: on the pinned heap that is every object, but on the regular heap only each buffer bump-allocated from the segment, which in practice means each TLAB.

The table is currently written but never read, because its entries are not a safe place to start a walk. They are incomplete: the objects that follow the first one inside a TLAB are never recorded, and a TLAB recycled from the free list adds no entry at all. They are also stale: nothing clears an entry when a sweep pulls `Bump` back or a free-list refill reuses the space, and `MarkObject` only ever raises an entry, so an old entry can point into the middle of a live object, where a walk would read object data as headers. The interior-pointer lookup therefore always walks from `Start`. That stays cheap because segments are small: a new segment is sized for the request that needed it, which is at least one page, 8 KiB for a TLAB refill, or one large object.

### Segment chains

#### Regular heap

The regular chain is the managed heap, the memory behind every `new` in kernel C# code. Class instances, arrays, strings and boxed values all start life in one of its segments; user code never picks a segment, the allocator does. Growing the heap means appending a segment to the chain; shrinking it means returning an empty segment to the page allocator. The standard .NET GC organizes its heap the same way, in segments or regions carved from larger reservations.

> [!NOTE]
> Official docs: [Fundamentals of garbage collection](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/fundamentals).

#### Pinned heap

The pinned chain exists because an object's address sometimes escapes the GC's world: a buffer handed to a device for DMA, a struct passed to native code, a pointer taken with `fixed`. In standard .NET, where the collector compacts, such objects must be pinned so they are not relocated mid-operation, either temporarily (the `fixed` statement, `GCHandle.Alloc` with `GCHandleType.Pinned`) or for their whole lifetime by allocating them on a dedicated pinned object heap (`GC.AllocateArray<T>(length, pinned: true)`), which keeps long-lived pinned objects from fragmenting the main heap. In OrionGC nothing ever moves, so pinning adds no constraint; the pinned chain honors the runtime's pinned-heap flag with a segment list of its own (see [Pinned allocation](#pinned-allocation) for the mechanics).

> [!NOTE]
> Official docs: [the fixed statement](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/statements/fixed), [GC.AllocateArray](https://learn.microsoft.com/en-us/dotnet/api/system.gc.allocatearray), [Internals of the Pinned Object Heap](https://devblogs.microsoft.com/dotnet/internals-of-the-poh/).

Both heaps keep their segments in a singly linked list, each owned by its own `GCSegmentManager` instance (`s_segmentManager` for the regular heap, `s_pinnedSegmentManager` for the pinned one):

<div style="overflow-x:auto">
<img src="images/diagrams/gc-segment-chains.svg" alt="The two segment chains, drawn identically. Regular heap: Segments points at Seg 0 (FULL), Next links lead through Seg 1 (SEMIFULL) and elided further segments to Seg N (FREE), then null; TailSegment points at Seg N; s_lastSegment and s_currentSegment point at Seg 1. Pinned heap: the same shape with Pin 0 (FULL) and Pin 1 (SEMIFULL) through Pin N (FREE) to null; TailSegment points at Pin N and s_currentPinnedSegment at Pin 1." style="width:100%;min-width:620px;max-width:760px">
</div>

`s_lastSegment` is the segment where the next bump attempt starts; `s_currentSegment` mirrors it (every update site assigns both the same segment). Objects allocated with the `GC_ALLOC_PINNED_OBJECT_HEAP` flag go to the pinned chain instead.

After each collection the segments of both chains are regrouped in FULL, SEMIFULL, FREE order, and empty segments spanning more than one page are returned to the page allocator (see [Segment reordering](#segment-reordering)).

To reject arbitrary values quickly, the GC caches a bounding box (`s_gcHeapMin` / `s_gcHeapMax`) over the regular segments. `IsInGCHeap` checks the box first, then walks the segment list; anything outside the box, or inside the box but between segments, is checked against the pinned chain with a plain linear walk (`IsInPinnedHeap`). The box is recomputed lazily whenever `s_heapRangeDirty` is set by a segment change.

### Handle store

A GC handle is a reference to a managed object that lives outside normal root scanning and has an explicit lifetime: code allocates the handle, uses it, and frees it. C# code meets handles in three main forms. `GCHandle.Alloc` keeps an object alive (and optionally pinned) while native code holds a raw pointer to it, the interop pattern. `WeakReference` observes an object without keeping it alive, the cache pattern. `DependentHandle`, the mechanism behind `ConditionalWeakTable`, ties one object's lifetime to another's, which is how extra state gets attached to objects that cannot be modified. The kernel runtime is a client too: its internal caches and the statics spine from the overview live behind handles.

> [!NOTE]
> Official docs: [GCHandle](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.gchandle), [Weak references](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/weak-references), [DependentHandle](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.dependenthandle).

The store is owned by a single [`GCHandleManager`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCHandleManager.cs) (the `s_gCHandleManager` instance) and is organized by handle type: one `GCHandleSegmentStore` per handle type, plus a separate store for dependent handles.

| Type | Value | Keeps target alive? | Notes |
|------|-------|--------------------|-------|
| `Weak` | 0 | No | Cleared once marking finds the target dead, before [finalization](gc-concepts/finalization.md) can revive it |
| `WeakTrackResurrection` | 1 | No | Cleared only once the target is dead after finalization too |
| `Normal` | 2 | Yes | Scanned as a strong root |
| `Pinned` | 3 | Yes | Scanned as a strong root; the target sits on the non-moving heap anyway |
| dependent | 6 | Conditional | Primary in `Object`, secondary in `ExtraInfo`; matches the runtime's `HNDTYPE_DEPENDENT`. There is no named enum member for it |

Each store is a linked list of `GCHandleSegment` pages. A segment is one 4 KiB page: a 16-byte header followed by 170 handle slots of 24 bytes each:

<div style="overflow-x:auto">
<img src="images/diagrams/gc-handle-store.svg" alt="The handle store. Top: one GCHandleSegmentStore is a linked list of GCHandleSegment pages, _head pointing at Page 0, Next links leading through Page 1 and elided further pages to Page N and then null; _tail points at Page N and allocation tries the tail first. Bottom: inside one 4 KiB page, a 16-byte header (Next and the packed _freeHead word) followed by 170 GCHandle slots of 24 bytes; _freeHead holds the index of the first free slot and free slots chain to the next free index through ExtraInfo." style="width:100%;min-width:620px;max-width:760px">
</div>

A `GCHandle` slot is `{ GCObject* Object; nint ExtraInfo; GCHandleType Type; }`. Free slots are stamped with the sentinel type `(GCHandleType)(-1)` and chained through `ExtraInfo` into an intra-segment free list. The list head, the alive count, and an [ABA](gc-concepts/aba-problem.md) version tag are packed into one 64-bit word updated with `Interlocked.CompareExchange`, so slot allocation and free are lock-free within a segment. When every segment of a store is full, the store allocates one more page and appends it under the store's chain lock, one of the three the collector counts ([Stopping the world](#stopping-the-world)): two threads growing the store at once would otherwise each link a segment onto the same tail, and the second link would orphan the first, whose handles no collection would scan or clear. The chain only grows, so finding a segment with room reads it without the lock; the collector takes the lock to walk a store clearing dead targets.

A handle value handed to the runtime is simply the address of its slot. Allocation, `RhHandleSet`, dependent secondary access, and freeing all cast the `IntPtr` back to a `GCHandle*`.

During collection, `Normal` and `Pinned` stores are scanned as roots, dependent handles are processed by a convergence loop, and weak handles are never scanned; see [Handles during marking](#handles-during-marking).

### Frozen segments

Objects whose contents are known at build time do not need to be built at runtime. ILC lays out string literals, frozen arrays and preinitialized static data as ready-made objects in the kernel binary's data sections, so they exist from the first instruction at addresses that never change, occupy no heap space, and cost the collector nothing. There is no C# API for this; code gets it automatically by using string literals and static data the compiler can evaluate ahead of time. Upstream .NET calls this the non-GC heap.

> [!NOTE]
> Official docs: [NonGC-Heap design notes](https://github.com/dotnet/runtime/blob/main/docs/design/features/NonGC-Heap.md).

The runtime registers each such region at startup through `RhRegisterFrozenSegment`, and `ManagedModule` registers each module's `FrozenObjectRegion` directly. The GC records them in a linked list of `FrozenSegmentInfo` nodes carved from a bump-allocated metadata page:

<div style="overflow-x:auto">
<img src="images/diagrams/gc-frozen-segments.svg" alt="The frozen segment registry. s_frozenSegments points at Info 0, the first FrozenSegmentInfo node; Next links lead to Info 1 and then null. Each node's Start points down at a region of read-only objects such as string literals and frozen arrays. The nodes are carved from a bump-allocated metadata page." style="width:100%;min-width:620px;max-width:760px">
</div>

Frozen segments take no part in mark or sweep. `IsInFrozenSegment` answers membership queries (bounded by `AllocSize`), and `GetObjectGeneration` reports frozen objects as outside the GC generations. Staying out of the mark phase rests on an assumption the kernel does not verify: a frozen object must never hold the only reference to a regular-heap object (see [Limitations and evolution](#limitations-and-evolution)).

### What the GC does not touch

The kernel's malloc-style heaps (SmallHeap, MediumHeap, LargeHeap in `Memory/Heap/`) are not part of the GC. Managed objects never live there, and the sweep deliberately never walks them: a live unmanaged block whose first word happens to hold a GC heap pointer would be indistinguishable from an unmarked object header, and sweeping it would free live memory (issue [#386](https://github.com/valentinbreiz/nativeaot-patcher/issues/386), covered by the `GC_MallocHeapNotSwept` test). Their one entry point, `Heap` (`Alloc`, `Free`, `Realloc`, and the prune of empty small-heap pages after a collection), takes an IRQ-safe spinlock of its own around the sub-heaps' chains, as `PageAllocator` does around its page table: thread stacks, the runtime's unmanaged blocks and `NativeMemory` allocate there from any thread.

---

## Allocation

This section answers how a `new` becomes a pointer in a handful of instructions, and what happens when the fast path runs out. The request travels from the runtime's exported helpers through the thread's TLAB, and on a miss falls back to the free lists, segment bumping, new segments, and only then a collection.

### Runtime bridge

The NativeAOT runtime calls exported functions in [`Memory.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/Memory.cs). The allocation exports funnel into `GarbageCollector.AllocObject(size, flags)`; before the GC is initialized they fall back to the boot allocator (`MemoryOp.Alloc` plus an explicit zero).

| Runtime export | Maps to | Purpose |
|----------------|---------|---------|
| `RhpNewFast` | `AllocObject(RawBaseSize)` | Fixed-size object |
| `RhpNewArray`, `RhpNewArrayFast`, `RhpNewPtrArrayFast` | `AllocObject(BaseSize + length * ComponentSize)` | Arrays; a negative length returns null |
| `RhNewArray` | `RhAllocateNewArray` with no flags | Arrays |
| `RhAllocateNewArray` | `AllocObject(size, flags)` | Arrays, with allocation flags |
| `RhAllocateNewObject` | `AllocObject(RawBaseSize, flags)` | Object with flags (used with the pinned flag for GC statics) |
| `RhNewString`, `RhNewVariableSizeObject` | `RhpNewArray` | Strings and other variable-size objects |

The handle and frozen-segment exports:

| Runtime export | Maps to | Purpose |
|----------------|---------|---------|
| `RhpHandleAlloc` | `AllocateHandler(obj, type, IntPtr.Zero)` | Allocate a handle of a given type |
| `RhpHandleAllocDependent` | `AllocateHandler(primary, (GCHandleType)6, secondary)` | Allocate a dependent handle for a primary/secondary pair |
| `RhHandleSet` | `HandleSetPrimary` | Point an existing handle at a new target |
| `RhHandleFree` | `FreeHandle` | Return the slot to its segment's free list |
| `RhRegisterFrozenSegment` | `RegisterFrozenSegment` | Register a frozen region at startup |
| `RhUpdateFrozenSegment` | `UpdateFrozenSegment` | Update a registered frozen region's bounds |

The finalization exports live in [`GC.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/GC.cs) beside `RhGetMaxGcGeneration`, and back the `GC` class's finalizer methods and `GC.MaxGeneration`; [Finalization](#finalization) describes what they act on:

| Runtime export | Maps to | Purpose |
|----------------|---------|---------|
| `RhSuppressFinalize` | `SuppressFinalize` | `GC.SuppressFinalize`: cancel every registration of the object |
| `RhReRegisterForFinalize` | `TryRegisterForFinalize` | `GC.ReRegisterForFinalize`: register the object once more; false makes CoreLib throw `OutOfMemoryException` |
| `RhWaitForPendingFinalizers` | `WaitPendingFinalizers` | `GC.WaitForPendingFinalizers`: waits for a pass of the finalizer thread, or runs the queue on the calling thread when the thread is off |
| `RhGetMaxGcGeneration` | returns `0` | `GC.MaxGeneration`: the collector has a single generation |

Of the allocation flags, `GC_ALLOC_PINNED_OBJECT_HEAP` and `GC_ALLOC_FINALIZE` are honored. The finalization flag is the request to register the object for finalization, as in .NET: `RhpNewFinalizable`, the helper ILC calls for every `new` of a type with a finalizer, passes it, and `RhNewObject`, the slow path CoreLib takes for `MemberwiseClone`, `GetUninitializedObject` and reflection, routes a finalizable type through that helper; an allocation of such a type without the flag (`RhAllocateNewObject` from a caller that does not set it) is not registered and is reclaimed without its finalizer running. The alignment and optional-zeroing flags are accepted and ignored, and regular-heap allocations are always handed out zeroed.

### Allocation flow

`AllocObject` runs entirely inside `DisableInterruptsScope`: interrupt handlers allocate too (scheduler tick, input), and an interleaved refill on the same context would mix pointers from two different TLABs (issue [#382](https://github.com/valentinbreiz/nativeaot-patcher/issues/382)). The mask is the whole exclusion the fast path needs, since a TLAB belongs to one thread and a thread runs on one CPU at a time; everything past the fast path takes the heap lock on top, against the other CPUs.

```mermaid
flowchart TD
    REQ["AllocObject(size, flags)"] --> PINNED{Pinned flag?}
    PINNED -->|yes| PIN["AllocPinnedObject:
    bump in current pinned segment,
    or allocate a new pinned segment"]
    PINNED -->|no| ALIGN["Align size, enforce 24-byte minimum"]
    ALIGN --> TLAB{"Fits in the thread's TLAB?"}
    TLAB -->|yes| RET["Advance AllocPtr, return"]
    TLAB -->|no| REFILL["RefillAllocContext"]
    REFILL -->|success| RET
    REFILL -->|failure| GC["Collect()"]
    GC --> REFILL2["RefillAllocContext (retry)"]
    REFILL2 -->|success| RET
    REFILL2 -->|failure| NULL["return null"]
```

The fast path is two pointer operations: if `AllocPtr + size <= AllocLimit`, bump and return. Everything else happens during refill.

### TLAB refill

`RefillAllocContext` (in [`GarbageCollector.Tlab.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Tlab.cs)) replaces an exhausted TLAB, trying cheap sources before expensive ones: recycled [free-list](#free-lists) space first, then untouched segment space, then new pages, and a collection only when everything else has failed. It runs under the heap lock, the one lock every allocation slow path takes against the other CPUs, and counts itself: each collection prints the refills since the previous one (`[GC] Collection #n, refills since the last: m`), which is how the TLAB size is measured under load.

```mermaid
flowchart TD
    REF["RefillAllocContext(size)"] --> STAMP["Stamp the old TLAB's unused
    tail back to the free list"]
    STAMP --> S1{"1. Free-list block of
    max(size, TlabSize)?"}
    S1 -->|found| OK["New TLAB, object
    carved from its start"]
    S1 -->|none| S2{"2. Bump that size
    in s_lastSegment?"}
    S2 -->|fits| OK
    S2 -->|full| S3{"3. Largest free-list block
    that still fits the object?
    (AllocLargestFromFreeListRaw)"}
    S3 -->|"found: taken whole as a
    smaller-than-usual TLAB"| OK
    S3 -->|none| S4{"4. Walk all segments from
    s_lastSegment (wrapping once),
    else a new segment
    (AllocateObjectSlowRaw)"}
    S4 -->|space found| OK
    S4 -->|none| Q{"5. Request smaller
    than TlabSize?"}
    Q -->|yes| S5{"Exact-size retry:
    free list, then segment
    walk / new segment"}
    Q -->|no| FAIL["Refill failed:
    AllocObjectSlow runs Collect()
    and retries the refill once"]
    S5 -->|found| OK
    S5 -->|none| FAIL
```

`TlabSize` is 8 KiB. Step 3 is what keeps a partially live segment usable: after a sweep, surviving objects chop the free space into blocks smaller than 8 KiB, so a refill that insisted on a full-size TLAB would always fail there and grow the heap instead; taking the largest block whole as a smaller-than-usual TLAB recycles that space.

Note the overall ordering: the heap grows before a collection is attempted. `Collect` only runs once the page allocator itself has nothing left to give, and if the refill retry after it also fails, allocation returns null. The refill releases the heap lock before `AllocObjectSlow` collects, so the stop is claimed with nothing another CPU's collection could wait for; and when another CPU collected while this one waited for the stop, the collection is skipped and the refill retried on what it freed.

### Free lists

In a non-moving collector the space the sweep reclaims stays where it is, scattered between the surviving objects, and bump allocation cannot reach it: the `Bump` cursor only advances into untouched space. The free lists are how that scattered space gets used again. Every hole the sweep finds, and every returned TLAB tail, is filed as a [FreeBlock](#freeblock), and TLAB refills draw from these lists before touching fresh segment space.

Finding a fitting hole has to be fast, so the blocks are bucketed into 12 size classes, powers of two from 16 to 32768 bytes; a lookup jumps straight to the smallest class that can satisfy the request instead of scanning one long list. It walks the classes upward and takes the first block that either fits exactly or leaves a remainder of at least 24 bytes; the remainder becomes a free block of its own and is filed back. The 24-byte floor is `MinBlockSize`, the smallest space that can still hold a `FreeBlock` header. Blocks larger than 32768 bytes are filed under the last class.

The lists never survive a collection: they are cleared when it starts and rebuilt by the sweep. The sweep coalesces neighboring dead space into fresh, larger runs, so entries recorded before it would describe blocks that no longer exist; rebuilding from scratch keeps the lists trustworthy with no extra bookkeeping.

One rule protects the neighbors: when a run of dead space is filed as a free block, its last 8 bytes (`ReservedHeaderSlotSize`) are left out of the block. Those bytes sit directly in front of the object that follows the run, exactly where the runtime writes that object's [runtime object header](gc-concepts/object-header.md) (the identity hash or thin lock, at `objRef - 4`); recycling them would let a new allocation overwrite a live neighbor's header. Filing therefore needs a run of at least 32 bytes: `MinBlockSize` (24) for the block plus the 8-byte tail. A block already on the lists is fully allocatable, which is why splitting one only needs a 24-byte remainder.

### Returning TLABs

`Collect` starts by returning every allocation context: each registered thread's TLAB and the static fallback context (`ReturnAllAllocContexts`). A gap of at least 32 bytes (the filing minimum from [Free lists](#free-lists)) is stamped in place as a `FreeBlock` and pushed onto the free list; smaller gaps are just zeroed so the sweep does not trip over stale data. Afterwards every context is `null`/`null` and refills on next use. A thread's TLAB is returned the same way, under the heap lock, when the thread exits (`RetireAllocContext`, which also moves what the thread allocated to the exited threads' total) and when a created thread is reaped before it ran.

### Pinned allocation

Pinned objects bypass TLABs entirely: `AllocPinnedObject` bump-allocates, under the heap lock, in the current pinned segment, allocating a new pinned segment when it is full. Pinned allocation never draws from the free lists (though pinned free space discovered by the sweep does flow into them). The pinned heap exists for objects whose address must stay stable, such as the GC statics base objects that `ManagedModule.InitializeStatics` allocates with the pinned flag.

---

## Collection

A collection marks everything reachable, then reclaims everything that is not. The phase order below is forced by dependencies: TLABs must be returned before anything walks the heap, weak handles can only be judged once marking is complete, the dead objects that have a finalizer are revived between the clearing of the two kinds of weak handle, the free lists are rebuilt by the sweep that empties them, and the segment chains are tidied last so the next allocation lands well. `Collect` claims the stop first and the heap lock inside it ([Stopping the world](#stopping-the-world)): a CPU waiting for the stop holds nothing another CPU's collection needs, and the policy swap, which allocates under a stop it owns, enters the stop a second time without stopping anyone twice. The finalizers themselves run outside the masked section: `SignalPendingFinalizers` runs them or wakes the finalizer thread, and leaves them to the next allocation when the caller still has interrupts masked. `Collect()` returns the number of objects freed:

```mermaid
sequenceDiagram
    participant App as Caller
    participant GC as GarbageCollector
    participant PA as PageAllocator

    App->>GC: Collect()
    activate GC
    Note over GC: Interrupts masked; CpuStop.Enter holds every other CPU; heap lock taken
    GC->>GC: ReturnAllAllocContexts (stamp TLAB gaps)
    GC->>GC: Clear all free lists
    GC->>GC: MarkPhase (stacks, finalizer queue, handles)
    GC->>GC: ClearShortWeakHandles
    GC->>GC: MarkFinalizableObjects (queue and revive the dead finalizable objects)
    GC->>GC: ScanDependentHandles (secondaries of the revived)
    GC->>GC: ClearLongWeakHandles (resurrection-tracking, dependent)
    GC->>GC: SweepPhase (rebuild free lists)
    GC->>GC: Reorder regular segments, free empty ones
    GC->>GC: Reorder pinned segments, free empty ones
    GC->>PA: Free(empty multi-page segments)
    GC->>GC: RecomputeHeapRange
    Note over GC: Heap lock released; CpuStop.Exit lets the CPUs go; interrupts restored
    GC->>GC: SignalPendingFinalizers
    deactivate GC
    GC-->>App: freed object count
```

Generation 0 size and fragmentation are snapshotted before and after the phases, and the duration feeds `GetLastGCPercentTimeInGC`.

### Stopping the world

A collection on one CPU has to keep every other CPU out of the heap for its whole duration, and has to know where each thread those CPUs were running stopped, since those threads are scanned from their saved state. `CpuStop` ([`src/Cosmos.Kernel.Core/CPU/CpuStop.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/CPU/CpuStop.cs)) is that rendezvous (SMP phase 4, [#3342](https://github.com/CosmosOS/Cosmos/issues/3342)); the policy swap took it first, to keep every CPU out of the run structures while it allocates ([the scheduler's locks](scheduler.md#the-schedulers-locks)).

The stop has an owner, a depth and a sequence. `Enter` claims the owner word by compare-exchange, the caller having masked its own interrupts, and a CPU that loses the claim spins until the owner leaves. On the owner's first entry the sequence is bumped, the stop interrupt goes to every other online CPU (vector `0xF1` on x64, SGI 9 on ARM64), and the owner waits for each one to acknowledge with that sequence in its per-CPU block, ten seconds at most, after which every CPU that did not answer is named and the kernel panics: a CPU that cannot be stopped is a bug, not something to wait for.

The depth and the sequence are what make re-entry and consecutive stops safe. A nested entry by the owner, which is what a collection started by the policy swap's own allocations does, stops nobody again, since the held CPUs' contexts are already saved. `Exit` at depth zero publishes the released sequence and clears the owner, and a held CPU leaves once the sequence it acknowledged is released. The sequence is what tells two consecutive stops apart: a CPU that only watched the owner word could read zero between one stop's release and another CPU's claim, and either leave into the second stop or park under it with an acknowledgement nobody reads.

A held CPU answers in one of two ways. When the interrupt lands, the stop handler records the interrupted frame, the same `ThreadContext` a switch-out writes, as the current thread's saved context, acknowledges, and spins with interrupts masked until the release. When the CPU had its interrupts masked, the interrupt waits, and the CPU answers from a safepoint instead, the kernel's sense of the word rather than [GCInfo's](gc-concepts/safepoint.md): `CpuStop.Safepoint`, called from inside every masked wait of the kernel's own that can last as long as another CPU's collection, three of them: the spin of a kernel `SpinLock`, the claim of the stop itself, and the interrupt exit's wait on the on-CPU marker ([CPU affinity and load balancing](sched-concepts/cpu-affinity.md#the-mechanism)). The safepoint is one volatile read when nothing is stopping. Otherwise it captures the callee-saved registers and the stack pointer into a register display on its own stack, points the thread's saved context at that capture, acknowledges and parks; the thread is then scanned conservatively from the capture to the end of its stack with no register file to decode, every caller-saved value live across the call being in a frame above it. A CPU with a switch staged captures nothing, since both threads' contexts are already current. Interrupts stay as they were throughout: a safepoint never re-enables them, since its caller masked them for an exclusion of its own, which an interrupt let in from the safepoint would break.

The locks are what make the rendezvous safe. A collection takes three: the heap lock, the handle store's chain lock and the page allocator's. Each is taken through `SpinLock.AcquireCollectorLock`, which counts the hold in the CPU's per-CPU block (`CollectorLockDepth`), and a safepoint acknowledges only at a count of zero, so a CPU never sits stopped holding a lock the collector is about to wait for: it releases first and answers on its next wait or by the interrupt. The count is also what turns a collection started under one of those locks, which is what an allocation there can come to, into a panic naming the caller at once, rather than the stop's own panic ten seconds later naming the CPUs that never answered: `Enter` on a CPU whose count is not zero halts before it stops anyone. No other lock is counted, since the collector takes none of them, so a CPU that spins on a queue lock answers the stop from its spin, and one holding a `Mutex`'s guard answers from its next wait or as soon as its interrupts are back on. The lock order, extended from the scheduler's, is the queue locks by ascending CPU index, the registry lock, the stop, the heap lock, the chain lock, the page allocator's lock. Nothing allocates under any spinlock, one rule kept whole rather than reasoned lock by lock, since under a counted one the collection an allocation can come to would wait for its own CPU, and nothing waits under the heap lock on anything but the two locks inside it and the serial port's, which the collection's log line tries a bounded number of times and then does without (`Serial.LockSpinLimit`).

The heap lock, `GarbageCollector.s_heapLock`, serializes the slow paths across CPUs: the TLAB refill, a pinned allocation, a TLAB's return or retirement, the finalizer registry and queue, and the phases of the collection itself. The fast path does not take it. An allocation whose refill failed releases it before collecting, which is what makes the stop the outer lock and the heap lock the inner one; when two CPUs run out of memory at once, the one that loses the stop finds a collection already run when it gets it (`s_totalCollections` moved while it waited) and retries its refill on what that collection freed instead of collecting again. The finalizers' one-pass-at-a-time claim is a compare-exchange for the same reason: a flag claimed with interrupts masked would exclude only the threads sharing the CPU.

One masked wait sits outside the safepoint: the host spinlocks uACPI asks for (`uacpi_kernel_lock_spinlock` in `uacpi_host.c`) mask interrupts and spin on a word of their own. A CPU waiting there while another collected would be named by the stop's panic. Today one CPU drives uACPI at a time, the namespace load at boot, shutdown and reset, so the lock is never contended, and the host's allocations go to the unmanaged heap, so a holder never starts a collection either; the audit of the host ([#3347](https://github.com/CosmosOS/Cosmos/issues/3347)) owns it.

### Mark phase

The mark phase finds all reachable objects with a worklist. `MarkPhase` resets the mark stack, scans stack roots, marks the objects still waiting in the finalizer queue (they stay alive until their finalizer has run, see [Finalization](#finalization)), then scans GC handles.

Stack scanning is a hybrid. The GC-triggering thread is scanned precisely: it reached the collector through a managed call chain, so every return address up its stack is a call-site [safepoint](gc-concepts/safepoint.md) where GCInfo is valid, and `PreciseScanCurrentThread` walks its frames one by one and reports exactly the slots the compiler says are live, including exception [funclet](gc-concepts/funclet.md) frames. The mechanism has its own article: [Precise Stack Scanning (GCInfo)](garbage-collector-gcinfo.md).

Every other registered thread stopped at an arbitrary instruction, where a GCInfo lookup would be meaningless, so it gets a conservative scan: each saved register and every pointer-sized word of its stack is treated as a potential reference. Where the saved state comes from depends on how the thread stopped. A thread that is switched out, evicted or not yet run has the `ThreadContext` the switch-out or `InitializeStack` wrote; a thread that was running on another CPU when the collection began has the frame its CPU's stop handler recorded, or the register capture its safepoint made, which is walked from the capture up with no register decode ([Stopping the world](#stopping-the-world)). Dead threads are skipped. Replacing this last conservative path needs return-address hijacking, tracked in issue [#385](https://github.com/valentinbreiz/nativeaot-patcher/issues/385).

Both scans need to know where a stack ends, and an idle thread, the context its CPU booted in, has no stack the scheduler allocated: it runs on the bootloader stack, so its scan ends at the top that CPU captured at its entry, which its per-CPU block carries (`PerCpuBlock.BootStackTop`, which `BootStack.Top` reads for the running CPU). The kernel's `Main` runs on a thread of its own (SMP phase 5b, [#3344](https://github.com/CosmosOS/Cosmos/issues/3344)), on a stack the scheduler allocated like any other, so what a boot stack still holds is the boot code's frames, the halt loop, and the frames of an interrupt handler the stop caught there. The boot stack remains the collecting thread's in two cases: boot code that allocates before `Main`'s thread exists, and the whole of `Main` on a kernel that runs it on the boot context.

An idle thread's interrupt frames are on its boot stack too. On ARM64 `kmain` selects `SP_EL1` on the boot stack before its first frame (`_native_arm64_select_sp_el1`), and the application processors' trampoline does the same. Every boot context therefore runs EL1h like every scheduler thread, and an exception stacks its frame below the interrupted sp, not on whatever stack the firmware left in `SP_EL1`. So the conservative scan starts at the saved context on every architecture.

There is no static-root pass. `ManagedModule.InitializeStatics` stores every module's GC-statics base objects in a spine array reachable from a strong (`Normal`) GC handle, so scanning the handle stores covers all static fields transitively (the `GC_StaticOnlyReachability` test proves this).

Every candidate pointer, whatever root produced it, goes through `TryMarkRoot(value)`: a cheap membership test, then the standard mark loop that drains the worklist:

```mermaid
flowchart TD
    ROOT["TryMarkRoot(value)"] --> INHEAP{"IsInGCHeap(value)?
    (regular or pinned segments)"}
    INHEAP -->|no| DROP["Rejected: not a heap object"]
    INHEAP -->|yes| PUSH["PushMarkStack(value)"]
    PUSH --> POP{"Mark stack empty?"}
    POP -->|yes| DONE["Done, next root"]
    POP -->|no| READ["PopMarkStack(),
    GetMethodTable() masks
    off the mark bit"]
    READ --> MT{"IsMethodTable()?
    (in the kernel image or
    in the unmanaged heap)"}
    MT -->|no| POP
    MT -->|yes| MARKED{"IsMarked?"}
    MARKED -->|yes| POP
    MARKED -->|no| SET["Mark(): set bit 0
    of the MethodTable word"]
    SET --> PTRS{"ContainsGCPointers?"}
    PTRS -->|no| POP
    PTRS -->|yes| ENUM["EnumerateReferences():
    PushMarkStack() for
    each child reference"]
    ENUM --> POP
```

The two validation steps are what make conservative scanning safe: a candidate can be any bit pattern that happened to sit in a register or stack slot, so before it is treated as an object it must both land inside a heap segment and carry a plausible `MethodTable` pointer (the validity filter from [MethodTable](#methodtable)). Precise roots go through the same checks and simply never fail them.

The mark stack starts at one page (512 entries) and grows by copying into a larger page allocation when full. If growing fails, the collector logs a warning and drops the pointer, so an allocation failure at that point can under-mark; there is no fallback.

#### GCDesc

`EnumerateReferences` decodes the **GCDesc** that ILC stores immediately before each `MethodTable`. The word at `MT[-1]` is `numSeries` and selects one of two layouts.

Normal series (`numSeries > 0`), for regular objects and reference arrays. The table rows are in memory order, lower addresses first; the GCDesc grows downward from the `MethodTable`:

| Location | Contents |
|----------|----------|
| below `MT[-1]`, extending downward | `GCDescSeries[numSeries-1]` down to `GCDescSeries[0]`, each holding `SeriesSize` and `StartOffset`; entry 0 sits nearest the count word |
| `MT[-1]` | `numSeries` (positive) |
| `MT[0]`, `MT[1]`, ... | The `MethodTable` fields themselves |

Each `GCDescSeries` describes one contiguous run of references. `SeriesSize` is stored biased by the object size, so the scanner computes `SeriesSize + objectSize` to get the byte count and walks that many words starting at `obj + StartOffset`.

Val series (`numSeries < 0`), for arrays of structs that contain references, laid out the same way:

| Location | Contents |
|----------|----------|
| below `MT[-2]`, extending downward | The `ValSerieItem` entries, each holding `Nptrs` (pointer count) and `Skip` (bytes to skip); item 0 sits nearest the offset word |
| `MT[-2]` | `startOffset` of the element data |
| `MT[-1]` | `numSeries` (negative; the entry count is its absolute value) |
| `MT[0]`, `MT[1]`, ... | The `MethodTable` fields themselves |

The scanner starts a cursor at `obj + startOffset` and, for every array element, walks the `ValSerieItem` entries: read `Nptrs` pointers, then skip `Skip` bytes, repeated `|numSeries|` times per element.

### Interior pointers

A `ref` into an array element, a `Span<T>`'s `_reference`, or any other byref can be the only live reference to an object. Such a pointer does not point at the object header, so `TryMarkRoot`'s MethodTable check would discard it and the object would be collected while still in use (issue [#384](https://github.com/valentinbreiz/nativeaot-patcher/issues/384), fixed by the interior-pointer support from [#376](https://github.com/valentinbreiz/nativeaot-patcher/issues/376) for precisely scanned frames; conservatively scanned threads still miss them, see [Limitations and evolution](#limitations-and-evolution)).

The precise stack scan fixes this for the GC-triggering thread. GCInfo tags byref slots with `GC_CALL_INTERIOR`, and the scan's root callback resolves them to their containing object with `GetParentObject` before marking:

```mermaid
flowchart TD
    BYREF["Byref slot tagged GC_CALL_INTERIOR"] --> SEG["Find the segment containing
    the address: regular chain,
    then pinned chain"]
    SEG --> FOUND{"Segment found, and
    address below its Bump?"}
    FOUND -->|no| NONE["Mark nothing"]
    FOUND -->|yes| WALK["Walk from Start with the sweep's rules:
    free block by its Size, filler word
    by one word, object by its aligned size"]
    WALK --> HIT{"Address inside
    an object?"}
    HIT -->|"no (free block or filler)"| NONE
    HIT -->|yes| MARK["TryMarkRoot on that object"]
```

Three choices in that lookup are deliberate:

- **Both chains, by address.** A slot's `GC_CALL_PINNED` flag describes the stack slot (a pinned local, which is what a `fixed` statement creates), not the heap the object came from: a `fixed` pointer into a regular-heap array and a plain `Span<T>` over a `GC.AllocateArray<T>(n, pinned: true)` array are both ordinary. The pinned sweep's free runs also feed the shared free lists, so a regular-heap TLAB can sit inside a pinned segment.
- **From `Start`.** The [brick table](#brick-table) is not a safe place to start a walk, so every lookup walks its segment from the first object.
- **The [sweep](#sweep-phase)'s stepping rules.** The walk classifies each word the way `SweepSegment` does and steps over objects by `Align(ComputeSize())`, the size the allocator reserved, so the object it finds is one `SweepSegment` also visits as an object start and unmarks for the next cycle. `ComputeSize()` alone is not a stride: strings and arrays of 1- or 2-byte elements have sizes that are not pointer multiples.

An address that lands in a free block, in filler, or past `Bump` marks nothing, rather than being handed to `TryMarkRoot` as if it were a header.

The conservative scan still only accepts pointers that hit an object header exactly. `GC_InteriorPointerRoot` is the acceptance test: an `int[2100]` reachable only through a `ref int` into element 8 must survive a collection followed by allocation churn. The first two choices have cells of their own: `GC_InteriorPointerRootMidTlab` roots an array that sits behind another object in its TLAB, so its start was never recorded in the brick table; `GC_InteriorPointerRootPinnedHeap` roots a pinned-heap array through a plain byref; and `GC_InteriorPointerRootFixed` roots a regular-heap array through a `fixed` pointer only.

### Handles during marking

Handle scanning happens after stack scanning, in two passes:

1. All `Normal` handles, then all `Pinned` handles, are marked as strong roots.
2. Dependent handles run to a fixpoint: whenever a handle's primary is marked and its secondary is not, the secondary is marked, and the loop repeats until a pass marks nothing new. This handles chains where one dependent handle's secondary is another's primary.

Weak handles are never scanned. Once marking is complete, the collector clears the target of every weak handle whose target is unmarked, in two steps around finalization. `ClearShortWeakHandles` clears the `Weak` store first, so a short weak reference reads null as soon as its target is found dead, even if a finalizer revives it. The dead objects that have a finalizer are then queued and marked, with what they reference, and the dependent-handle loop runs once more for the secondaries hanging on them. `ClearLongWeakHandles` finally clears the `WeakTrackResurrection` store and the dependent handles whose primary is still unmarked, zeroing their secondary too, since the handle no longer keeps it alive. A cleared handle stays allocated, since its owner still holds it, reads null from it, and frees it or sets a new target later.

| Type | Scanned as root? | Cleanup after mark |
|------|------------------|--------------------|
| `Weak` | No | Cleared if the target is unmarked, before finalization |
| `WeakTrackResurrection` | No | Cleared if the target is unmarked after finalization |
| `Normal` | Yes | None |
| `Pinned` | Yes | None |
| dependent (6) | Secondary, if primary is marked | Cleared if the primary is unmarked after finalization |

### Sweep phase

```mermaid
flowchart TD
    SWEEP["SweepPhase()"] --> SEG["SweepSegment() for each regular segment"]
    SWEEP --> PIN["SweepPinnedHeap()"]

    SEG --> WALK["Linear walk from Start to Bump"]
    WALK --> READ{Classify word at ptr}
    READ -->|"MT == s_freeMethodTable"| ACCUM["Old free block:
    fold into free run, advance by Size"]
    READ -->|"implausible MethodTable"| FILLER["Filler word:
    fold into free run, advance one word"]
    READ -->|marked object| LIVE["Unmark, flush free run
    to the free list"]
    READ -->|unmarked object| DEAD["Dead: extend free run,
    advance by object size"]
    ACCUM --> READ
    FILLER --> READ
    LIVE --> READ
    DEAD --> READ
```

The sweep walks each segment linearly from `Start` to `Bump`, accumulating consecutive dead space into a free run. Three kinds of non-live words are folded into the run:

- free blocks from earlier collections (first word equals the free marker `MethodTable`), advanced by their stored size;
- filler words whose first word cannot be a `MethodTable` (null, a clear low half, or inside the GC heap). These come from zeroed TLAB gaps too small to stamp, from the runtime header written at `objRef - 4` next to a gap, or from stale data. They are skipped one pointer-sized word at a time;
- unmarked objects, counted as freed.

When a marked object is reached it is unmarked for the next cycle and the pending run is flushed as a `FreeBlock` (minus the 8-byte reserved tail, which is sanitized instead of recycled). Runs smaller than 32 bytes (the filing minimum from [Free lists](#free-lists)) are dropped and become filler for the next sweep. A run that reaches `Bump` is reclaimed by moving `Bump` back instead, which is what lets an emptied segment be returned to the page allocator.

The pinned heap is swept with the same walk, minus the free-block branch; its free runs go to the shared free lists as well. If the sweep encounters an impossible size (zero, or extending past the segment end), it abandons that segment for this collection rather than walking into corruption.

### Segment reordering

After the sweep, each chain is regrouped in one pass into FULL segments first, then SEMIFULL, then FREE. Empty segments larger than one page are handed back to the page allocator; empty single-page segments are kept as ready capacity. `s_lastSegment` (and `s_currentPinnedSegment` for the pinned chain) is pointed at the first semifull segment, or the first free one, so the next allocation lands in available space. Both reorders mark the heap range dirty, and `Collect` recomputes the bounding box at the end.

---

## Finalization

A type with a finalizer (`~ClassName`) asks the collector to run that code before the object's memory is reclaimed, and the [concept page](gc-concepts/finalization.md) explains why that forces a dead object to be kept for one more collection. The implementation lives in [`GarbageCollector.Finalizer.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Finalizer.cs) and rests on two arrays of object pointers, held in pages of their own so that adding an entry never allocates on the GC heap and the collector never scans them by accident.

The registry, `s_finalizable`, holds every live object whose finalizer is still to run. `AllocObject` adds each object whose allocation carries `GC_ALLOC_FINALIZE` (the flag `RhpNewFinalizable` passes for every `new` of a type with a finalizer, see [Runtime bridge](#runtime-bridge)), and `GC.ReRegisterForFinalize` adds one more entry to an object that is not suppressed; as in .NET, an object registered twice is finalized twice. When the registry cannot grow, the allocation still succeeds, the collector logs a warning, and that object is never finalized; only `GC.ReRegisterForFinalize` reports the failure, which CoreLib turns into an `OutOfMemoryException`. The registry is not a root. During a collection, once the roots are marked and the short weak handles cleared, `MarkFinalizableObjects` moves every registered object that nothing reached into the queue, `s_finalizerQueue`, and only then marks the queued objects and what they reference. Queuing them all before marking any means an object that only another dead finalizable object references is finalized by this same collection, as .NET does. The queue is a root from then on: `MarkPhase` marks its entries in every later collection, so an object and everything it references stay alive until its finalizer has run, and its memory is reclaimed by the first collection after that which finds it dead again. If the queue cannot grow, the dead objects stay registered and alive, and the next collection tries again.

`GC.SuppressFinalize` sets a flag in the object's [runtime object header](gc-concepts/object-header.md), the 4 bytes before the object where CoreLib keeps the identity hash code and the thin lock, in one of the three bits CoreLib reserves for the collector (.NET's `BIT_SBLK_FINALIZER_RUN`); the registry and the queue are not touched, so the call costs one atomic or. A collection that finds a flagged object dead drops it from the registry instead of queuing it, and it is swept; a pass that meets a flagged entry in the queue, suppressed after a collection queued it (from another finalizer that died with it, or through a resurrection-tracking weak reference), skips it and clears the flag, as .NET does. `GC.ReRegisterForFinalize` on a flagged object clears the flag, and its registrations stand again; on an object the collection already dropped, kept alive since by another finalizer, it adds a registration back, after a linear scan of the registry and the queue that only this rare path pays. The allocator clears the flag on every finalizable object it hands out: it does not zero the header word, and a recycled block starts where a suppressed object may have died.

The finalizers never run inside the collection, which has interrupts masked, nor anywhere else interrupts are masked: a finalizer is arbitrary code, and may allocate, take locks or collect. Where they run depends on `GarbageCollector.ThreadedFinalizer`. `Kernel.Start` turns it on, right after it enables interrupts, when the `CosmosEnableFinalizerThread` switch is on, which it is by default in every kernel with a scheduler (`Sdk.targets` turns it off with the scheduler); a kernel built with the switch off, or one that overrides `Start`, leaves it off. Only Core and the ring can reach the property, since `GarbageCollector` is internal.

While it is off, the finalizers run on the thread that collected, right after the collection. When the collection ran with interrupts masked, which `Heap.Collect` does and so does a collection the allocator starts when it runs out of memory, they run on the next thread to allocate instead. The allocator checks the queue before it allocates rather than after, so the new object cannot be swept while the finalizers run. `GC.WaitForPendingFinalizers` runs the queue on the calling thread.

Turning `ThreadedFinalizer` on starts a kernel thread that runs the finalizers in passes. It has no effect when the scheduler is compiled out, and if the thread cannot start, a warning is logged and the property stays off. A collection, or an allocation that finds the queue non-empty, then only takes the thread's monitor to request a pass, and does not even do that when a request is pending or a pass is running; it never waits for the pass. `GC.WaitForPendingFinalizers` requests a pass and waits until one that began after its request has ended. It returns at once when interrupts are masked, when nothing is pending, or when a finalizer calls it, since the thread would wait for itself. Turning `ThreadedFinalizer` off stops the thread once its current pass has ended, and the collecting thread runs the finalizers again; a wait in progress, or one that begins during the stop, lasts until the thread has exited, since the queue is the thread's until then, and runs what its last pass left on the calling thread. A finalizer cannot turn it off, since the thread would wait for its own exit, so the call is logged and ignored.

One pass runs at a time, on any number of CPUs: `RunPendingFinalizers` claims a flag by compare-exchange, and returns at once when another pass holds it, a finalizer that collects included. The pass takes the queue's entries one by one, under the heap lock, and ends only when it finds the queue empty, releasing the flag in the same locked step, so what a collection queues during a pass is run by that pass. An exception a finalizer lets escape is logged and the pass goes on with the next one, where .NET would end the process.

`GCMemoryInfo.FinalizationPendingCount` reports how many objects the last collection left in the queue. It rarely drops to zero: CoreLib's `Gen2GcCallback`, which `ArrayPool` uses to trim itself, re-registers itself from its own finalizer to be called back after every collection, so each collection finds it dead again.

---

## Statistics and memory info

[`GarbageCollector.Info.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Info.cs) backs the runtime's memory queries:

- `GetStats(out totalCollections, out totalObjectsFreed)` exposes the two running counters. `Collect()`'s return value and these counters are exact: the test suite asserts the deltas match.
- `GetSimpleMemoryInfo()` fills the snapshot behind `RhGetMemoryInfo`, which is what `GC.GetGCMemoryInfo()` reads: heap size (occupied range of regular plus pinned segments), fragmented bytes (sum of all free-list blocks), committed bytes (segments, frozen segments, mark stack, free-list page, handle store pages), pinned object count (pinned-heap objects plus `Pinned` handles), collection index, and [condemned generation](gc-concepts/gc-generations.md) (always 0; the collector is not generational, so promoted bytes are always 0 too). `RhGetMemoryInfo` adds the finalization pending count beside the snapshot, read from `GetFinalizationPendingCount()`: the number of objects the last collection left in the finalizer queue.
- `GetTotalAllocatedBytes()` / `GetTotalAllocatedBytesPrecise()` back `GC.GetTotalAllocatedBytes()`. The total is summed on read, each registered thread's context and the fallback context plus what the exited threads had allocated (`RetireAllocContext` adds it under the heap lock when a thread exits), so the fast path bumps no shared word; the precise variant subtracts the unused tail of every live TLAB.
- `GetLastGCPercentTimeInGC()` derives from the last collection's duration and the interval since the previous one.
- `Variables` is the runtime configuration table; it reports `GCName = "OrionGC"` with server GC, concurrent GC, and large pages all off.

---

## Limitations and evolution

Every choice above trades something away. This section collects the sharp edges in one place, with the path out where one exists.

- **Whole-heap pauses.** A single generation and no concurrency means every collection scans every live object with every CPU stopped. That is the right trade while heaps are small; larger heaps would need generations (with their write barriers and remembered sets) or incremental marking.
- **The stop holds every CPU, and the conservative scan grows with them.** A collection holds every other online CPU for its whole duration, so a four-CPU machine idles three CPUs per collection, and every thread those CPUs were running is scanned conservatively from the frame or the capture the stop saved, with the over-retention below. Parallel marking, or a collection that lets some CPUs run, would need the barriers this collector does without.
- **A masked wait outside the kernel's locks cannot be stopped.** The stop is answered from the stop interrupt, or from the safepoint inside the kernel's spinlocks, the claim of the stop and the interrupt exit's wait; uACPI's host spinlocks mask interrupts and spin on a word of their own, with no safepoint ([Stopping the world](#stopping-the-world)). They are never contended today, one CPU driving uACPI at a time, and the stop's panic names a CPU that waits there should that change; the audit of the host ([#3347](https://github.com/CosmosOS/Cosmos/issues/3347)) owns them.
- **Conservative scanning over-retains and blocks moving.** On preempted threads, an integer that happens to resemble a heap address keeps a dead object alive, and nothing those stacks appear to reference may ever be relocated. The exit is return-address hijacking ([#385](https://github.com/valentinbreiz/nativeaot-patcher/issues/385)), which would let every thread be scanned precisely.
- **Interior pointers resolve on the precise path only.** A byref kept alive solely by a preempted thread's stack must hit an object header exactly to be found ([#376](https://github.com/valentinbreiz/nativeaot-patcher/issues/376), [#384](https://github.com/valentinbreiz/nativeaot-patcher/issues/384)).
- **Frozen segments are not traced.** A frozen object holding the only reference to a regular-heap object would not keep it alive. Frozen objects normally reference only other frozen data, so no such reference should exist, but nothing verifies it either way.
- **Finalizers run on borrowed threads without the finalizer thread.** With `CosmosEnableFinalizerThread` off, or without a scheduler, finalizers run on whichever thread collected or allocated next, under whatever plain `SpinLock` that thread holds: `KernelConsole` allocates under its lock, so a finalizer that writes to the console from there spins the CPU on itself. The thread is on by default for that reason; the finalizers the kernel ships (`Monitor`, `WeakReference`, `ConditionalWeakTable`, `SafeHandle`) take IRQ-safe locks or none.
- **A mark-stack growth failure can under-mark.** If the mark stack cannot grow mid-collection, pointers are dropped with a logged warning, and an unmarked live object would be swept. There is no overflow fallback yet.
- **Allocation failure returns null.** When even a collection cannot free enough memory, the allocation helpers return null; there is no `OutOfMemoryException` path from the allocator.

Retiring the conservative path is the keystone: once every thread can be scanned precisely, relocation stops being impossible, and compaction or generations become design options rather than non-starters.

---

## Tests

The kernel test suite in [`tests/Kernels/Cosmos.Kernel.Tests.GarbageCollector`](https://github.com/CosmosOS/Cosmos/blob/gen3/tests/Kernels/Cosmos.Kernel.Tests.GarbageCollector/Kernel.cs) runs 104 tests on the `bare` cell and again on `bare+smp4`, a four-CPU machine (`make test KERNEL=GarbageCollector`). Highlights:

- exact collection accounting (`GC_CollectBasic`, `GC_UnreachableExactCount`),
- weak and dependent handle behavior (`GC_WeakReference`, `GC_DependentHandle`, `GC_DependentHandleCleanup`), and the handle store growing under two threads at once (`GC_HandleStore_ConcurrentSegmentGrowth`),
- interior pointer roots (`GC_InteriorPointerRoot`, the acceptance test for #384, and `GC_InteriorPointerRootMidTlab`, `GC_InteriorPointerRootPinnedHeap`, `GC_InteriorPointerRootFixed`),
- statics reachability through the handle spine (`GC_StaticOnlyReachability`),
- precise stack scanning and funclet frames (`GC_PreciseStackScan`, `GC_FuncletNoFalseRoot`, `GC_FuncletNoCrashOnAllocInCatch`, `GC_StackScanPaddingStress`),
- the malloc heaps staying untouched (`GC_MallocHeapNotSwept`),
- objects of a type the type loader builds while the kernel runs (`GC_RuntimeBuiltType_*`, in `RuntimeBuiltTypeTests.cs`): marked and kept with what they reference, found behind an interior pointer, kept on the pinned heap, and stepped over by the sweep by their size,
- multithreaded allocation under repeated collections, the two workers on CPUs of their own on four CPUs (`GC_MultithreadChurnUnderCollect`),
- the stop across CPUs, on the four-CPU cell and skipped on one: three allocators on CPUs 1 to 3 building and checking object graphs while CPU 0 collects twenty times, which prints each worker's rounds, the refills during the storm and the stop acknowledgements, at least three per collection (`GC_StopTheWorld_AllocationStormOnEveryCpu`), a CPU spinning with interrupts masked on a spinlock CPU 0 holds and answering the stop from the safepoint (`GC_Stop_SafepointAcknowledgesAMaskedSpinner`), three CPUs collecting ten times each (`GC_Stop_TwoCpusCollectAtOnce`), and a collection under a stop the CPU already owns, which stops nobody again (`GC_Stop_NestedCollectionUnderAStop`),
- a collection run by a worker thread while the main thread waits, which must keep an object only the main thread's stack refers to (`GC_CollectFromWorkerThread`),
- TLAB accounting and gap stamping (`GC_TLAB_*`),
- the memory info wiring (`GC_Info_*`),
- finalization on the collecting thread (`GC_Finalizer_*`, in `FinalizerTests.cs`): finalizers run once per registration and only for unreachable objects, resurrection, suppression and re-registration (the suppressed flag beside the thin lock, left stale in a recycled header word, and on an object a collection dropped), the order against weak and dependent handles, finalizers that allocate, collect or throw, allocations made with interrupts masked, and the pending count and `GC.MaxGeneration`,
- the finalizer thread (`GC_FinalizerThread_*`, in `FinalizerThreadTests.cs`, and `GC_FinalizerThread_OnByDefault` first of all, which checks `Kernel.Start` turned it on and turns it off for the cells that check the collecting thread): starting, stopping and restarting it, waiting for its passes, including one a stop cuts into, and the same finalizer behavior run from that thread.

---

## Source files

| Area | Path |
|------|------|
| GC core | [`src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.cs) |
| Allocation | [`GarbageCollector.Alloc.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Alloc.cs), [`GarbageCollector.Tlab.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Tlab.cs) |
| Mark phase | [`GarbageCollector.Mark.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Mark.cs), [`GarbageCollector.PreciseStack.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.PreciseStack.cs) |
| GCInfo decoder (precise scan) | [`GcInfo/`](https://github.com/CosmosOS/Cosmos/tree/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GcInfo), see [Precise Stack Scanning](garbage-collector-gcinfo.md) |
| Sweep phase | [`GarbageCollector.Sweep.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Sweep.cs) |
| Segments | [`GCSegment.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCSegment.cs), [`GCSegmentManager.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCSegmentManager.cs) |
| GC handles | [`GCHandle.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCHandle.cs), [`GCHandleSegment.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCHandleSegment.cs), [`GCHandleManager.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCHandleManager.cs), [`GarbageCollector.GCHandler.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.GCHandler.cs) |
| Finalization | [`GarbageCollector.Finalizer.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Finalizer.cs) |
| Pinned heap | [`GarbageCollector.PinnedHeap.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.PinnedHeap.cs) |
| Frozen segments | [`GarbageCollector.Frozen.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Frozen.cs) |
| Statistics | [`GarbageCollector.Info.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.Info.cs) |
| Object header | [`GCObject.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/GCObject.cs) |
| TLAB struct | [`AllocContext.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/GarbageCollector/AllocContext.cs) |
| Runtime exports | [`src/Cosmos.Kernel.Core/Runtime/Memory.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/Memory.cs) |
| Module and statics setup | [`src/Cosmos.Kernel.Core/Runtime/ManagedModule.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Runtime/ManagedModule.cs) |
| Page allocator | [`src/Cosmos.Kernel.Core/Memory/PageAllocator.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Memory/PageAllocator.cs) |
| Stop rendezvous | [`src/Cosmos.Kernel.Core/CPU/CpuStop.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/CPU/CpuStop.cs), [`src/Cosmos.Kernel.Core/Scheduler/SpinLock.cs`](https://github.com/CosmosOS/Cosmos/blob/gen3/src/Cosmos.Kernel.Core/Scheduler/SpinLock.cs) |
