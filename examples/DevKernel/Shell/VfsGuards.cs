using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.System.FileSystem;

namespace DevKernel.Shell;

/// <summary>
/// Preconditions the file and directory commands share: something must be
/// mounted, and a path's parent directory must exist.
/// </summary>
internal static class VfsGuards
{
    /// <summary>True when at least one filesystem is mounted; otherwise prints the bring-up recipe.</summary>
    public static bool RequireMount()
    {
        if (VfsManager.Mounts.Count > 0)
        {
            return true;
        }

        Terminal.Warning("No filesystem mounted.");
        Terminal.Hint("For the fixed Cosmos disk, configure the blank Users partition:");
        Terminal.Info("  1. lspart                   - find the UNFORMATTED second partition");
        Terminal.Info("  2. format A 2 fat32     - format ONLY that data partition");
        Terminal.Info("  3. users use A 2        - select the persistent Users store");
        Terminal.Info("  4. cd Users:                - use the logical volume; then ls/write/cat");
        Terminal.Info("For other disks, mkmbr/mkgpt, mkpart and mount remain available.");
        return false;
    }

    /// <summary>Opens the parent directory of <paramref name="fullPath"/> and yields its last component.</summary>
    public static bool TryOpenParent(string fullPath, [NotNullWhen(true)] out IVfsDirectoryHandle? parentDir, out string leaf)
    {
        (string parent, string leafName) = VfsPath.Split(fullPath);
        leaf = leafName;
        parentDir = null;

        if (string.IsNullOrEmpty(leaf))
        {
            Terminal.Error("Invalid path.");
            return false;
        }

        if (!VfsManager.TryOpenDirectory(parent, out parentDir))
        {
            Terminal.Error("Parent directory not found: " + parent);
            return false;
        }

        return true;
    }
}
