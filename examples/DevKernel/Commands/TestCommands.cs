using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.HAL.Devices.Audio;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.Audio;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Storage;
using Cosmos.Kernel.System.Timers;
// Explicitly route in-guest tests through the public System-layer diagnostic facade.
// The Core-layer implementation has the same type name, but must not be used
// directly by a User-layer DevKernel command.
using SmpHardwareDiagnostics = Cosmos.Kernel.System.Diagnostics.SmpHardwareDiagnostics;
using DevKernel.Diagnostics;
using DevKernel.Shell;
using DevKernel.Storage;

namespace DevKernel.Commands;

/// <summary>
/// In-guest kernel regression tests. Results are emitted on the interactive
/// console and the QEMU serial debug port; no host-side script is the test
/// executor. All default tests are bounded and non-destructive.
/// </summary>
internal static class TestCommands
{
    private const string Category = "Tests";
    private const string GroupCore = "core";
    private const string GroupRuntime = "runtime";
    private const string GroupKernel = "kernel";
    private const string GroupHardware = "hardware";
    private const string GroupNetwork = "network";
    private const string GroupStorage = "storage";
    private const int MaxReadBlockBytes = 65536;
    private const int TestFileBytes = 64;
    private const uint TimerWaitMs = 250;
    private const uint WorkerWaitMs = 1000;
    private const string TestFileName = "cosmos-kernel-selftest.tmp";
    private static volatile int s_timerFired;
    private static volatile int s_threadFired;
    // The SMP probe uses independently observable worker progress. These
    // counters are never used as proof of CPU affinity by themselves.
    private static int s_smpStop;
    private static readonly int[] s_smpProgress = new int[4];
    private const int SmpWorkerCount = 4;
    private const uint SmpObservationMs = 1200;
    private const uint SmpShutdownMs = 200;
    private static int s_running;
    private static bool s_haveReport;
    private static int s_previousPassed;
    private static int s_previousFailed;
    private static int s_previousSkipped;
    private static int s_previousTotal;

    private enum Status { Pass, Fail, Skip }

    private readonly struct Result
    {
        public readonly Status State;
        public readonly string Detail;
        private Result(Status state, string detail) { State = state; Detail = detail; }
        public static Result Pass(string detail = "") => new(Status.Pass, detail);
        public static Result Fail(string detail) => new(Status.Fail, detail);
        public static Result Skip(string reason) => new(Status.Skip, reason);
        public static Result Check(bool ok, string description) => ok ? Pass(description) : Fail(description);
    }

    private sealed class Case
    {
        public readonly string Name;
        public readonly string Group;
        public readonly string Description;
        public readonly bool Extended;
        public readonly Func<Result> Execute;

        public Case(string name, string group, string description, Func<Result> execute, bool extended = false)
        {
            Name = name;
            Group = group;
            Description = description;
            Execute = execute;
            Extended = extended;
        }
    }

