using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Boot.Limine;

/// <summary>
/// Limine SMP request for x86-64. The response includes boot CPU and APs.
/// The bootstrap keeps APs in native code until managed runtime and GC are
/// explicitly made safe for simultaneous execution on multiple processors.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly unsafe struct LimineSmpRequest()
{
    public readonly LimineID ID = new(0x95a67b819a1b857e, 0xa0b61b723b6a73e0);
    public readonly ulong Revision = 0;
    public readonly LimineSmpResponse* Response;
    public readonly ulong Flags = 0;
}

[StructLayout(LayoutKind.Sequential)]
public readonly unsafe struct LimineSmpResponse
{
    public readonly ulong Revision;
    public readonly uint Flags;
    public readonly uint BspLapicId;
    public readonly ulong CpuCount;
    public readonly LimineSmpCpu** Cpus;
}

/// <summary>
/// Layout of Limine's x86-64 SMP CPU record. The goto address and extra
/// argument are written by the native bootstrap using volatile stores.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct LimineSmpCpu
{
    public uint ProcessorId;
    public uint LapicId;
    public ulong Reserved;
    public delegate* unmanaged<LimineSmpCpu*, void> GotoAddress;
    public ulong ExtraArgument;
}
