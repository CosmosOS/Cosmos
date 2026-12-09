using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Timers;
using DevKernel.Diagnostics;
using DevKernel.Shell;
using Sys = Cosmos.Kernel.System;

namespace DevKernel.Commands;

/// <summary>
/// Shell basics: help, screen, system identity, and the power transitions.
/// </summary>
internal static class SystemCommands
{
    /// <summary>Help section these commands are listed under.</summary>
    private const string Category = "System";

    /// <summary>Milliseconds in one second; delay of each countdown step of the timer test.</summary>
    private const uint OneSecondMs = 1000;

    /// <summary>Number of seconds counted down by the timer test.</summary>
    private const int CountdownStartSeconds = 10;

    public static void Register(CommandShell shell)
    {
        shell.Register(
            Category,
            new ShellCommand
            {
                Name = "help",
                Usage = "help",
                Description = "Show this help message",
                Execute = static (context, args) => context.Shell.PrintHelp(),
            },
            new ShellCommand
            {
                Name = "clear",
                Aliases = ["cls"],
                Usage = "clear",
                Description = "Clear the screen",
                Execute = static (context, args) => Console.Clear(),
            },
            new ShellCommand
            {
                Name = "echo",
                Usage = "echo <text>",
                Description = "Echo back text",
                MaxArgs = ShellCommand.UnlimitedArgs,
                Execute = static (context, args) =>
                {
                    if (args.Count > 0)
                    {
                        Console.WriteLine(args.RawTail);
                    }
                },
            },
            new ShellCommand
            {
                Name = "info",
                Aliases = ["sysinfo"],
                Usage = "info",
                Description = "Show system information",
                Execute = static (context, args) => PrintSystemInfo(),
            },
            new ShellCommand
            {
                Name = "bootime",
                Usage = "bootime [details]",
                Description = "Kernel-to-shell startup time (or stage breakdown)",
                MaxArgs = 1,
                Execute = static (context, args) => ShowBootTime(args),
            },
            new ShellCommand
            {
                Name = "timer",
                Usage = "timer",
                Description = "Test 10 second countdown timer",
                Execute = static (context, args) => RunTimerTest(),
            },
            new ShellCommand
            {
                Name = "halt",
                Usage = "halt",
                Description = "Halt the CPU (does not power off)",
                Execute = static (context, args) =>
                {
                    Terminal.Warning("Halting CPU...");
                    Sys.Power.Halt();
                },
            },
            new ShellCommand
            {
                Name = "reboot",
                Usage = "reboot",
                Description = "Restart the machine",
                Execute = static (context, args) =>
                {
                    Terminal.Warning("Rebooting...");
                    Sys.Power.Reboot();
                },
            },
            new ShellCommand
            {
                Name = "shutdown",
                Usage = "shutdown",
                Description = "Power off the machine",
                Execute = static (context, args) =>
                {
                    Terminal.Warning("Shutting down...");
                    Sys.Power.Shutdown();
                },
            });
    }

    private static void PrintSystemInfo()
    {
        Terminal.Header("System Information:");

        Terminal.InfoLine("OS", $"CosmosOS v{Sys.Kernel.VersionString} (gen3)");
        Terminal.InfoLine("Runtime", "NativeAOT");
#if ARCH_X64
        Terminal.InfoLine("Architecture", "x86-64");
#elif ARCH_ARM64
        Terminal.InfoLine("Architecture", "ARM64");
#endif
        // Terminal writes through System.Console, which is backed by this same
        // console, so reaching this line means it is initialized. The test is
        // what tells the compiler Default is non-null.
        if (KernelConsole.IsInitialized)
        {
            Terminal.InfoLine("Console", KernelConsole.Default.Cols + "x" + KernelConsole.Default.Rows + " chars");

            Mode mode = KernelConsole.Default.Canvas.Mode;
            Terminal.InfoLine(
                "Framebuffer",
                mode.Width + "x" + mode.Height + "x" + (int)mode.ColorDepth + " (" + KernelConsole.Default.Canvas.Name + ")");
        }
    }

    private static void ShowBootTime(CommandArgs args)
    {
        if (args.Count != 0 && !string.Equals(args[0], "details", StringComparison.OrdinalIgnoreCase))
        {
            Terminal.Error("Usage: bootime [details]");
            return;
        }

        if (!BootTiming.IsComplete)
        {
            Terminal.Warning("Boot timing has not finished (the primary shell is not ready yet).");
            return;
        }

        // Disk history is consulted only when a user runs this command.
        BootTimeHistory.TryLoadPrevious();

        Terminal.Header("Managed Kernel Boot Timing:");
        Terminal.InfoLine("Kernel to shell", BootTiming.TotalMilliseconds.ToString("F3") + " ms", 18);
        if (BootTimeHistory.HasPrevious)
        {
            double previousMs = BootTimeHistory.PreviousMilliseconds;
            Terminal.InfoLine("Previous boot", previousMs.ToString("F3") + " ms", 18);
            Terminal.InfoLine("Difference", (BootTiming.TotalMilliseconds - previousMs).ToString("+0.000;-0.000;0.000") + " ms", 18);
        }
        else
        {
            Terminal.InfoLine("Previous boot", "Unavailable (no earlier saved result on Users)", 18);
        }

        if (args.Count == 0)
        {
            Terminal.Hint("Run 'bootime details' for each stage and its duration.");
            return;
        }

        Console.WriteLine();
        Terminal.Header("Stage                              Delta (ms)   Total (ms)");
        for (int i = 0; i < BootTiming.StageCount; i++)
        {
            Console.Write(BootTiming.StageName(i).PadRight(35));
            Console.Write(BootTiming.StageDurationMilliseconds(i).ToString("F3").PadLeft(10));
            Console.Write("   ");
            Console.WriteLine(BootTiming.ElapsedMilliseconds(i).ToString("F3").PadLeft(10));
        }
    }

    private static void RunTimerTest()
    {
        Terminal.Info($"Starting {CountdownStartSeconds} second countdown...");
        for (int i = CountdownStartSeconds; i > 0; i--)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.Write(i.ToString());
            Console.ResetColor();
            Console.WriteLine("...");
            TimerManager.Wait(OneSecondMs);
        }

        Terminal.Success("Timer test complete!");
        Console.WriteLine();
    }
}