    /// <summary>
    /// Static registration avoids reflection, discovery assemblies, and extra
    /// dependencies in the NativeAOT kernel. Add checks with a distinct name.
    /// </summary>
    private static readonly Case[] s_cases =
    [
        new("arithmetic", GroupCore, "Signed addition, multiplication, division and subtraction", Arithmetic),
        new("checked", GroupCore, "Checked integer arithmetic detects overflow", CheckedOverflow),
        new("unsigned", GroupCore, "Unsigned arithmetic and remainder", UnsignedMath),
        new("bits", GroupCore, "Bitwise AND, OR, XOR and NOT", Bitwise),
        new("shifts", GroupCore, "Logical shifts and bit masks", ShiftOperations),
        new("comparison", GroupCore, "Relational and boolean expressions", Comparisons),
        new("floating", GroupCore, "Floating-point computations", FloatingPoint),
        new("arrays", GroupCore, "Array indexing, length, and mutation", Arrays),
        new("arraycopy", GroupCore, "Array.Copy preserves the source", ArrayCopy),
        new("spans", GroupCore, "Span slicing and mutation", Spans),
        new("stackalloc", GroupCore, "Stack-allocated byte span", StackAllocation),
        new("strings", GroupCore, "Concatenation, length and substring", Strings),
        new("stringcase", GroupCore, "Ordinal string comparison", StringCase),
        new("stringtrim", GroupCore, "String trim and prefix checking", StringTrim),
        new("stringsplit", GroupCore, "Token splitting", StringSplit),
        new("numberparse", GroupCore, "Numeric TryParse without exceptions", NumberParse),
        new("hexformat", GroupCore, "Integer hexadecimal formatting", HexFormat),
        new("list", GroupRuntime, "Generic list add, index and remove", ListOperations),
        new("dictionary", GroupRuntime, "Dictionary key lookup and overwrite", DictionaryOperations),
        new("exceptions", GroupRuntime, "Exception propagation and catch", Exceptions),
        new("finally", GroupRuntime, "Finally executes on return", FinallyBlock),
        new("delegates", GroupRuntime, "Delegate invocation", Delegates),
        new("objects", GroupRuntime, "Object allocation and reference identity", ObjectIdentity),
        new("memorycopy", GroupRuntime, "Managed buffer copy has expected contents", ManagedMemoryCopy),
        new("heapalloc", GroupRuntime, "Short-lived managed allocations retain data", HeapAllocation),
        new("boot", GroupKernel, "Boot timing reached the interactive shell", Boot),
        new("console", GroupKernel, "Kernel console has positive dimensions", ConsoleState),
        new("memory", GroupKernel, "Physical page counts and page size are valid", MemoryStatistics),
        new("scheduler", GroupKernel, "Scheduler is initialized and running", SchedulerState),
        new("cpu-count", GroupKernel, "Scheduler reports at least one processor", CpuCount),
        new("smp-native", GroupKernel, "Execute and verify native arithmetic on each application processor", SmpNative),
        new("smp-mailbox", GroupKernel, "Verify per-AP mailboxes and hardware CPU identities", SmpMailbox),
        new("smp-atomic", GroupKernel, "Concurrent AP atomic increments on one shared counter", SmpAtomic),
        new("smp-irq-discovery", GroupKernel, "Read APIC capability and per-CPU IDT/IF snapshots without enabling interrupts", SmpInterruptDiscovery),
        new("smp-softirq", GroupKernel, "AP-local software interrupt handler with hardware identity and IRETQ", SmpSoftwareInterrupt, extended: true),
        new("smp-ipi", GroupKernel, "Opt-in targeted x2APIC interrupt delivery on native APs", SmpIpi, extended: true),
        new("smp-affinity", GroupKernel, "Target each native AP and verify work and CPU affinity", SmpAffinity, extended: true),
        new("smp-topology", GroupKernel, "Four *online scheduler* CPUs (not QEMU configuration)", SmpTopology),
        new("smp-execute", GroupKernel, "Run four worker threads and verify CPU-time on four separate CPUs", SmpExecute, extended: true),
        new("threads", GroupKernel, "A managed thread executes its callback", ThreadDispatch),
        new("timer", GroupKernel, "Kernel timer delivers a callback", TimerCallback),
        new("drivers", GroupHardware, "Driver kit is started with registered drivers", DriverState),
        new("devices", GroupHardware, "Driver kit publishes device descriptors", DeviceState),
        new("audio", GroupHardware, "An audio output is published", AudioState),
        new("audioformat", GroupHardware, "Primary audio output has a valid format", AudioFormatState),
        new("network", GroupNetwork, "Network adapter is discoverable", NetworkState),
        new("netlink", GroupNetwork, "Network link is up and ready", NetworkLink),
        new("netconfig", GroupNetwork, "Primary adapter has an IPv4 configuration", NetworkConfig),
        new("disk", GroupStorage, "Block storage geometry is valid", DiskState),
        new("diskread", GroupStorage, "Read first block without modifying disk", DiskRead),
        new("bootprotect", GroupStorage, "Provisioned boot disk and partition remain protected", BootProtection),
        new("mounts", GroupStorage, "VFS mount registry is readable", MountRegistry),
        new("users", GroupStorage, "Users volume is mounted and accessible", UsersMount),
        new("read-dir", GroupStorage, "List the Users directory without modification", ReadDirectory),
        new("path", GroupStorage, "Normalize absolute and logical-volume paths", PathOperations),
        new("shell", GroupKernel, "Command registry resolves core commands", ShellRegistry),
        new("audio-beep", GroupHardware, "Issue a short test tone (audible side effect)", Beep, extended: true),
        new("file-roundtrip", GroupStorage, "Create, write, read and remove a unique test file on Users", FileRoundtrip, extended: true),
    ];

    public static void Register(CommandShell shell)
    {
        shell.Register(Category,
            new ShellCommand
            {
                Name = "tests", Usage = "tests", Description = "Show kernel tests (help tests)",
                Execute = static (context, args) => PrintHelp(),
            },
            new ShellCommand
            {
                Name = "test", Usage = "test <name|all>", Description = "Run one named kernel self-test",
                MinArgs = 1, MaxArgs = 1,
                Execute = static (context, args) => RunNamed(args[0]),
            },
            new ShellCommand
            {
                Name = "testgroup", Usage = "testgroup <group> [full]", Description = "Run a category of kernel tests",
                MinArgs = 1, MaxArgs = 2,
                Execute = static (context, args) => RunGroup(args[0], args.Count == 2 ? args[1] : ""),
            },
            new ShellCommand
            {
                Name = "testall", Usage = "testall [full]", Description = "Run the kernel self-test suite",
                MaxArgs = 1,
                Execute = static (context, args) => RunAll(args.Count == 1 ? args[0] : ""),
            },
            new ShellCommand
            {
                Name = "testreport", Usage = "testreport", Description = "Show the last in-kernel test summary",
                Execute = static (context, args) => PrintLastReport(),
            });
    }

    /// <summary>Ordinary help shows only the Tests category. This lists every check.</summary>
    public static void PrintHelp()
    {
        Console.WriteLine("Cosmos in-kernel self-tests; results go to the screen and serial port.");
        Console.WriteLine("  test <name>              Run one check (including extended checks)");
        Console.WriteLine("  testgroup <group>         Run safe tests in one group");
        Console.WriteLine("  testgroup <group> full    Include extended tests in the group");
        Console.WriteLine("  testall                  Run safe tests in every group");
        Console.WriteLine("  testall full             Also run extended tests (CPU stress, temporary file and beep)");
        Console.WriteLine("  testreport               Show the most recent PASS/FAIL/SKIP summary");
        Console.WriteLine("  tests                    Display this catalogue");
        Console.WriteLine("SKIP means a required service/device is unavailable, not a successful test.");
        Console.WriteLine("The test suite does not format or repartition disks or transmit network traffic.");
        string lastGroup = "";
        for (int i = 0; i < s_cases.Length; i++)
        {
            Case current = s_cases[i];
            if (current.Group != lastGroup)
            {
                lastGroup = current.Group;
                Console.WriteLine();
                Console.WriteLine("[" + lastGroup + "]");
            }
            Console.WriteLine("  test " + current.Name.PadRight(18) + current.Description
                + (current.Extended ? " [EXTENDED]" : ""));
        }
    }

