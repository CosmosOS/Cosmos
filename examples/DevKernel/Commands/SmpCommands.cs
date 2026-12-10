using System;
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
            Name = "smpstress",
            Usage = "smpstress",
            Description = "Run four rounds of CPU-targeted native arithmetic with digest validation",
            Execute = static (context, args) => Stress(),
        }, new ShellCommand
        {
            Name = "smpmailbox",
            Usage = "smpmailbox",
            Description = "Dispatch independent AP jobs and verify busy-mailbox rejection",
            Execute = static (context, args) => Mailboxes(),
        }, new ShellCommand
        {
            Name = "smpatomic",
            Usage = "smpatomic",
            Description = "Verify atomic shared memory increments from all native application processors",
            Execute = static (context, args) => AtomicTest(),
        }, new ShellCommand
        {
            Name = "smpirq",
            Usage = "smpirq",
            Description = "Read AP-local interrupt capability, IDTR and IF snapshots (no IPIs sent)",
            Execute = static (context, args) => InterruptInfo(),
        }, new ShellCommand
        {
            Name = "smpsoftirq",
            Usage = "smpsoftirq",
            Description = "Verify AP-local software interrupt handlers without enabling external IRQs",
            Execute = static (context, args) => SoftwareInterruptTest(),
        }, new ShellCommand
        {
            Name = "smpipi",
            Usage = "smpipi",
            Description = "Opt-in xAPIC/x2APIC hardware IPI delivery to each native AP (experimental)",
            Execute = static (context, args) => InterruptDelivery(),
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
                + " CPU-reported LAPIC=" + SmpHardwareDiagnostics.ObservedApicId(i)
                + " completed epoch=" + SmpHardwareDiagnostics.CompletedEpoch(i));
        }

        if (SchedulerDiagnostics.CpuCount < SmpHardwareDiagnostics.OnlineCount)
        {
            Write("[SMP] WARNING: native APs online but managed scheduling is still BSP-only.");
        }
    }

    /// <summary>
    /// Read-only interrupt bring-up audit; successful snapshots are not proof
    /// that secondary CPUs can receive an interrupt.
    /// </summary>
    public static bool InterruptInfo()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL irq capabilities: not all discovered CPUs are online.");
            return false;
        }

        bool success = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            bool snapshot = SmpHardwareDiagnostics.HasInterruptSnapshot(cpu);
            bool apic = SmpHardwareDiagnostics.SupportsLocalApic(cpu);
            bool identity = SmpHardwareDiagnostics.ObservedApicId(cpu) == SmpHardwareDiagnostics.ApicId(cpu);
            bool ok = snapshot && apic && identity;
            if (!ok)
            {
                success = false;
            }
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " irq-discovery CPU=" + cpu
                + " APIC=" + apic + " x2APIC=" + SmpHardwareDiagnostics.SupportsX2Apic(cpu)
                + " IDTR.base=0x" + SmpHardwareDiagnostics.InterruptTableBase(cpu).ToString("X16")
                + " IDTR.limit=" + SmpHardwareDiagnostics.InterruptTableLimit(cpu)
                + " IF=" + SmpHardwareDiagnostics.InterruptFlagAtStartup(cpu)
                + " CPU identity=" + identity);
        }
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " interrupt prerequisites. AP-local IDT, IPI delivery and managed scheduling NOT yet enabled.");
        return success;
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
        if (epoch == 0)
        {
            Write("[SMP] FAIL: native mailboxes busy or no APs available.");
            return;
        }
        TimerManager.Wait(ProbeWaitMs);
        int completed = 0;
        for (uint i = 0; i < discovered; i++)
        {
            ulong done = SmpHardwareDiagnostics.CompletedEpoch(i);
            if (i == SmpHardwareDiagnostics.BootstrapCpuIndex || !SmpHardwareDiagnostics.HasStarted(i))
            {
                continue;
            }
            if (done == epoch)
            {
                ulong actual = SmpHardwareDiagnostics.Digest(i);
                ulong expectedDigest = SmpHardwareDiagnostics.ExpectedDigest(i, epoch);
                if (actual == expectedDigest
                    && SmpHardwareDiagnostics.ApicId(i) == SmpHardwareDiagnostics.ObservedApicId(i))
                {
                    completed++;
                }
                Write("[SMP] AP record " + i + " completed epoch " + done
                    + " digest=0x" + actual.ToString("X16")
                    + " expected=0x" + expectedDigest.ToString("X16")
                    + " CPU identity=" + SmpHardwareDiagnostics.ObservedApicId(i)
                    + (actual == expectedDigest
                        && SmpHardwareDiagnostics.ApicId(i) == SmpHardwareDiagnostics.ObservedApicId(i)
                        ? " PASS" : " FAIL"));
            }
        }

        int expected = (int)online - 1;
        Write("[SMP] " + (completed >= expected ? "PASS" : "FAIL")
            + " native AP execution: completed=" + completed + " expected=" + expected);
        Write("[SMP] Managed SMP remains separate: scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>Exercise one outstanding request per AP with no silent overwrite.</summary>
    private static void Mailboxes()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL: not all processors are online.");
            return;
        }
        // Queue each CPU independently without waiting after each submission.
        ulong[] epochs = new ulong[(int)count];
        ulong[] jobsBefore = new ulong[(int)count];
        int queued = 0;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            jobsBefore[(int)cpu] = SmpHardwareDiagnostics.CompletedJobs(cpu);
            epochs[(int)cpu] = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
            if (epochs[(int)cpu] != 0)
            {
                queued++;
            }
        }
        TimerManager.Wait(ProbeWaitMs);
        int passed = 0;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong epoch = epochs[(int)cpu];
            bool ok = epoch != 0
                && SmpHardwareDiagnostics.PendingEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.CompletedJobs(cpu) == jobsBefore[(int)cpu] + 1
                && SmpHardwareDiagnostics.Digest(cpu) == SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch)
                && SmpHardwareDiagnostics.ObservedApicId(cpu) == SmpHardwareDiagnostics.ApicId(cpu);
            if (ok)
            {
                passed++;
            }
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " mailbox CPU=" + cpu
                + " epoch=" + epoch + " hardware-APIC=" + SmpHardwareDiagnostics.ObservedApicId(cpu));
        }
        Write("[SMP] MAILBOX SUMMARY queued=" + queued + " passed=" + passed
            + " expected=" + (count - 1) + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>Checks deterministic output and affinity on each AP, repeatedly.</summary>
    private static void Stress()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL: Not all native CPUs are online.");
            return;
        }

        int passed = 0;
        int failed = 0;
        for (int round = 0; round < 4; round++)
        {
            for (uint cpu = 0; cpu < count; cpu++)
            {
                if (cpu == bsp)
                {
                    continue;
                }
                ulong before = SmpHardwareDiagnostics.CompletedJobs(cpu);
                ulong epoch = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
                if (epoch == 0)
                {
                    failed++;
                    Write("[SMP] FAIL: CPU " + cpu + " refused targeted dispatch.");
                    continue;
                }
                TimerManager.Wait(ProbeWaitMs);
                ulong actual = SmpHardwareDiagnostics.Digest(cpu);
                bool ok = SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                    && SmpHardwareDiagnostics.CompletedJobs(cpu) == before + 1
                    && actual == SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch);
                for (uint other = 0; other < count; other++)
                {
                    if (other != cpu && other != bsp
                        && SmpHardwareDiagnostics.CompletedEpoch(other) == epoch)
                    {
                        ok = false;
                    }
                }
                if (ok)
                {
                    passed++;
                }
                else
                {
                    failed++;
                }
                Write("[SMP] " + (ok ? "PASS" : "FAIL") + " round=" + (round + 1)
                    + " CPU=" + cpu + " epoch=" + epoch + " completed-jobs="
                    + SmpHardwareDiagnostics.CompletedJobs(cpu));
            }
        }
        Write("[SMP] STRESS SUMMARY passed=" + passed + " failed=" + failed
            + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>
    /// Verifies a single atomic counter under concurrent native AP writes.
    /// All writes are performed on APs; BSP only checks the final answer.
    /// </summary>
    public static bool AtomicTest()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL atomic: all discovered APs must be online.");
            return false;
        }
        ulong epoch = SmpHardwareDiagnostics.BeginAtomicProbe();
        if (epoch == 0)
        {
            Write("[SMP] FAIL atomic: native AP mailboxes are busy.");
            return false;
        }
        TimerManager.Wait(ProbeWaitMs);
        uint workers = 0;
        bool success = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            workers++;
            bool ok = SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && SmpHardwareDiagnostics.AtomicContribution(cpu) == SmpHardwareDiagnostics.AtomicIterations
                && SmpHardwareDiagnostics.ApicId(cpu) == SmpHardwareDiagnostics.ObservedApicId(cpu);
            if (!ok)
            {
                success = false;
            }
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " atomic CPU=" + cpu
                + " contribution=" + SmpHardwareDiagnostics.AtomicContribution(cpu)
                + " completed epoch=" + SmpHardwareDiagnostics.CompletedEpoch(cpu));
        }
        ulong expected = (ulong)workers * SmpHardwareDiagnostics.AtomicIterations;
        ulong actual = SmpHardwareDiagnostics.AtomicTotal;
        success = success && actual == expected;
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " atomic shared memory: observed=" + actual + " expected=" + expected
            + " managed scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
        return success;
    }


    /// <summary>
    /// Verify software interrupt dispatch and IRETQ on every native AP.
    /// Unlike smpipi, this never changes APIC mode or enables external IRQs.
    /// </summary>
    public static bool SoftwareInterruptTest()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL software IRQ: APs not all online.");
            return false;
        }
        SmpHardwareDiagnostics.EnableSoftwareInterruptTest();
        TimerManager.Wait(ProbeWaitMs);
        bool success = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            if (!SmpHardwareDiagnostics.IsSoftwareInterruptReady(cpu))
            {
                Write("[SMP] FAIL software IRQ: CPU=" + cpu + " did not install its IDT.");
                success = false;
                continue;
            }
            ulong previous = SmpHardwareDiagnostics.SoftwareInterruptCount;
            ulong epoch = SmpHardwareDiagnostics.RequestSoftwareInterrupt(cpu);
            if (epoch == 0)
            {
                Write("[SMP] FAIL software IRQ: mailbox busy or invalid CPU=" + cpu);
                success = false;
                continue;
            }
            TimerManager.Wait(ProbeWaitMs);
            ulong actual = SmpHardwareDiagnostics.SoftwareInterruptCount;
            uint observedId = SmpHardwareDiagnostics.ObservedApicId(cpu);
            ulong returnedId = SmpHardwareDiagnostics.Digest(cpu);
            uint expectedId = SmpHardwareDiagnostics.ApicId(cpu);
            bool ok = SmpHardwareDiagnostics.CompletedEpoch(cpu) == epoch
                && actual == previous + 1u && returnedId == observedId
                && returnedId == expectedId;
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " software IRQ CPU=" + cpu
                + " handler count=" + actual + " expected=" + (previous + 1u)
                + " APIC=" + returnedId + " expected APIC=" + expectedId);
            if (!ok)
            {
                success = false;
                break;
            }
        }
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " AP-local software interrupts; hardware IPIs and managed SMP not yet proven.");
        return success;
    }

    /// <summary>
    /// Opt-in test of actual AP-local interrupt delivery. In contrast to
    /// smpirq (read-only), this arms a dedicated AP IDT and sends fixed IPIs.
    /// The routine does not modify the APIC mode, start managed AP threads,
    /// or claim that timer-driven scheduling has been implemented.
    /// </summary>
    public static bool InterruptDelivery()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            Write("[SMP] FAIL IPI: secondary processors not all online.");
            return false;
        }
        if (!SmpHardwareDiagnostics.IsIpiTestSupported)
        {
            Write("[SMP] SKIP IPI: no safely mapped, enabled xAPIC or x2APIC controller on the BSP.");
            return false;
        }
        // This is deliberately opt-in, not a startup action.
        SmpHardwareDiagnostics.EnableIpiTest();
        TimerManager.Wait(ProbeWaitMs);
        bool success = true;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            if (!SmpHardwareDiagnostics.IsIpiTestReady(cpu))
            {
                Write("[SMP] FAIL IPI: CPU=" + cpu + " did not arm its local test IDT.");
                success = false;
                continue;
            }
            ulong expected = SmpHardwareDiagnostics.SendTestIpi(cpu);
            if (expected == 0)
            {
                Write("[SMP] FAIL IPI: CPU=" + cpu + " did not accept a targeted IPI.");
                success = false;
                continue;
            }
            TimerManager.Wait(ProbeWaitMs);
            ulong observed = SmpHardwareDiagnostics.IpiReceivedCount;
            uint actualId = SmpHardwareDiagnostics.LastIpiReceiverApicId;
            uint expectedId = SmpHardwareDiagnostics.ApicId(cpu);
            bool ok = observed == expected && actualId == expectedId;
            Write("[SMP] " + (ok ? "PASS" : "FAIL") + " IPI CPU=" + cpu
                + " delivery=" + observed + "/" + expected
                + " receiver APIC=" + actualId + " expected APIC=" + expectedId);
            if (!ok)
            {
                success = false;
                // Do not issue further IPIs if an earlier request is unacknowledged.
                break;
            }
        }
        Write("[SMP] " + (success ? "PASS" : "FAIL")
            + " native hardware IPI delivery; managed SMP and AP-local timers remain disabled.");
        return success;
    }

    private static void Write(string value)
    {
        Console.WriteLine(value);
        Cosmos.Kernel.System.Diagnostics.Log.WriteString(value + "\n");
    }
}
