using System;
using System.Collections.Generic;
using Cosmos.Kernel.System.Diagnostics;
using DevKernel.Diagnostics;
using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>
/// Page-allocator statistics and garbage collector controls.
/// </summary>
internal static class MemoryCommands
{
    /// <summary>Help section these commands are listed under.</summary>
    private const string Category = "Memory";

    /// <summary>Memory usage percentage below which usage is shown in green.</summary>
    private const ulong UsageWarnPercent = 50;

    /// <summary>Memory usage percentage below which usage is shown in yellow (red at or above).</summary>
    private const ulong UsageCriticalPercent = 80;

    /// <summary>Column width (chars) used to left-pad GC configuration variable names in the gcvar listing.</summary>
    private const int GcVarNameColumnWidth = 15;

    public static void Register(CommandShell shell)
    {
        shell.Register(
            Category,
            new ShellCommand
            {
                Name = "meminfo",
                Usage = "meminfo",
                Description = "Show memory allocator state",
                Execute = static (context, args) => ShowMemoryInfo(),
            },
            new ShellCommand
            {
                Name = "vmroot",
                Usage = "vmroot",
                Description = "Test private x64 CR3 round trip and retirement self-IPI",
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.RunX64RootProbe()),
            },
            new ShellCommand
            {
                Name = "vmelf",
                Usage = "vmelf",
                Description = "Load an ELF and verify its entry and initial stack through private CR3",
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.RunX64ElfProbe()),
            },
            new ShellCommand
            {
                Name = "vmring3setup",
                Usage = "vmring3setup",
                Description = "Install permanent BSP user segments and a kernel-entry TSS",
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.SetupX64UserEntry()),
            },
            new ShellCommand
            {
                Name = "vmring3check",
                Usage = "vmring3check",
                Description = "Inspect live x64 descriptors and prepare the ELF user entry frame",
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.RunX64UserEntryCheck()),
            },
            new ShellCommand
            {
                Name = "vmring3",
                Usage = "vmring3",
                Description = "Execute fixed ELF at CPL3 and verify kernel return (requires vmring3setup)",
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.RunX64UserElfProbe()),
            },
            new ShellCommand
            {
                Name = "vmsyscall",
                Usage = "vmsyscall",
                Description = "Run ELF SYSCALL read, write, unknown syscall and exit probe",
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.RunX64SyscallProbe()),
            },
            new ShellCommand
            {
                Name = "vmelfinstall",
                Usage = "vmelfinstall <path>",
                Description = "Write a new approved diagnostic ELF to a mounted filesystem",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.InstallX64SyscallProbeFile(context.ResolveNormalized(args[0]))),
            },
            new ShellCommand
            {
                Name = "vmelfload",
                Usage = "vmelfload <path>",
                Description = "Prepare and retire a static x64 ELF from disk without executing it",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.PrepareX64ElfFile(context.ResolveNormalized(args[0]))),
            },
            new ShellCommand
            {
                Name = "vmsyscallfile",
                Usage = "vmsyscallfile <path>",
                Description = "Run the approved disk-backed syscall diagnostic (requires vmring3setup)",
                MinArgs = 1,
                MaxArgs = 1,
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.RunX64SyscallFileProbe(context.ResolveNormalized(args[0]))),
            },
            new ShellCommand
            {
                Name = "vmuaccess",
                Usage = "vmuaccess",
                Description = "Verify bounded user memory copies on an inactive ELF",
                Execute = static (context, args) => Terminal.Info(ProcessAddressSpaceDiagnostics.RunX64UserCopyProbe()),
            },
            new ShellCommand
            {
                Name = "free",
                Usage = "free",
                Description = "Force a heap collection and report freed objects",
                Execute = static (context, args) => Terminal.Info(MemoryDiagnostics.Collect() + " objects collected."),
            },
            new ShellCommand
            {
                Name = "gcstat",
                Usage = "gcstat",
                Description = "Give live information on the GC",
                Execute = static (context, args) => GcStat.Run(),
            },
            new ShellCommand
            {
                Name = "gcvar",
                Usage = "gcvar",
                Description = "List the GC configuration variables",
                Execute = static (context, args) =>
                {
                    foreach (KeyValuePair<string, object> variable in GC.GetConfigurationVariables())
                    {
                        Terminal.Info(variable.Key.PadLeft(GcVarNameColumnWidth) + ":" + variable.Value.ToString());
                    }
                },
            });
    }

    private static void ShowMemoryInfo()
    {
        Terminal.Header("Memory Information:");

        ulong totalPages = MemoryDiagnostics.TotalPages;
        ulong freePages = MemoryDiagnostics.FreePages;
        ulong usedPages = totalPages - freePages;
        ulong pageSize = MemoryDiagnostics.PageSizeBytes;

        Terminal.InfoLine("Page Size", Units.ToKiB(pageSize).ToString() + " KB");
        Terminal.InfoLine("Total Pages", totalPages.ToString());
        Terminal.InfoLine("Used Pages", usedPages.ToString());
        Terminal.InfoLine("Free Pages", freePages.ToString());

        Console.WriteLine();

        Terminal.InfoLine("Total Memory", Units.ToMiB(totalPages * pageSize).ToString() + " MB");
        Terminal.InfoLine("Used Memory", Units.ToMiB(usedPages * pageSize).ToString() + " MB");
        Terminal.InfoLine("Free Memory", Units.ToMiB(freePages * pageSize).ToString() + " MB");

        ulong usagePercent = totalPages > 0 ? (usedPages * Units.PercentScale) / totalPages : 0;

        Console.WriteLine();
        Terminal.StatusLine("Usage", usagePercent.ToString() + "%", UsageColor(usagePercent));
    }

    private static ConsoleColor UsageColor(ulong usagePercent)
    {
        if (usagePercent < UsageWarnPercent)
        {
            return ConsoleColor.Green;
        }

        if (usagePercent < UsageCriticalPercent)
        {
            return ConsoleColor.Yellow;
        }

        return ConsoleColor.Red;
    }
}