    private static void RunNamed(string name)
    {
        if (string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
        {
            RunAll("");
            return;
        }
        for (int i = 0; i < s_cases.Length; i++)
        {
            if (string.Equals(s_cases[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                RunSelection(s_cases[i].Name, null, true, exact: true);
                return;
            }
        }
        WriteLine("[TEST] Unknown test '" + name + "'. Use 'help tests'.");
    }

    private static void RunAll(string mode)
    {
        if (!TryGetFullMode(mode, out bool full))
        {
            return;
        }
        RunSelection(full ? "all/full" : "all/safe", null, full, exact: false);
    }

    private static void RunGroup(string group, string mode)
    {
        if (!TryGetFullMode(mode, out bool full))
        {
            return;
        }
        bool known = false;
        for (int i = 0; i < s_cases.Length; i++)
        {
            if (string.Equals(group, s_cases[i].Group, StringComparison.OrdinalIgnoreCase))
            {
                known = true;
                break;
            }
        }
        if (!known)
        {
            WriteLine("[TEST] Unknown test group '" + group + "'. Use 'help tests'.");
            return;
        }
        RunSelection(full ? group + "/full" : group + "/safe", group, full, exact: false);
    }

    private static bool TryGetFullMode(string value, out bool full)
    {
        full = string.Equals(value, "full", StringComparison.OrdinalIgnoreCase);
        if (value.Length == 0 || full)
        {
            return true;
        }
        WriteLine("[TEST] Invalid mode. Use 'testall [full]' or 'testgroup <group> [full]'.");
        return false;
    }

    /// <summary>Guard against re-entrant test runs from simultaneous consoles.</summary>
    private static void RunSelection(string title, string? group, bool full, bool exact)
    {
        if (Interlocked.CompareExchange(ref s_running, 1, 0) != 0)
        {
            WriteLine("[TEST] Another kernel test run is already in progress.");
            return;
        }
        int passed = 0;
        int failed = 0;
        int skipped = 0;
        int total = 0;
        try
        {
            WriteLine("[TEST] BEGIN " + title);
            for (int i = 0; i < s_cases.Length; i++)
            {
                Case item = s_cases[i];
                if (exact)
                {
                    if (item.Name != title) { continue; }
                }
                else if ((group is not null && !string.Equals(item.Group, group, StringComparison.OrdinalIgnoreCase))
                    || (!full && item.Extended))
                {
                    continue;
                }
                total++;
                Result result = ExecuteCase(item);
                switch (result.State)
                {
                    case Status.Pass: passed++; break;
                    case Status.Fail: failed++; break;
                    case Status.Skip: skipped++; break;
                }
            }
            s_haveReport = true;
            s_previousPassed = passed;
            s_previousFailed = failed;
            s_previousSkipped = skipped;
            s_previousTotal = total;
            WriteLine("[TEST] SUMMARY total=" + total + " passed=" + passed
                + " failed=" + failed + " skipped=" + skipped);
        }
        finally
        {
            Interlocked.Exchange(ref s_running, 0);
        }
    }

    private static Result ExecuteCase(Case item)
    {
        Result result;
        try
        {
            result = item.Execute();
        }
        catch (Exception ex)
        {
            result = Result.Fail(ex.GetType().Name + ": " + ex.Message);
        }
        string state = result.State == Status.Pass ? "PASS" : result.State == Status.Fail ? "FAIL" : "SKIP";
        WriteLine("[TEST] " + state + " " + item.Group + "/" + item.Name
            + (result.Detail.Length == 0 ? "" : " - " + result.Detail));
        return result;
    }

    private static void PrintLastReport()
    {
        if (!s_haveReport)
        {
            WriteLine("[TEST] No tests have been run yet.");
            return;
        }
        WriteLine("[TEST] LAST total=" + s_previousTotal + " passed=" + s_previousPassed
            + " failed=" + s_previousFailed + " skipped=" + s_previousSkipped);
    }

    private static void WriteLine(string message)
    {
        Console.WriteLine(message);
        Log.WriteString(message);
        Log.WriteString("\n");
    }

    private static Result Arithmetic()
    {
        int a = 17, b = 23;
        return Result.Check(a + b == 40 && a * b == 391 && b - a == 6
            && b / a == 1 && b % a == 6, "signed math");
    }

    private static Result CheckedOverflow()
    {
        try
        {
            int max = int.MaxValue;
            int overflow = checked(max + 1);
            return Result.Fail("overflow was not detected: " + overflow);
        }
        catch (OverflowException) { return Result.Pass("overflow trapped"); }
    }

    private static Result UnsignedMath()
    {
        ulong a = 4_000_000_000UL;
        return Result.Check(a + 100UL == 4_000_000_100UL && a % 3UL == 1UL,
            "64-bit unsigned arithmetic");
    }

    private static Result Bitwise()
    {
        uint a = 0xAA55;
        uint b = 0x0FF0;
        return Result.Check((a & b) == 0x0A50 && (a | b) == 0xAFF5
            && (a ^ b) == 0xA5A5 && (~0u) == uint.MaxValue, "bit operations");
    }

    private static Result ShiftOperations()
    {
        uint value = 1;
        return Result.Check((value << 8) == 256 && (256u >> 4) == 16
            && ((0x80000000u >> 31) == 1), "bit shifts");
    }

    private static Result Comparisons()
    {
        int a = -2, b = 5;
        return Result.Check(a < b && b > a && a != b && !(a == b) && (a < 0 || b < 0),
            "relational expressions");
    }

    private static Result FloatingPoint()
    {
        double value = 1.5d * 4d;
        float small = 2.5f + 0.5f;
        return Result.Check(value == 6d && small == 3f, "double/float operations");
    }

    private static Result Arrays()
    {
        int[] values = [2, 3, 5, 7];
        values[1] = 11;
        return Result.Check(values.Length == 4 && values[1] == 11 && values[3] == 7,
            "array indexing");
    }

    private static Result ArrayCopy()
    {
        byte[] source = [1, 2, 3, 4];
        byte[] destination = new byte[4];
        Array.Copy(source, destination, source.Length);
        destination[0] = 9;
        return Result.Check(source[0] == 1 && destination[0] == 9 && destination[3] == 4,
            "array copy isolation");
    }

    private static Result Spans()
    {
        byte[] data = [1, 2, 3, 4, 5];
        Span<byte> span = data.AsSpan(1, 3);
        span[1] = 8;
        return Result.Check(span.Length == 3 && data[2] == 8 && data[0] == 1,
            "span slicing");
    }

    private static Result StackAllocation()
    {
        Span<byte> bytes = stackalloc byte[8];
        bytes.Fill(0x5A);
        bytes[7] = 0x11;
        return Result.Check(bytes[0] == 0x5A && bytes[7] == 0x11, "stack span");
    }

    private static Result Strings()
    {
        string value = string.Concat("Cos", "mos");
        return Result.Check(value.Length == 6 && value.Substring(3) == "mos",
            "string construction");
    }

    private static Result StringCase()
    {
        return Result.Check(string.Equals("Cosmos", "Cosmos", StringComparison.Ordinal)
            && !string.Equals("Cosmos", "cosmos", StringComparison.Ordinal), "ordinal equality");
    }

    private static Result StringTrim()
    {
        string value = "  Cosmos  ".Trim();
        return Result.Check(value == "Cosmos" && value.StartsWith("Cos", StringComparison.Ordinal),
            "trim/prefix");
    }

    private static Result StringSplit()
    {
        string[] parts = "one two three".Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Result.Check(parts.Length == 3 && parts[0] == "one" && parts[2] == "three",
            "split tokens");
    }

    private static Result NumberParse()
    {
        return Result.Check(int.TryParse("12345", out int a) && a == 12345
            && !int.TryParse("not-a-number", out _), "int parsing");
    }

    private static Result HexFormat()
    {
        return Result.Check(255.ToString("X2") == "FF" && 16.ToString("X2") == "10",
            "hexadecimal formatting");
    }

    private static Result ListOperations()
    {
        List<int> list = [3, 5, 7];
        list.RemoveAt(1);
        list.Add(11);
        return Result.Check(list.Count == 3 && list[1] == 7 && list[2] == 11,
            "List<int> operations");
    }

    private static Result DictionaryOperations()
    {
        Dictionary<string, int> values = new();
        values.Add("alpha", 1);
        values["alpha"] = 4;
        return Result.Check(values.TryGetValue("alpha", out int result)
            && result == 4 && !values.ContainsKey("beta"), "dictionary lookup");
    }

    private static Result Exceptions()
    {
        try { ThrowKnownException(); }
        catch (InvalidOperationException ex)
        {
            return Result.Check(ex.Message == "cosmos-test", "caught correct exception");
        }
        return Result.Fail("exception not thrown");
    }

    private static void ThrowKnownException() => throw new InvalidOperationException("cosmos-test");

    private static Result FinallyBlock()
    {
        int value = 0;
        try { value++; }
        finally { value++; }
        return Result.Check(value == 2, "finally executed");
    }

    private static Result Delegates()
    {
        Func<int, int> multiply = static value => value * 3;
        return Result.Check(multiply(7) == 21, "delegate invocation");
    }

    private static Result ObjectIdentity()
    {
        object first = new();
        object second = new();
        return Result.Check(ReferenceEquals(first, first) && !ReferenceEquals(first, second),
            "distinct object identities");
    }

    private static Result ManagedMemoryCopy()
    {
        byte[] input = new byte[128];
        byte[] output = new byte[128];
        for (int i = 0; i < input.Length; i++) { input[i] = (byte)(i ^ 0x55); }
        Array.Copy(input, output, input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] != output[i]) { return Result.Fail("byte mismatch at " + i); }
        }
        return Result.Pass("128 bytes copied");
    }

    private static Result HeapAllocation()
    {
        byte[] values = new byte[4096];
        values[0] = 0x12;
        values[2048] = 0x34;
        values[4095] = 0x56;
        return Result.Check(values[0] == 0x12 && values[2048] == 0x34
            && values[4095] == 0x56, "4096-byte managed object");
    }

    private static Result Boot() => Result.Check(BootTiming.IsComplete, "primary shell ready");

    private static Result ConsoleState() => Result.Check(KernelConsole.IsInitialized
        && KernelConsole.Default.Cols > 0 && KernelConsole.Default.Rows > 0,
        "console initialized");

    private static Result MemoryStatistics()
    {
        ulong total = MemoryDiagnostics.TotalPages;
        ulong free = MemoryDiagnostics.FreePages;
        ulong size = MemoryDiagnostics.PageSizeBytes;
        return Result.Check(total > 0 && free <= total && size >= 512,
            "pages=" + total + ", free=" + free + ", page bytes=" + size);
    }

    private static Result SchedulerState() => Result.Check(SchedulerDiagnostics.IsInitialized
        && SchedulerDiagnostics.IsRunning, "scheduler active");

    private static Result CpuCount()
    {
        if (!SchedulerDiagnostics.IsInitialized) { return Result.Skip("scheduler not initialized"); }
        uint count = SchedulerDiagnostics.CpuCount;
        return Result.Check(count > 0, "CPUs reported=" + count);
    }

    /// <summary>
    /// Proves secondary processors actually ran native arithmetic. This is not
    /// evidence of managed multi-core scheduling; smp-execute tests that.
    /// </summary>
    private static Result SmpNative()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint online = SmpHardwareDiagnostics.OnlineCount;
        WriteLine("[SMP] Limine discovered=" + count + " online native=" + online
            + " managed scheduler=" + SchedulerDiagnostics.CpuCount);
        if (count < 4 || online < 4)
        {
            return Result.Fail("Only " + online + " native CPUs online; four are required");
        }

        ulong epoch = SmpHardwareDiagnostics.BeginProbe();
        TimerManager.Wait(300);
        int workers = 0;
        for (uint i = 0; i < count; i++)
        {
            if (i == SmpHardwareDiagnostics.BootstrapCpuIndex || !SmpHardwareDiagnostics.HasStarted(i))
            {
                continue;
            }
            if (SmpHardwareDiagnostics.CompletedEpoch(i) == epoch)
            {
                ulong actual = SmpHardwareDiagnostics.Digest(i);
                ulong expected = SmpHardwareDiagnostics.ExpectedDigest(i, epoch);
                if (actual == expected)
                {
                    workers++;
                }
                WriteLine("[SMP] CPU record " + i + " LAPIC=" + SmpHardwareDiagnostics.ApicId(i)
                    + " result=0x" + actual.ToString("X16")
                    + " expected=0x" + expected.ToString("X16"));
            }
        }
        return Result.Check(workers == (int)online - 1,
            "Native APs executed=" + workers + " of " + (online - 1)
            + "; scheduler CPUs=" + SchedulerDiagnostics.CpuCount);
    }

