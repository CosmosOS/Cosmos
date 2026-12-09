
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Memory.Heap;

namespace Cosmos.Kernel.Plugs.System.Runtime;

[Plug(typeof(NativeMemory))]
public static unsafe partial class NativeMemoryPlug
{
    [DoesNotReturn]
    private static void ThrowAllocationFailure()
    {
        // NativeMemory must signal allocation failure with the runtime-defined
        // exception type; do not replace it with a generic exception to
        // satisfy an analyser.
        throw new OutOfMemoryException();
    }

    // The pointer returned by an aligned allocation differs from the pointer
    // returned by the heap allocator. Store the original immediately before
    // the aligned payload so AlignedFree/AlignedRealloc can release it safely.
    private struct AlignedAllocationHeader
    {
        public void* Original;
        public nuint ByteCount;
    }

    [PlugMember]
    public static void* AlignedAlloc(nuint byteCount, nuint alignment)
    {
        // The NativeMemory API accepts power-of-two alignments. We also need
        // enough space for the header; the underlying Cosmos heap is uint-sized.
        if (alignment == 0 || (alignment & (alignment - 1)) != 0)
        {
            throw new ArgumentException("Alignment must be a non-zero power of two.", nameof(alignment));
        }

        nuint actualAlignment = alignment < (nuint)sizeof(nuint)
            ? (nuint)sizeof(nuint) : alignment;
        nuint payloadBytes = byteCount == 0 ? 1 : byteCount;
        nuint overhead = checked(actualAlignment - 1 + (nuint)sizeof(AlignedAllocationHeader));
        if (payloadBytes > uint.MaxValue || overhead > uint.MaxValue - payloadBytes)
        {
            ThrowAllocationFailure();
        }

        byte* original = (byte*)MemoryOp.Alloc((uint)(payloadBytes + overhead));
        if (original == null)
        {
            ThrowAllocationFailure();
        }

        nuint alignedAddress = ((nuint)original + (nuint)sizeof(AlignedAllocationHeader)
            + actualAlignment - 1) & ~(actualAlignment - 1);
        AlignedAllocationHeader* header = (AlignedAllocationHeader*)alignedAddress - 1;
        header->Original = original;
        header->ByteCount = byteCount;
        return (void*)alignedAddress;
    }

    [PlugMember]
    public static void AlignedFree(void* ptr)
    {
        if (ptr == null)
        {
            return;
        }

        AlignedAllocationHeader* header = (AlignedAllocationHeader*)ptr - 1;
        MemoryOp.Free(header->Original);
    }

    [PlugMember]
    public static void* AlignedRealloc(void* ptr, nuint byteCount, nuint alignment)
    {
        if (ptr == null)
        {
            return AlignedAlloc(byteCount, alignment);
        }

        AlignedAllocationHeader* oldHeader = (AlignedAllocationHeader*)ptr - 1;
        nuint oldByteCount = oldHeader->ByteCount;
        byte* result = (byte*)AlignedAlloc(byteCount, alignment);
        nuint remaining = oldByteCount < byteCount ? oldByteCount : byteCount;
        byte* input = (byte*)ptr;
        byte* output = result;
        while (remaining != 0)
        {
            int chunk = remaining > int.MaxValue ? int.MaxValue : (int)remaining;
            MemoryOp.MemMove(output, input, chunk);
            input += chunk;
            output += chunk;
            remaining -= (nuint)chunk;
        }

        AlignedFree(ptr);
        return result;
    }

    [PlugMember]
    public static void* Alloc(nuint byteCount)
    {
        if (byteCount > uint.MaxValue)
        {
            ThrowAllocationFailure();
        }

        return MemoryOp.Alloc((uint)byteCount);
    }

    [PlugMember]
    public static void* AllocZeroed(nuint elementCount, nuint elementSize)
    {
        void* result;

        if ((elementCount != 0) && (elementSize != 0))
        {
            if (elementCount > uint.MaxValue / elementSize)
            {
                ThrowAllocationFailure();
            }

            nuint totalBytes = elementCount * elementSize;
            result = MemoryOp.Alloc((uint)totalBytes);
            if (result == null)
            {
                ThrowAllocationFailure();
            }

            byte* current = (byte*)result;
            nuint remaining = totalBytes;
            while (remaining != 0)
            {
                int chunk = remaining > int.MaxValue ? int.MaxValue : (int)remaining;
                MemoryOp.MemSet(current, 0, chunk);
                current += chunk;
                remaining -= (nuint)chunk;
            }
        }
        else
        {
            // The C standard does not define what happens when num == 0 or size == 0, we want an "empty" allocation
            result = MemoryOp.Alloc(1);
        }

        if (result == null)
        {
            ThrowAllocationFailure();
        }

        return result;
    }

    [PlugMember]
    public static void Free(void* ptr)
    {
        MemoryOp.Free(ptr);
    }

    [PlugMember]
    public static void* Realloc(void* ptr, nuint byteCount)
    {
        if (byteCount > uint.MaxValue)
        {
            ThrowAllocationFailure();
        }

        void* result = Heap.Realloc((byte*)ptr, (uint)byteCount);

        if (result == null)
        {
            ThrowAllocationFailure();
        }

        return result;
    }
}
