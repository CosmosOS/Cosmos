// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Plugs.System.IO;

/// <summary>
/// Tracks the backing memory for a shared file mapping, along with its capacity and reference count.
/// </summary>
internal sealed class SharedFileMapping
{
    public SharedFileMapping(UInt128 id, IntPtr backing, nuint capacity)
    {
        Id = id;
        Backing = backing;
        Capacity = capacity;
        RefCount = 0;
    }

    public UInt128 Id { get; }
    public IntPtr Backing { get; }
    public nuint Capacity { get; }
    public int RefCount { get; set; }
}
