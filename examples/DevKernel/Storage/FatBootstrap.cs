using System;
using System.Collections.Generic;
using Cosmos.Kernel.System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Storage;

namespace DevKernel.Storage;

/// <summary>
/// Boot-time wiring of the FAT driver: register it with the VFS, then try to
/// mount the identified persistent command volume before the legacy FAT probe.
/// </summary>
internal static class FatBootstrap
{
    /// <summary>Name the FAT driver is registered under in the VFS.</summary>
    public const string DriverName = "fat";

    /// <summary>Mount point used by the boot-time auto-mount.</summary>
    private const string AutoMountPoint = "/mnt";
    /// <summary>Stable mount point for the dedicated command disk.</summary>
    public const string CommandMountPoint = "/System";

    // Marker and geometry match tools/Gen3CommandDisk/command_disk.py.
    // Never select a disk merely by enumeration order or auto-format it.
    internal static bool IsCommandVolume(Partition partition)
    {
        if (partition.BlockSize != 512 || partition.StartSector != 2048 ||
            partition.BlockCount != 1048576)
        {
            return false;
        }
        try
        {
            Span<byte> sector = stackalloc byte[512];
            partition.ReadBlock(0, 1, sector);
            return sector.Slice(3, 8).SequenceEqual("GEN3CMD "u8) &&
                sector.Slice(71, 11).SequenceEqual("GEN3COMMAND"u8) &&
                global::System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(sector.Slice(67, 4)) == 0x33444D43 &&
                FatBootSector.TryParse(sector, out FatBootSector? boot) &&
                boot.Type == FatType.Fat32 && boot.TotalSectorCount == partition.BlockCount &&
                boot.BytesPerSector == 512 && boot.SectorsPerCluster == 8 &&
                boot.ReservedSectorCount == 32 && boot.NumberOfFats == 2 &&
                boot.FatSectorCount == 1024 && boot.RootCluster == 2;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Registers FAT and mounts the unique command disk; otherwise preserves the legacy /mnt behavior.</summary>
    public static void RegisterAndAutoMount()
    {
        if (!KernelFeatures.Fat)
        {
            return;
        }

        if (!VfsManager.RegisterFileSystem(DriverName, new FatFileSystemType()))
        {
            Log.WriteString("[DevKernel] FAT driver already registered or invalid\n");
            return;
        }

        Log.WriteString("[DevKernel] FAT driver registered\n");

        IReadOnlyList<Partition> partitions = StorageManager.Partitions;
        if (!KernelFeatures.Storage || partitions.Count == 0)
        {
            return;
        }

        // Adapt Cosmospolitan's identified persistent volume selection.
        // Refuse ambiguous identities rather than mounting the wrong disk.
        Partition? command = null;
        for (int i = 0; i < partitions.Count; i++)
        {
            if (!IsCommandVolume(partitions[i]))
            {
                continue;
            }
            if (command is not null)
            {
                Log.WriteString("[DevKernel] Duplicate command-volume identity; /System not mounted\n");
                return;
            }
            command = partitions[i];
        }
        if (command is not null)
        {
            try
            {
                if (VfsManager.TryMount(DriverName, command, MountFlags.None, CommandMountPoint, out _))
                {
                    Log.WriteString("[DevKernel] Persistent command volume mounted at /System\n");
                }
                else
                {
                    Log.WriteString("[DevKernel] Command volume mount failed\n");
                }
            }
            catch (Exception)
            {
                Log.WriteString("[DevKernel] Command volume unreadable; mount skipped\n");
            }
            return;
        }

        // Mounted by the partition itself rather than its index, so the mount
        // knows its disk: /mnt goes away with a USB stick that is pulled out.
        if (VfsManager.TryMount(DriverName, partitions[0], MountFlags.None, AutoMountPoint, out _))
        {
            Log.WriteString("[DevKernel] FAT mounted on /mnt from partition 0\n");
        }
        else
        {
            Log.WriteString("[DevKernel] FAT mount on partition 0 skipped (not FAT or unreadable)\n");
        }
    }
}
