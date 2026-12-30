// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Drivers.Pci.Network.Rtl8168;

/// <summary>
/// One descriptor of either ring, 16 bytes, as the chip reads and writes it.
/// Reached through <c>MemoryMarshal.Cast</c> over the ring's DMA memory; the
/// fields are the hardware layout, so they stay public fields.
/// <see cref="Status"/> is read and written whole, never byte by byte: it
/// carries the owner beside the length, and the chip may write it between
/// two partial reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Rtl8168Descriptor
{
    /// <summary>The owner, the ring's end, the frame's bounds and its length.</summary>
    public uint Status;

    /// <summary>The VLAN tag and the checksum requests; 0 asks for neither.</summary>
    public uint Offload;

    /// <summary>The buffer's physical address.</summary>
    public ulong BufferAddress;
}
