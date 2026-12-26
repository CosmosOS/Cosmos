// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Collections.Generic;
using System.IO;
using Cosmos.Kernel.System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Sessions;
using DevKernel.Storage;

namespace DevKernel.Shell;

/// <summary>
/// Cosmospolitan-style external fallback, adapted to Gen3's mounted FAT command
/// disk and automatic Ring 3 initialization. Discovery is not admission.
/// </summary>
internal static class DiskCommandLoader
{
    private const int MaxHelpEntries = 128;

    private static bool TryGetSearchPaths(out string[] directories)
    {
        directories = [];
        if (!KernelFeatures.Fat || !KernelFeatures.Storage ||
            !VfsManager.TryGetMount(FatBootstrap.CommandMountPoint, out VfsMount? mount) ||
            mount.Partition is not { } partition || !FatBootstrap.IsCommandVolume(partition))
        {
            return false;
        }

        // Do not search a different filesystem mounted over a command-volume subdirectory.
        foreach (VfsMount other in VfsManager.Mounts)
        {
            if (other.MountPoint.StartsWith(FatBootstrap.CommandMountPoint + "/", StringComparison.OrdinalIgnoreCase))
            {
                Terminal.Warning("External command search disabled: nested /System mount.");
                return false;
            }
        }

        if (!VfsManager.TryOpenFile(CommandSearchPolicy.ConfigPath, out IVfsFileHandle? file))
        {
            Terminal.Warning("External command search disabled: PATH.CFG unavailable.");
            return false;
        }

        byte[] bytes;
        using (file)
        {
            if (!file.TryStat(out VfsStat stat) || !stat.IsRegularFile ||
                stat.Size == 0 || stat.Size > CommandSearchPolicy.MaxConfigBytes)
            {
                Terminal.Warning("External command search disabled: invalid PATH.CFG size or type.");
                return false;
            }

            bytes = new byte[(int)stat.Size];
            int offset = 0;
            while (offset < bytes.Length)
            {
                long count = file.Read(bytes.AsSpan(offset));
                if (count <= 0 || count > bytes.Length - offset)
                {
                    Terminal.Warning("External command search disabled: incomplete PATH.CFG.");
                    return false;
                }
                offset += (int)count;
            }

            Span<byte> extra = stackalloc byte[1];
            if (file.Read(extra) != 0 || !file.TryStat(out VfsStat after) ||
                after.Size != stat.Size || after.InodeNumber != stat.InodeNumber)
            {
                Terminal.Warning("External command search disabled: PATH.CFG changed or read failed.");
                return false;
            }
        }

        if (!CommandSearchPolicy.TryParse(bytes, out directories))
        {
            Terminal.Warning("External command search disabled: invalid PATH.CFG.");
            return false;
        }

        return true;
    }

    internal static bool TryExecute(string token, string[] arguments)
    {
        if (!CommandSearchPolicy.TryGetFileName(token, out string name))
        {
            return false;
        }

        try
        {
            if (!TryGetSearchPaths(out string[] directories))
            {
                return false;
            }

            foreach (string directory in directories)
            {
                string path = directory + "/" + name;
                if (!VfsManager.TryStat(path, out VfsStat stat))
                {
                    continue;
                }

                // First match wins, even when invalid. Never run a different file
                // merely because the preferred executable fails admission.
                if (!stat.IsRegularFile)
                {
                    Terminal.Error("External command is not a regular file: " + path);
                    return true;
                }

                if (SessionManager.Current is not { IsRemote: false })
                {
                    Terminal.Error("External command execution is local-console only.");
                    return true;
                }

                // No user setup, file approval or name-based registration is required.
                // The native execution profile is checked against the actual snapshot.
                ExternalCommandResult result = ProcessAddressSpaceDiagnostics.ExecuteX64ExternalCommand(path, arguments);
                switch (result.Termination)
                {
                    case ExternalCommandTermination.Exited:
                        if (result.Output.Length != 0)
                        {
                            Terminal.Info(result.Output);
                        }
                        if (result.ExitCode != 0 || result.Output.Length == 0)
                        {
                            Terminal.Info("Process exited with code " + result.ExitCode + ".");
                        }
                        break;
                    case ExternalCommandTermination.Faulted:
                        string reason = result.FaultVector switch
                        {
                            6 => "invalid opcode (#UD)",
                            13 => "general protection (#GP)",
                            14 => "page fault (#PF)",
                            _ => "unknown exception"
                        };
                        Terminal.Warning("Process terminated: " + reason + " (vector " + result.FaultVector + ").");
                        Terminal.Info("PASS vmfault: boot state restored and frames reclaimed.");
                        break;
                    case ExternalCommandTermination.Cancelled:
                        Terminal.Warning("^C: foreground command cancelled.");
                        Terminal.Info(result.Diagnostic);
                        break;
                    case ExternalCommandTermination.InstructionBudgetExhausted:
                        Terminal.Warning("Process terminated: instruction budget exhausted after " + result.InstructionSteps + " steps.");
                        Terminal.Info(result.Diagnostic);
                        break;
                    default:
                        Terminal.Error(token + ": " + result.Diagnostic);
                        break;
                }
                return true;
            }

            return false;
        }
        catch (IOException ex)
        {
            Terminal.Error("External command I/O failed: " + ex.Message);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            Terminal.Error("External command access denied.");
            return true;
        }
        catch (ObjectDisposedException)
        {
            Terminal.Error("External command volume was detached.");
            return true;
        }
    }

    internal static void PrintAvailable()
    {
        try
        {
            if (!TryGetSearchPaths(out string[] directories))
            {
                return;
            }

            Terminal.Header("Disk ELF commands (compatibility checked at launch):");
            int shown = 0;
            foreach (string directory in directories)
            {
                if (!VfsManager.TryOpenDirectory(directory, out IVfsDirectoryHandle? handle))
                {
                    continue;
                }

                using (handle)
                {
                    if (!handle.TryReadDir(out IReadOnlyList<IVfsInode> entries))
                    {
                        continue;
                    }

                    foreach (IVfsInode entry in entries)
                    {
                        string name = entry.Name;
                        if (!name.EndsWith(".elf", StringComparison.OrdinalIgnoreCase) ||
                            !CommandSearchPolicy.TryGetFileName(name, out _) ||
                            !entry.InodeOperations.GetAttr(entry, out VfsStat stat) ||
                            !stat.IsRegularFile)
                        {
                            continue;
                        }

                        Terminal.Info("  " + directory + "/" + name);
                        if (++shown == MaxHelpEntries)
                        {
                            Terminal.Info("  (listing limited to 128 entries)");
                            return;
                        }
                    }
                }
            }

            if (shown == 0)
            {
                Terminal.Info("  (no ELF files in configured command directories)");
            }
        }
        catch (IOException ex)
        {
            Terminal.Warning("External command listing unavailable: " + ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            Terminal.Warning("External command listing access denied.");
        }
        catch (ObjectDisposedException)
        {
            Terminal.Warning("External command volume was detached.");
        }
    }
}
