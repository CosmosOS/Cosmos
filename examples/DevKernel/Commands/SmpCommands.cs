using System;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Timers;
using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>
/// Physical CPU bring-up and native work diagnostics. The native processors
/// are real execution contexts but are NOT yet managed scheduler targets.
/// </summary>
internal static class SmpCommands
{
    private const uint ProbeWaitMs = 300;

    public static void Register(CommandShell shell)
    {
        shell.Register("SMP", new ShellCommand
        {
            Name = "smpinfo",
            Usage = "smpinfo",
            Description = "Report physical AP startup versus managed scheduler CPU support",
            Execute = static (context, args) => Print(),
        }, new ShellCommand
        {
            Name = "smpprobe",
            Usage = "smpprobe",
            Description = "Dispatch native arithmetic to secondary processors (non-destructive)",
            Execute = static (context, args) => Probe(),
        });
    }

    public static void Print()
    {
        Write("[SMP] Limine CPUs discovered=" + SmpHardwareDiagnostics.DiscoveredCount
            + " native online=" + SmpHardwareDiagnostics.OnlineCount
            + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);

        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        for (uint i = 0; i < count; i++)
        {
            Write("[SMP] record " + i
                + " processor=" + SmpHardwareDiagnostics.ProcessorId(i)
                + " LAPIC=" + SmpHardwareDiagnostics.ApicId(i)
                + " native started=" + SmpHardwareDiagnostics.HasStarted(i)
                + " completed epoch=" + SmpHardwareDiagnostics.CompletedEpoch(i));
        }

        if (SchedulerDiagnostics.CpuCount < SmpHardwareDiagnostics.OnlineCount)
        {
            Write("[SMP] WARNING: native APs online but managed scheduling is still BSP-only.");
        }
    }

    public static void Probe()
    {
        uint discovered = SmpHardwareDiagnostics.DiscoveredCount;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        if (discovered < 2 || online < 2)
        {
            Write("[SMP] FAIL: no secondary CPUs executing native code.");
            return;
        }

        ulong epoch = SmpHardwareDiagnostics.BeginProbe();
        TimerManager.Wait(ProbeWaitMs);
        int completed = 0;
        for (uint i = 0; i < discovered; i++)
        {
            ulong done = SmpHardwareDiagnostics.CompletedEpoch(i);
            if (done >= epoch)
            {
                completed++;
                Write("[SMP] AP record " + i + " completed epoch " + done
                    + " digest=0x" + SmpHardwareDiagnostics.Digest(i).ToString("X16"));
            }
        }

        int expected = (int)online - 1;
        Write("[SMP] " + (completed >= expected ? "PASS" : "FAIL")
            + " native AP execution: completed=" + completed + " expected=" + expected);
        Write("[SMP] Managed SMP remains separate: scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    private static void Write(string value)
    {
        Console.WriteLine(value);
        Cosmos.Kernel.System.Diagnostics.Log.WriteString(value + "\n");
    }
}
