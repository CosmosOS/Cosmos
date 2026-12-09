using System;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.Storage;

namespace DevKernel.Storage;

/// <summary>
/// DevKernel's provisioned boot disk is a fixed MBR disk with the protected
/// FAT32 boot partition at LBA 2048, exactly 512 MiB long. The guest may
/// create, delete or format other partitions, but shell commands never permit
/// overwriting the boot partition or replacing its disk partition table.
/// Safety is based on on-disk identity, NOT a changeable disk index.
/// </summary>
internal static class BootDiskSafety
{
    private const uint SectorBytes = 512;
    private const uint BootLba = 2048;
    private const uint BootBlocks = 1_048_576;
    private const byte Fat32LbaId = 0x0C;
    private const int FirstMbrEntry = 446;

    public static bool IsProtectedDisk(IBlockDevice device)
    {
        if (device.BlockSize != SectorBytes || device.BlockCount < BootLba + BootBlocks)
        {
            return false;
        }

        try
        {
            Span<byte> mbr = stackalloc byte[512];
            device.ReadBlock(0, 1, mbr);
            // This geometry remains recognisable even if the FAT boot sector
            // has been damaged, so shell repair tools cannot erase the MBR.
            return mbr[510] == 0x55 && mbr[511] == 0xAA
                && mbr[FirstMbrEntry] == 0x80
                && mbr[FirstMbrEntry + 4] == Fat32LbaId
                && Read32(mbr, FirstMbrEntry + 8) == BootLba
                && Read32(mbr, FirstMbrEntry + 12) == BootBlocks;
        }
        catch (Exception)
        {
            // An unreadable disk is never authorised for destructive action.
            return true;
        }
    }

    public static bool IsProtectedPartition(Partition partition)
    {
        return IsProtectedDisk(partition.Host)
            && partition.StartSector == BootLba
            && partition.BlockCount == BootBlocks;
    }

    private static uint Read32(ReadOnlySpan<byte> data, int index)
    {
        return (uint)data[index] | ((uint)data[index + 1] << 8)
            | ((uint)data[index + 2] << 16) | ((uint)data[index + 3] << 24);
    }
}
