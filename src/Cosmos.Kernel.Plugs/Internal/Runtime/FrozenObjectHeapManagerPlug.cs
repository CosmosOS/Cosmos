using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Memory.Heap;
using Cosmos.Kernel.Core.Runtime;

namespace Cosmos.Kernel.Plugs.Internal.Runtime;

[Plug(TargetName = "Internal.Runtime.FrozenObjectHeapManager")]
internal unsafe partial class FrozenObjectHeapManagerPlug
{
    /// <summary>
    /// Reserves a Heap block of the specified size.
    /// </summary>
    [PlugMember]
    private static void* ClrVirtualReserve(nuint size)
    {
        // The underlying heap uses a 32-bit size. Never truncate a request
        // for more than 4 GiB into a smaller, unsafe reservation.
        if (size == 0 || size > uint.MaxValue)
        {
            return null;
        }

        return Heap.Alloc((uint)size);
    }

    /// <summary>
    /// Commits a Heap block of the specified size.
    /// </summary>
    [PlugMember]
    private static void* ClrVirtualCommit(void* pBase, nuint size)
    {
        // Cosmos's heap returns committed storage at reserve time. A zero
        // length or absent reservation cannot be committed successfully.
        if (pBase == null || size == 0 || size > uint.MaxValue)
        {
            return null;
        }

        return pBase;
    }

    /// <summary>
    /// Frees a previously reserved Heap block.
    /// </summary>
    /// <param name="pBase"></param>
    /// <param name="size"></param>
    [PlugMember]
    private static void ClrVirtualFree(void* pBase, nuint size)
    {
        Heap.Free(pBase);
    }
}
