// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Plugs.System.IO;

/// <summary>
/// Tracks the backing memory for a shared file mapping, along with its capacity and reference count.
/// </summary>
internal sealed class SharedFileMapping
{
    public SharedFileMapping(IntPtr backing, nuint capacity, int fd)
    {
        Backing = backing;
        Capacity = capacity;
        Fd = fd;
        RefCount = 0;
    }

    public IntPtr Backing { get; set; }
    public nuint Capacity { get; set; }
    public int Fd { get; }
    public int RefCount { get; set; }
}
