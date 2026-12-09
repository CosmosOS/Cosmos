using System;
using Cosmos.Kernel.System;
using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>Discover actual format abbreviations, not theoretical formats.</summary>
internal static class FsInfoCommands
{
    public static void Register(CommandShell shell)
    {
        shell.Register("Filesystem", new ShellCommand
        {
            Name = "fsinfo",
            Usage = "fsinfo",
            Description = "List available filesystem format codes and usage",
            Execute = static (context, args) => Show(context),
        });
    }

    private static void Show(ShellContext context)
    {
        Terminal.Header("Available filesystems:");
        if (!KernelFeatures.Fat)
        {
            Terminal.Warning("No FAT filesystem driver enabled in this kernel.");
            return;
        }

        Terminal.Info("  fat    - FAT (automatically select a compatible FAT variant)");
        Terminal.Info("  fat12  - FAT12");
        Terminal.Info("  fat16  - FAT16");
        Terminal.Info("  fat32  - FAT32");
        Console.WriteLine();
        Terminal.Hint("Format a writable data partition: format A 2 fat32");
        if (context.IsAdministrator)
        {
            Terminal.Hint("A 1 is the protected kernel boot partition (not formatable).");
        }
    }
}