    /// <summary>Use real AP-specific native execution, never a scheduler assignment claim.</summary>
    private static Result SmpAffinity()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        if (count < 4 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            return Result.Fail("Requires four discovered and online native processors");
        }
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        int passed = 0;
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
                return Result.Fail("CPU " + cpu + " did not accept targeted work");
            }
            TimerManager.Wait(300);
            if (SmpHardwareDiagnostics.CompletedEpoch(cpu) != epoch
                || SmpHardwareDiagnostics.CompletedJobs(cpu) != before + 1
                || SmpHardwareDiagnostics.Digest(cpu) != SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch))
            {
                return Result.Fail("CPU " + cpu + " failed work/integrity check");
            }
            for (uint other = 0; other < count; other++)
            {
                if (other != cpu && other != bsp && SmpHardwareDiagnostics.CompletedEpoch(other) == epoch)
                {
                    return Result.Fail("CPU " + other + " executed work targeted to " + cpu);
                }
            }
            passed++;
        }
        return Result.Pass("Verified native targeted work on " + passed + " APs; managed SMP not implied");
    }

    private static Result SmpMailbox()
    {
        uint count = SmpHardwareDiagnostics.DiscoveredCount;
        uint bsp = SmpHardwareDiagnostics.BootstrapCpuIndex;
        if (count < 2 || SmpHardwareDiagnostics.OnlineCount != count)
        {
            return Result.Fail("native CPUs are not all online");
        }
        ulong[] epochs = new ulong[(int)count];
        ulong[] previousJobs = new ulong[(int)count];
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            previousJobs[(int)cpu] = SmpHardwareDiagnostics.CompletedJobs(cpu);
            epochs[(int)cpu] = SmpHardwareDiagnostics.BeginTargetedProbe(cpu);
            if (epochs[(int)cpu] == 0)
            {
                return Result.Fail("CPU " + cpu + " has busy mailbox");
            }
        }
        TimerManager.Wait(300);
        int verified = 0;
        for (uint cpu = 0; cpu < count; cpu++)
        {
            if (cpu == bsp)
            {
                continue;
            }
            ulong epoch = epochs[(int)cpu];
            if (SmpHardwareDiagnostics.PendingEpoch(cpu) != epoch
                || SmpHardwareDiagnostics.CompletedEpoch(cpu) != epoch
                || SmpHardwareDiagnostics.CompletedJobs(cpu) != previousJobs[(int)cpu] + 1
                || SmpHardwareDiagnostics.Digest(cpu) != SmpHardwareDiagnostics.ExpectedDigest(cpu, epoch)
                || SmpHardwareDiagnostics.ApicId(cpu) != SmpHardwareDiagnostics.ObservedApicId(cpu))
            {
                return Result.Fail("CPU " + cpu + " mailbox/identity/result mismatch");
            }
            verified++;
        }
        return Result.Pass("independent native mailboxes and hardware identities=" + verified);
    }

    private static Result SmpAtomic()
    {
        if (SmpHardwareDiagnostics.OnlineCount < 2)
        {
            return Result.Fail("no secondary native processors online");
        }
        return Result.Check(SmpCommands.AtomicTest(), "AP shared-memory increments and identity");
    }

    private static Result SmpInterruptDiscovery()
    {
        return Result.Check(SmpCommands.InterruptInfo(), "AP-local interrupt prerequisites; no IPI delivery claimed");
    }

    private static Result SmpSoftwareInterrupt()
    {
        if (SmpHardwareDiagnostics.OnlineCount < 2)
        {
            return Result.Fail("no secondary native processors online");
        }
        return Result.Check(SmpCommands.SoftwareInterruptTest(), "native AP-local INT handler completed (not a hardware IPI)");
    }

    private static Result SmpIpi()
    {
        if (!SmpHardwareDiagnostics.IsIpiTestSupported)
        {
            return Result.Skip("x2APIC mode is not already enabled; no APIC mode change attempted");
        }
        if (SmpHardwareDiagnostics.OnlineCount < 2)
        {
            return Result.Fail("no secondary native CPU is online");
        }
        return Result.Check(SmpCommands.InterruptDelivery(), "native AP interrupt handler confirmed targeted delivery");
    }

    private static Result SmpTopology()
    {
        if (!SchedulerDiagnostics.IsInitialized) { return Result.Skip("scheduler not initialized"); }
        uint count = SchedulerDiagnostics.CpuCount;
        return Result.Check(count >= 4, "CPUs reported=" + count + " (requires four)");
    }

    /// <summary>
    /// Tests actual multi-processor execution, not merely the number of vCPUs
    /// provided by QEMU. A worker can be scheduled on one CPU while four
    /// virtual CPUs exist, so progress alone is not sufficient evidence.
    /// The scheduler's per-thread CPU assignments and charged runtime must
    /// demonstrate work on *each* of CPU 0..3 for this to pass.
    /// </summary>
    private static Result SmpExecute()
    {
        if (!SchedulerDiagnostics.IsRunning)
        {
            return Result.Skip("scheduler not running");
        }

        uint online = SchedulerDiagnostics.CpuCount;
        // Preserve the highest registered kernel thread ID before starting
        // the workers. New managed worker threads are distinguished from
        // long-running driver and shell service threads by this watermark.
        uint watermark = 0;
        for (int slot = 0; slot < SchedulerDiagnostics.ThreadSlotCount; slot++)
        {
            if (SchedulerDiagnostics.TryGetThreadInSlot(slot, out KernelThreadInfo info)
                && info.Id > watermark)
            {
                watermark = info.Id;
            }
        }

        Interlocked.Exchange(ref s_smpStop, 0);
        for (int i = 0; i < SmpWorkerCount; i++)
        {
            Volatile.Write(ref s_smpProgress[i], 0);
        }

        // These are real System.Threading.Thread workers. No host process or
        // synthetic counter increments on behalf of an unstarted processor.
        int started = 0;
        uint activeMask = 0;
        try
        {
            for (int i = 0; i < SmpWorkerCount; i++)
            {
                int workerIndex = i;
                Thread worker = new(() => SmpWorker(workerIndex));
                worker.Start();
                started++;
            }

            // The primary shell sleeps to allow scheduler ticks to charge
            // CPU time to the test workers, including on application CPUs.
            TimerManager.Wait(SmpObservationMs);

            int totalProgress = 0;
            for (int i = 0; i < SmpWorkerCount; i++)
            {
                int count = Volatile.Read(ref s_smpProgress[i]);
                totalProgress += count;
                WriteLine("[SMP] worker " + i + " work batches=" + count);
            }

            for (int slot = 0; slot < SchedulerDiagnostics.ThreadSlotCount; slot++)
            {
                if (!SchedulerDiagnostics.TryGetThreadInSlot(slot, out KernelThreadInfo info)
                    || !info.IsManaged || info.IsIdle || info.Id <= watermark)
                {
                    continue;
                }

                WriteLine("[SMP] thread " + info.Id + " assigned CPU " + info.CpuId
                    + " runtime=" + info.TotalRuntimeNs + "ns state=" + (int)info.State);

                // A merely allocated per-CPU state does not pass. The
                // scheduler must have charged nonzero execution time to
                // a newly created test worker on the corresponding CPU.
                if (info.CpuId < SmpWorkerCount && info.TotalRuntimeNs > 0)
                {
                    activeMask |= (uint)(1 << (int)info.CpuId);
                }
            }

            WriteLine("[SMP] scheduler online CPUs=" + online
                + ", worker CPU-time mask=0x" + activeMask.ToString("X")
                + ", worker work batches=" + totalProgress);

            if (online < SmpWorkerCount)
            {
                return Result.Fail("only " + online + " CPU(s) online; AP startup / per-CPU interrupts still required");
            }

            if (totalProgress == 0)
            {
                return Result.Fail("worker threads did not execute");
            }

            if ((activeMask & 0xFU) != 0xFU)
            {
                return Result.Fail("no measured worker CPU time on every core (mask 0x"
                    + activeMask.ToString("X") + ", expected 0xF)");
            }

            return Result.Pass("four CPUs each charged real managed-worker runtime");
        }
        finally
        {
            // Workers have bounded computational loops and a stop flag; do
            // not block the shell forever if the scheduler is defective.
            Interlocked.Exchange(ref s_smpStop, 1);
            if (started > 0)
            {
                TimerManager.Wait(SmpShutdownMs);
            }
        }
    }

    /// <summary>
    /// Pure bounded arithmetic executed on the managed kernel scheduler.
    /// The observable progress counter is only liveness evidence; the
    /// separate CPU-time snapshots above establish core attribution.
    /// </summary>
    private static void SmpWorker(int index)
    {
        uint value = (uint)(index + 1);
        int batches = 0;
        // The deadline ensures no worker runs forever if the main shell
        // cannot regain control to raise the stop flag.
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
        while (Volatile.Read(ref s_smpStop) == 0 && Stopwatch.GetTimestamp() < deadline)
        {
            for (int n = 0; n < 4096; n++)
            {
                value = unchecked(value * 1664525U + 1013904223U);
            }
            Volatile.Write(ref s_smpProgress[index], ++batches);
        }
        // Avoid making the arithmetic a dead loop in optimised builds.
        if (value == 0U)
        {
            Interlocked.Increment(ref s_smpProgress[index]);
        }
    }

    private static Result ThreadDispatch()
    {
        if (!SchedulerDiagnostics.IsRunning) { return Result.Skip("scheduler not running"); }
        s_threadFired = 0;
        Thread worker = new(static () => s_threadFired = 1);
        worker.Start();
        TimerManager.Wait(WorkerWaitMs);
        return Result.Check(s_threadFired == 1, "thread callback ran within one second");
    }

    private static Result TimerCallback()
    {
        s_timerFired = 0;
        SoftwareTimer? timer = TimerManager.Schedule(static () => s_timerFired = 1,
            TimeSpan.FromMilliseconds(100));
        if (timer is null) { return Result.Skip("no system timer registered"); }
        try
        {
            TimerManager.Wait(TimerWaitMs);
            return Result.Check(s_timerFired == 1, "timer callback ran");
        }
        finally { TimerManager.Cancel(timer); }
    }

    private static Result DriverState() => Result.Check(DriverDiagnostics.IsStarted
        && DriverDiagnostics.DriverCount > 0,
        "registered=" + DriverDiagnostics.DriverCount);

    private static Result DeviceState()
    {
        if (!DriverDiagnostics.IsStarted) { return Result.Skip("driver kit not started"); }
        return Result.Check(DriverDiagnostics.DeviceCount > 0,
            "published devices=" + DriverDiagnostics.DeviceCount);
    }

    private static Result AudioState()
    {
        if (!AudioManager.IsEnabled) { return Result.Skip("audio disabled in build"); }
        return Result.Check(AudioManager.Primary is not null,
            "audio outputs=" + AudioManager.Count);
    }

    private static Result AudioFormatState()
    {
        if (!AudioManager.IsEnabled) { return Result.Skip("audio disabled in build"); }
        AudioDevice? device = AudioManager.Primary;
        if (device is null) { return Result.Skip("no audio output available"); }
        AudioFormat format = device.Format;
        return Result.Check(device.SampleRate > 0 && format.Channels > 0 && format.ChannelSize > 0,
            device.SampleRate + " Hz, " + format.Channels + " channel(s)");
    }

    private static Result NetworkState()
    {
        if (NetworkManager.DeviceCount == 0) { return Result.Skip("no network adapter"); }
        // NetworkAdapter is a value type, so Primary cannot be compared to null.
        // DeviceCount is the supported availability check used above.
        return Result.Pass("NICs=" + NetworkManager.DeviceCount);
    }

    private static Result NetworkLink()
    {
        if (NetworkManager.DeviceCount == 0) { return Result.Skip("no network adapter"); }
        return Result.Check(NetworkManager.LinkUp && NetworkManager.Ready,
            "link up=" + NetworkManager.LinkUp + ", ready=" + NetworkManager.Ready);
    }

    private static Result NetworkConfig()
    {
        if (NetworkManager.DeviceCount == 0) { return Result.Skip("no network adapter"); }
        if (NetworkManager.Primary.IPConfig is null) { return Result.Skip("DHCP/static IP not configured"); }
        return Result.Check(NetworkManager.Ready, "primary IP configuration present");
    }

    private static Result DiskState()
    {
        IBlockDevice? device = StorageManager.PrimaryDevice;
        if (device is null) { return Result.Skip("no block device"); }
        return Result.Check(device.BlockSize >= 512 && device.BlockCount > 0,
            "block bytes=" + device.BlockSize + ", blocks=" + device.BlockCount);
    }

    private static Result DiskRead()
    {
        IBlockDevice? device = StorageManager.PrimaryDevice;
        if (device is null) { return Result.Skip("no block device"); }
        if (device.BlockCount == 0 || device.BlockSize == 0 || device.BlockSize > MaxReadBlockBytes)
        {
            return Result.Skip("unusual disk block geometry");
        }
        byte[] bytes = new byte[(int)device.BlockSize];
        device.ReadBlock(0, 1, bytes);
        return Result.Pass("read block 0 (" + bytes.Length + " bytes); no write");
    }

    private static Result BootProtection()
    {
        IReadOnlyList<IBlockDevice> disks = StorageManager.Devices;
        for (int i = 0; i < disks.Count; i++)
        {
            IBlockDevice device = disks[i];
            if (!BootDiskSafety.IsProtectedDisk(device)) { continue; }
            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(device);
            for (int j = 0; j < partitions.Count; j++)
            {
                if (BootDiskSafety.IsProtectedPartition(partitions[j]))
                {
                    return Result.Pass("provisioned boot partition protected");
                }
            }
            return Result.Fail("protected boot disk has no protected partition");
        }
        return Result.Skip("provisioned Cosmos boot disk not detected");
    }

    private static Result MountRegistry()
    {
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        return Result.Pass("mount points=" + mounts.Count);
    }

    private static Result UsersMount()
    {
        if (!FatBootstrap.UsersReady) { return Result.Skip("Users filesystem is not mounted"); }
        return Result.Check(VfsManager.TryOpenDirectory(FatBootstrap.UsersMountPoint, out _),
            "Users directory accessible");
    }

    private static Result ReadDirectory()
    {
        if (!FatBootstrap.UsersReady) { return Result.Skip("Users filesystem is not mounted"); }
        if (!VfsManager.TryOpenDirectory(FatBootstrap.UsersMountPoint, out IVfsDirectoryHandle? directory))
        {
            return Result.Fail("cannot open Users directory");
        }
        bool read = directory.TryReadDir(out IReadOnlyList<IVfsInode> entries);
        return Result.Check(read, read ? "Users entries=" + entries.Count : "read-dir returned false");
    }

    private static Result PathOperations()
    {
        return Result.Check(VfsPath.Normalize("/Users/alpha/../beta") == "/Users/beta"
            && VfsPath.Resolve("/", "Users:hello") == "/Users/hello"
            && VfsPath.Display("/Users") == "Users:", "path normalization");
    }

    private static Result ShellRegistry()
    {
        CommandShell shell = CommandRegistry.CreateDefault();
        return Result.Check(shell.TryResolve("help", out _)
            && shell.TryResolve("testall", out _)
            && shell.TryResolve("beep", out _), "command lookup");
    }

    private static Result Beep()
    {
        if (!AudioManager.IsEnabled || AudioManager.Primary is null)
        {
            return Result.Skip("no audio output");
        }
#pragma warning disable CA1416
        Console.Beep(440, 150);
#pragma warning restore CA1416
        return Result.Pass("440 Hz / 150 ms accepted by audio API; audibility is manual");
    }

    /// <summary>
    /// Explicit-only file test. A pre-existing same-named file is NEVER
    /// touched. Always attempt cleanup of a file this test itself created.
    /// No partition formats, raw sector writes or other destructive operations.
    /// </summary>
    private static Result FileRoundtrip()
    {
        if (!FatBootstrap.UsersReady) { return Result.Skip("Users filesystem is not mounted"); }
        if (!VfsManager.TryOpenDirectory(FatBootstrap.UsersMountPoint, out IVfsDirectoryHandle? parent))
        {
            return Result.Fail("cannot open Users directory");
        }
        string fullPath = FatBootstrap.UsersMountPoint + "/" + TestFileName;
        if (VfsManager.TryStat(fullPath, out _))
        {
            return Result.Skip("reserved test filename already exists; not overwriting it");
        }
        VfsMode mode = VfsMode.RegularFile | VfsMode.OwnerRead | VfsMode.OwnerWrite;
        if (!parent.TryCreateFile(TestFileName, mode, out _))
        {
            return Result.Fail("could not create test file");
        }
        Result result = Result.Fail("file I/O did not complete");
        bool cleanupSucceeded;
        try
        {
            byte[] payload = new byte[TestFileBytes];
            for (int i = 0; i < payload.Length; i++) { payload[i] = (byte)(i ^ 0xA5); }
            if (!VfsManager.TryOpenFile(fullPath, out IVfsFileHandle? writer))
            {
                result = Result.Fail("cannot open new file for writing");
            }
            else
            {
                bool writeSucceeded;
                try
                {
                    writeSucceeded = writer.Write(payload) == payload.Length && writer.TryFlush();
                }
                finally { writer.Dispose(); }
                if (!writeSucceeded)
                {
                    result = Result.Fail("short write or flush failed");
                }
                else if (!VfsManager.TryOpenFile(fullPath, out IVfsFileHandle? reader))
                {
                    result = Result.Fail("cannot reopen test file");
                }
                else
                {
                    try
                    {
                        byte[] actual = new byte[TestFileBytes];
                        long read = reader.Read(actual);
                        bool same = read == payload.Length;
                        for (int i = 0; i < payload.Length && same; i++)
                        {
                            same = actual[i] == payload[i];
                        }
                        result = Result.Check(same, "64-byte write/flush/reopen/read/compare");
                    }
                    finally { reader.Dispose(); }
                }
            }
        }
        finally
        {
            cleanupSucceeded = parent.TryUnlink(TestFileName);
        }
        if (!cleanupSucceeded)
        {
            return Result.Fail("test file cleanup failed at " + fullPath);
        }
        return result;
    }
}
