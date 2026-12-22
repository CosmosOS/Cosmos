// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using KernelHeap = Cosmos.Kernel.Core.Memory.Heap.Heap;

namespace Cosmos.Kernel.HAL.Diagnostics;

/// <summary>Read-only Core memory counters and existing forced collection entry point.</summary>
internal static class MemoryQuery
{
    internal static ulong PageSizeBytes => PageAllocator.PageSize;
    internal static ulong TotalPages => PageAllocator.TotalPageCount;
    internal static ulong FreePages => PageAllocator.FreePageCount;
    internal static ulong RamSizeBytes => PageAllocator.RamSize;
    internal static int GcTimePercent => GarbageCollector.GetLastGCPercentTimeInGC();
    internal static int TotalCollections => GarbageCollector.GetCollectionIndex();
    internal static int TotalObjectsFreed => GarbageCollector.GetTotalObjectsFreed();
    internal static int Collect() => KernelHeap.Collect();

    internal static void StartFinalizerThread() => GarbageCollector.ThreadedFinalizer = true;
}
