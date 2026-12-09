using System.Collections.Generic;
using Cosmos.Kernel.System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Storage;
using Cosmos.Kernel.HAL.Devices.Storage;

namespace DevKernel.Storage;

/// <summary>
/// The FAT driver is optional. For the DevKernel disk profile the FAT32 boot
/// partition is never mounted; the second partition becomes the logical Users
/// store only after it is formatted. Applications need no disk number or /mnt.
/// </summary>
internal static class FatBootstrap
{
    public const string DriverName = "fat";
    public const string UsersMountPoint = "/Users";

    public static bool UsersReady => VfsManager.TryGetMount(UsersMountPoint, out _);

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
        if (!KernelFeatures.Storage)
        {
            return;
        }
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        for (int diskIndex = 0; diskIndex < devices.Count; diskIndex++)
        {
            IBlockDevice device = devices[diskIndex];
            if (!BootDiskSafety.IsProtectedDisk(device))
            {
                continue;
            }
            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(device);
            // Only the second partition is the default Users data store.
            if (partitions.Count >= 2)
            {
                Partition userPartition = partitions[1];
                if (!BootDiskSafety.IsProtectedPartition(userPartition)
                    && VfsManager.TryMount(DriverName, userPartition, MountFlags.None, UsersMountPoint, out _))
                {
                    Log.WriteString("[DevKernel] Users data storage mounted\n");
                    return;
                }
            }
        }
        Log.WriteString("[DevKernel] Users volume not formatted or unavailable\n");
    }
}
