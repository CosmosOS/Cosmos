using System;
using System.Collections.Generic;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Storage;
using DevKernel.Shell;
using DevKernel.Storage;

namespace DevKernel.Commands;

/// <summary>
/// A logical Users volume: the developer's default file storage is independent
/// of the host disk pathname, its device index, and any /mnt convention.
/// The second partition is already partitioned but unformatted at first boot.
/// </summary>
internal static class UsersCommands
{
    private const string Category = "Filesystem";

    public static void Register(CommandShell shell)
    {
        shell.Register(Category, new ShellCommand
        {
            Name = "users",
            Usage = "users [status|use <drive> <part>]",
            Description = "Inspect or activate the default persistent Users data volume",
            MaxArgs = 3,
            Execute = static (context, args) => Execute(context, args),
        });
    }

    private static void Execute(ShellContext context, CommandArgs args)
    {
        if (args.Count == 0 || (args.Count == 1 && args.GetLower(0) == "status"))
        {
            ShowStatus(context);
            return;
        }

        if (args.Count == 3 && args.GetLower(0) == "use"
            && StorageView.TryParseDrive(args[1], out int disk) && StorageView.TryParsePartition(args[2], out int part))
        {
            Activate(context, disk, part);
            return;
        }
        args.PrintUsage();
    }

    private static void ShowStatus(ShellContext context)
    {
        if (FatBootstrap.UsersReady)
        {
            Terminal.Success("Users: available. Relative shell paths use the persistent Users store after 'users use'.");
            return;
        }
        Terminal.Warning("Users: no mounted data volume. Use lspart; format A 2 fat32; users use A 2.");
        if (context.IsAdministrator)
        {
            Terminal.Info("Boot A 1 is protected from partition, format and erase commands.");
        }
    }

    private static void Activate(ShellContext context, int disk, int part)
    {
        if (!StorageView.TryResolvePartition(disk, part, out Partition? partition))
        {
            Terminal.Error("Invalid disk or partition. Use lspart.");
            return;
        }
        IBlockDevice host = partition.Host;
        if (!BootDiskSafety.IsProtectedDisk(host) || BootDiskSafety.IsProtectedPartition(partition))
        {
            Terminal.Error(context.IsAdministrator
                ? "The Users default must be a non-boot partition on the Cosmos fixed disk."
                : "This partition cannot be selected as the Users store.");
            return;
        }
        // Only the second MBR partition in the fixed layout is the default.
        IReadOnlyList<Partition> parts = StorageManager.GetPartitions(host);
        if (parts.Count < 2 || !ReferenceEquals(parts[1], partition))
        {
            Terminal.Error("Users must be the second partition on the fixed boot disk.");
            return;
        }
        if (!FatBootstrap.UsersReady &&
            !VfsManager.TryMount(FatBootstrap.DriverName, partition, MountFlags.None, FatBootstrap.UsersMountPoint, out _))
        {
            Terminal.Error("Users cannot be mounted. Format the second partition first: format A 2 fat32.");
            return;
        }
        context.Cwd = FatBootstrap.UsersMountPoint;
        Terminal.Success("Users selected as the default writable storage. The same volume will be found on subsequent boots.");
    }
}
