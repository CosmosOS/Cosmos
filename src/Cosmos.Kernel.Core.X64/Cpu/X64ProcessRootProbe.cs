// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Processes;
using Cosmos.Kernel.Core.X64.Bridge;
using SchedSpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.Core.X64.Cpu;

// Opt-in DevKernel diagnostic. Only the boot CPU may run it; slot zero is
// local to this one-root experiment, not a claim about scheduler CPU IDs.
// A real multi-CPU scheduler adapter must assign dense online indices.
internal static class X64ProcessRootProbe
{
    private const byte RetirementVector = 0xF1; // outside dynamic 0x40..0xEE and reschedule 0xF0
    private const ulong PageSize = VirtualRegionMap.PageSize;
    // Matches Gen3StaticElfImage.ArgsCodeWord and the native admission gate.
    private const ulong LoopCodeWord = 0x0000002504FF4864;
    private const ulong BudgetCodeWord = 0x900B0FFBEBC4FF49;
    private const ulong ScriptCodeWord = 0x4353334700841F0F;
    private const ulong FaultCodeWord = 0x753E801024748B48;
    private const ulong ExitCodeWord = 0x31FF311024748B48;
    private const ulong ArgsCodeWord = 0x0001BD4124248B4C;
    private static int s_busy;
    private static bool s_registered;
    private static int s_bootApicId = -1;
    private static PendingRequest? s_pending;
    private static SchedSpinLock s_descriptorLock;

    private sealed class PendingRequest(AddressSpaceLifetime.InvalidationRequest request, byte apicId)
    {
        internal AddressSpaceLifetime.InvalidationRequest Request { get; } = request;
        internal byte ApicId { get; } = apicId;
        internal int _completed;
    }

    // Registered by the architecture initializer on the boot CPU after
    // LAPIC initialization, never inferred from the scheduler's stub ID.
    internal static void RecordBootCpu()
    {
        if (LocalApic.IsInitialized)
        {
            Volatile.Write(ref s_bootApicId, LocalApic.GetId());
        }
    }

    internal static string Run()
    {
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0)
        {
            return "FAIL vmroot: diagnostic already running.";
        }
        try
        {
            int bootId = Volatile.Read(ref s_bootApicId);
            if (!LocalApic.IsInitialized || bootId < 0 || LocalApic.GetId() != bootId ||
                !InternalCpu.InterruptsEnabled)
            {
                return "FAIL vmroot: boot CPU, LAPIC and enabled interrupts required.";
            }
            if (!EnsureHandler())
            {
                return "FAIL vmroot: retirement IPI vector unavailable.";
            }

            X64KernelRootTemplate? template = DeviceMapper.CaptureKernelRoot();
            if (template is null)
            {
                return "FAIL vmroot: shared kernel root unavailable.";
            }
            if (!DeviceMapper.TrySelectProbeAddress(template, out ulong probeAddress))
            {
                return "FAIL vmroot: no unused boot lower-half PML4 slot or boot root unavailable.";
            }
            Serial.WriteString("[vmroot] Boot root 0x");
            Serial.WriteHex(template.SourceRoot);
            Serial.WriteString("; private probe VA 0x");
            Serial.WriteHex(probeAddress);
            Serial.WriteString("\n");
            var allocator = new KernelProcessFrameAllocator();
            X64InactiveProcessPageTable? table = null;
            using VirtualMemorySpace? space = VirtualMemorySpace.Create(PageSize, VirtualRegionMap.InitialUserLimit,
                PageSize, PageSize, allocator, () => table = X64InactiveProcessPageTable.Create(allocator, 4, template));
            if (space is null || table is null || !space.TryMap(probeAddress, PageSize) ||
                !space.TryProtect(probeAddress, PageSize, UserPagePermissions.Read) ||
                !space.TrySeal() || !space.Lifetime.TryConfigureCpuTracking(1))
            {
                return "FAIL vmroot: private root preparation failed.";
            }

            return RunAdmitted(table, template, space.Lifetime, (byte)bootId, probeAddress,
                space.TryRetire, "vmroot");
        }
        finally
        {
            Volatile.Write(ref s_pending, null);
            Interlocked.Exchange(ref s_busy, 0);
        }
    }

    internal static ulong? SelectElfAddress()
    {
        X64KernelRootTemplate? template = DeviceMapper.CaptureKernelRoot();
        return template is not null && DeviceMapper.TrySelectProbeAddress(template, out ulong address)
            ? address : null;
    }

    // Same hardware path and lifetime as vmroot, but the VM belongs to the
    // real ELF loader. No user instructions are executed.
    internal static string RunElf(UnpublishedUserProcess process, ulong expectedCode, ulong expectedArgc) =>
        RunElfCore(process, expectedCode, expectedArgc, false);

    internal static string RunUserElf(UnpublishedUserProcess process, ulong expectedCode, ulong expectedArgc) =>
        RunElfCore(process, expectedCode, expectedArgc, true);

    internal static string RunSyscallElf(UnpublishedUserProcess process, ulong expectedCode, ulong expectedArgc) =>
        RunElfCore(process, expectedCode, expectedArgc, true, syscall: true);

    private static string RunElfCore(UnpublishedUserProcess process, ulong expectedCode, ulong expectedArgc,
        bool execute, bool syscall = false)
    {
        string label = syscall ? (expectedCode == BudgetCodeWord ? "vmbudget" : expectedCode == ScriptCodeWord ? "vmscript" : expectedCode == FaultCodeWord ? "vmfault" : expectedCode == ExitCodeWord ? "vmexit" : expectedCode == ArgsCodeWord ? "vmargs" :
            expectedArgc == 1 ? "vmprint" : "vmsyscall") : execute ? "vmring3" : "vmelf";
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0)
        {
            return "FAIL " + label + ": diagnostic already running.";
        }
        try
        {
            int bootId = Volatile.Read(ref s_bootApicId);
            if (!LocalApic.IsInitialized || bootId < 0 || LocalApic.GetId() != bootId ||
                !InternalCpu.InterruptsEnabled || !EnsureHandler())
            {
                return "FAIL " + label + ": boot CPU, LAPIC and enabled interrupts required.";
            }
            X64KernelRootTemplate? template = DeviceMapper.CaptureKernelRoot();
            if (template is null || !process.TryGetX64DiagnosticContext(out var table, out var context, requireTwoStackPages: syscall) ||
                table is null || !process.Lifetime.TryConfigureCpuTracking(1))
            {
                return "FAIL " + label + ": sealed ELF context or shared kernel root unavailable.";
            }
            Serial.WriteString(syscall ? (expectedCode == BudgetCodeWord ? "[vmbudget] Running bounded instruction watchdog probe.\n" : expectedCode == ScriptCodeWord ? "[vmscript] Running finite native command.\n" : expectedCode == FaultCodeWord ? "[vmfault] Running bounded fault ELF.\n" : expectedCode == ExitCodeWord ? "[vmexit] Running bounded exit ELF.\n" : expectedCode == ArgsCodeWord ? "[vmargs] Running bounded argv ELF.\n" :
                expectedArgc == 1 ? "[vmprint] Running bounded print ELF.\n" : "[vmsyscall] Running bounded bidirectional syscall ELF.\n") :
                execute ? "[vmring3] Entering the fixed ELF probe through private CR3 and IRETQ.\n" :
                "[vmelf] Verifying entry and initial argc through actual private CR3.\n");
            return RunAdmitted(table, template, process.Lifetime, (byte)bootId, context.EntryPoint,
                process.TryRetire, label, context.StackPointer, expectedCode, expectedArgc, execute, syscall);
        }
        finally
        {
            Volatile.Write(ref s_pending, null);
            Interlocked.Exchange(ref s_busy, 0);
        }
    }

    // One sealed root and one kernel-owned context for the foreground
    // lifetime. The immutable TLS loop writes only its owned TLS counters;
    // the native gate verifies integer, FP and extended state.
    internal static unsafe string RunPersistentBudget(UnpublishedUserProcess process,
        Func<bool> cancelled, Action wait)
    {
        const int sliceSteps = 255;
        const int maxSlices = 300;
        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0)
        {
            return "FAIL vmloop: diagnostic already running.";
        }
        try
        {
            int bootId = Volatile.Read(ref s_bootApicId);
            if (!LocalApic.IsInitialized || bootId < 0 || LocalApic.GetId() != bootId ||
                !InternalCpu.InterruptsEnabled || !EnsureHandler())
            {
                return "FAIL vmloop: boot CPU, LAPIC and enabled interrupts required.";
            }
            X64KernelRootTemplate? template = DeviceMapper.CaptureKernelRoot();
            if (template is null || !process.TryGetX64DiagnosticContext(out var table, out var entry,
                    requireTwoStackPages: true) || table is null || !process.Lifetime.TryConfigureCpuTracking(1))
            {
                return "FAIL vmloop: sealed ELF context unavailable.";
            }

            // Layout is shared with CpuOps.s: 15 GPRs, RIP/CS/RFLAGS/RSP/SS,
            // cumulative verified instruction count, private CR3, then
            // six negotiated format words, scope mode, original XCR0,
            // restoration marker, one reserved word, FS/GS bases, TLS counters,
            // initial TLS-page zero-check marker, three reserved words, then
            // 4096-byte standard XSAVE area, aligned to 64 bytes.
            const int contextWords = 40 + 4096 / sizeof(ulong);
            byte* storage = stackalloc byte[contextWords * sizeof(ulong) + 63];
            ulong* saved = (ulong*)(((nuint)storage + (nuint)63) & ~(nuint)63);
            new Span<ulong>(saved, contextWords).Clear();
            Span<byte> output = stackalloc byte[1];
            int completed = 0;
            bool admitted = false;
            bool quiescent = true;
            bool retired = false;
            string? failure = null;
            ulong root = 0;
            ulong lastR12 = 0, lastFsCount = 0, lastGsCount = 0, lastRip = 0;
            try
            {
                while (completed < maxSlices && !cancelled())
                {
                    // Never migrate this diagnostic to another processor.
                    if (LocalApic.GetId() != bootId || !InternalCpu.InterruptsEnabled ||
                        !process.Lifetime.TryEnter(0, out ulong ticket))
                    {
                        failure = "local root admission failed";
                        break;
                    }
                    admitted = true;
                    quiescent = false;
                    output[0] = 0;
                    saved[30] = 0; // native publishes only after restore/readback
                    string? refusal = DeviceMapper.ProbePrivateRoot(table, template, (byte)bootId,
                        entry.EntryPoint, entry.StackPointer, LoopCodeWord, 2, true, output, saved);
                    quiescent = process.Lifetime.TryConfirmExit(0, ticket);
                    if (!quiescent || refusal is not null)
                    {
                        failure = refusal ?? "local root exit not recorded";
                        break;
                    }
                    ulong steps = (ulong)(completed + 1) * sliceSteps;
                    ulong tlsBase = (entry.EntryPoint & ~0xfffUL) + 4096;
                    ulong ripOffset = (steps & 3) switch { 1 => 9UL, 2 => 18UL, 3 => 21UL, _ => 0UL };
                    if (output[0] != sliceSteps || saved[20] != steps || saved[21] == 0 ||
                        (root != 0 && root != saved[21]) ||
                        saved[3] != (steps + 1) / 4 ||
                        saved[15] != entry.EntryPoint + ripOffset ||
                        saved[32] != tlsBase || saved[33] != tlsBase + 64 ||
                        saved[34] != (steps + 3) / 4 || saved[35] != (steps + 2) / 4 ||
                        saved[36] != 1 || saved[18] != entry.StackPointer)
                    {
                        failure = "captured context, TLS, root or instruction count differed";
                        break;
                    }
                    // Compare the actual hardware capture against the known
                    // initial fixture image, not the kernel's live registers.
                    if (saved[30] != 1)
                    {
                        failure = "original processor configuration restoration not verified";
                        break;
                    }
                    if (!HasExpectedLegacyFpContext(saved) || !HasExpectedExtendedContext(saved))
                    {
                        failure = "captured x87/SSE/extended register state differed";
                        break;
                    }
                    root = saved[21];
                    lastR12 = saved[3];
                    lastRip = saved[15];
                    lastFsCount = saved[34];
                    lastGsCount = saved[35];
                    completed++;
                    if (completed <= 2)
                    {
                        Serial.WriteString("[vmloop] persistent slice " + completed +
                            ": CR3=0x" + root.ToString("X") + " RIP=0x" + saved[15].ToString("X") +
                            " R12=" + saved[3] + " RFLAGS=0x" + saved[17].ToString("X") +
                            " steps=" + steps + " FX=verified " +
                            (saved[22] == 0 ? "XSAVE=unavailable (CPU has no XSAVE; FXSAVE fallback)" :
                                "XSAVE=verified mask=0x" + saved[22].ToString("X") + " size=" + saved[23] +
                                (saved[28] == 2 ? " scoped XCR0 restored=0x" + saved[29].ToString("X") :
                                    " platform-enabled")) + " CR4=restored TLS=verified FS=0x" + saved[32].ToString("X") +
                            " GS=0x" + saved[33].ToString("X") + " FS-count=" + saved[34] +
                            " GS-count=" + saved[35] + " kernel-FS/GS=restored" +
                            (completed == 1 ? " fresh-TLS-page=verified" : "") + "\n");
                    }
                    // Kernel IRQ handling is active here, while the sealed
                    // user root and its saved frame stay owned by the process.
                    if (completed < maxSlices && !cancelled())
                    {
                        wait();
                    }
                }
            }
            finally
            {
                // Never free a root with an unconfirmed CPU membership.
                if (quiescent)
                {
                    ulong generation = process.Lifetime.RequestRetirement();
                    if (!admitted)
                    {
                        retired = process.TryRetire();
                    }
                    else
                    {
                        retired = CompleteRetirement(process.Lifetime, generation, (byte)bootId, process.TryRetire) is null;
                    }
                }
                new Span<ulong>(saved, contextWords).Clear();
            }
            if (!retired)
            {
                Serial.WriteString("[vmloop] FAIL: persistent root retirement not verified.\n");
                return "FAIL vmloop: persistent root retirement not verified.";
            }
            if (failure is not null)
            {
                string diagnosticFailure = "FAIL vmloop: slice " + (completed + 1) + ": " +
                    failure + "; frames reclaimed.";
                Serial.WriteString(diagnosticFailure + "\n");
                return diagnosticFailure;
            }
            if (completed == 0)
            {
                const string noExecution = "CANCELLED vmloop: before first verified slice; private frames reclaimed.";
                Serial.WriteString(noExecution + "\n");
                return "cancelled\n" + noExecution;
            }
            bool exhausted = completed == maxSlices;
            string diagnostic = "PASS vmloop: " + completed + " persistent slices, " +
                (completed * sliceSteps) + " verified instructions; private frames reclaimed once.";
            Serial.WriteString("[vmloop] final outcome=" + (exhausted ? "budget" : "cancelled") +
                " slices=" + completed + " steps=" + (completed * sliceSteps) +
                " CR3=0x" + root.ToString("X") + " RIP=0x" + lastRip.ToString("X") +
                " R12=" + lastR12 + " FS-count=" + lastFsCount + " GS-count=" + lastGsCount +
                " fresh-TLS-page=verified kernel-FS/GS=restored\n");
            Serial.WriteString(diagnostic + "\n");
            return (exhausted ? "budget\n" : "cancelled\n") + diagnostic;
        }
        finally
        {
            Volatile.Write(ref s_pending, null);
            Interlocked.Exchange(ref s_busy, 0);
        }
    }

    // FXSAVE writes hardware-defined fields; reserved bytes, FIP/FDP and
    // the CPU-specific MXCSR mask are deliberately not compared.
    private static unsafe bool HasExpectedLegacyFpContext(ulong* saved)
    {
        const int fx = 40;
        if ((saved[fx] & 0xffffUL) != 0x077f ||
            ((saved[fx] >> 32) & 0xffUL) != 1 ||
            (saved[fx + 3] & 0xffffffffUL) != 0x3f80 ||
            saved[fx + 4] != 0x8000000000000000UL ||
            (saved[fx + 5] & 0xffffUL) != 0x3fff)
        {
            return false;
        }
        for (int lane = 0; lane < 32; lane++)
        {
            if (saved[fx + 20 + lane] != 0x4758334658500000UL + (ulong)lane)
            {
                return false;
            }
        }
        return true;
    }

    private static unsafe bool HasExpectedExtendedContext(ulong* saved)
    {
        const int image = 40;
        ulong mask = saved[22];
        ulong size = saved[23];
        if (mask == 0)
        {
            return size == 512 && saved[28] == 0 && saved[29] == 0;
        }
        ulong mode = saved[28];
        if ((mode != 1 && mode != 2) || (mode == 1 && saved[29] != 0) ||
            (mode == 2 && ((saved[29] & 1) == 0 || (saved[29] & ~mask) != 0)) ||
            (mask & ~0xe7UL) != 0 || (mask & 3) != 3 ||
            size < 576 || size > 4096 ||
            saved[image + 64] != mask || saved[image + 65] != 0)
        {
            return false;
        }
        for (int component = 0; component < 4; component++)
        {
            int bit = component == 0 ? 2 : component + 4;
            ulong offset = saved[24 + component];
            if ((mask & (1UL << bit)) == 0)
            {
                if (offset != 0)
                {
                    return false;
                }
                continue;
            }
            int words = component switch { 0 => 32, 1 => 8, 2 => 64, _ => 128 };
            if (offset < 576 || (offset & 7) != 0 || offset > size || (ulong)(words * 8) > size - offset)
            {
                return false;
            }
            for (int word = 0; word < words; word++)
            {
                if (saved[image + (int)(offset / 8) + word] != 0x4758335853000000UL + (ulong)component)
                {
                    return false;
                }
            }
        }
        return true;
    }

    // Idempotent BSP-only installation. The old kernel selectors and
    // IDT remain in force. The native storage is permanent; do not allocate
    // or log while the IRQ-safe lock is held.
    internal static unsafe string SetupUserEntry()
    {
        int bootId = Volatile.Read(ref s_bootApicId);
        if (!LocalApic.IsInitialized || bootId < 0 || LocalApic.GetId() != bootId ||
            !InternalCpu.InterruptsEnabled)
        {
            return "FAIL vmring3setup: boot CPU and enabled interrupts required.";
        }

        Serial.WriteString("[vmring3setup] Checking BSP descriptor bootstrap policy.\n");
        ulong* state = stackalloc ulong[13];
        ulong* storage = stackalloc ulong[4];
        ulong* planWords = stackalloc ulong[8];
        ulong* verified = stackalloc ulong[6];
        bool alreadyInstalled = false;
        uint result;
        using (s_descriptorLock.AcquireIrqSafe())
        {
            if (LocalApic.GetId() != bootId)
            {
                return "FAIL vmring3setup: no longer on the boot CPU.";
            }

            uint prior = X64CpuNative.VerifyUserEntry(verified);
            if (prior == 1)
            {
                alreadyInstalled = true;
                result = 1;
            }
            else if (prior != 0)
            {
                return "FAIL vmring3setup: installed GDT/TSS readback inconsistent.";
            }
            else
            {
                X64CpuNative.ReadUserEntryState(state);
                X64CpuNative.ReadUserEntryStorage(storage);
                // Do not displace a configured kernel TSS or existing user
                // descriptors. This is the bootstrap path for the observed
                // bootloader table (busy TSS with a zero segment limit).
                if ((state[7] & 0xFF00) != 0x8B00 || state[8] != 0 ||
                    state[9] != 0 || state[11] != 0 ||
                    state[0] < 0xFFFF800000000000 || state[2] < 0xFFFF800000000000 ||
                    !X64BootUserDescriptors.TryCreate(state[1], state[4], state[5], state[6],
                        storage[0], storage[1], storage[2], storage[3], out var plan) ||
                    !plan.TryWrite(new Span<ulong>(planWords, 8)))
                {
                    return "FAIL vmring3setup: existing descriptors do not match the bootstrap policy.";
                }

                result = X64CpuNative.InstallUserEntry(state, planWords);
                if (result == 1 && X64CpuNative.VerifyUserEntry(verified) != 1)
                {
                    result = 6;
                }
            }
        }
        if (result != 1)
        {
            return result switch
            {
                2 => "FAIL vmring3setup: incompatible CPU mode or interrupt flags.",
                3 => "FAIL vmring3setup: descriptor snapshot changed or native plan rejected.",
                4 => "FAIL vmring3setup: a 256-vector IDT is required.",
                5 => "FAIL vmring3setup: existing IDT uses IST; preserve those stacks first.",
                6 => "FAIL vmring3setup: installed GDT/TSS readback inconsistent.",
                _ => "FAIL vmring3setup: unexpected native status."
            };
        }

        Serial.WriteString("[vmring3setup] verified GDTR limit/TR/RSP0/IOPB/CS/SS:");
        for (int i = 0; i < 6; i++)
        {
            Serial.WriteString(" 0x");
            Serial.WriteHex(verified[i]);
        }
        Serial.WriteString("\n");
        return "PASS vmring3setup: " + (alreadyInstalled ? "already installed; " : "installed BSP GDT/TSS; ") +
            "CS=0x" + verified[4].ToString("X") + ", SS=0x" + verified[5].ToString("X") +
            ", TR=0x" + verified[1].ToString("X") + ", RSP0=0x" + verified[2].ToString("X") +
            "; I/O bitmap beyond TSS limit (user port I/O denied at IOPL 0). User execution not started.";
    }

    // Read-only hardware preflight using the real sealed ELF context.
    // No CR3 change, descriptor updates or user execution occurs here.
    internal static unsafe string CheckUserEntry(UnpublishedUserProcess process)
    {
        int bootId = Volatile.Read(ref s_bootApicId);
        if (!LocalApic.IsInitialized || bootId < 0 || LocalApic.GetId() != bootId ||
            !InternalCpu.InterruptsEnabled || !process.TryGetX64DiagnosticContext(out _, out var context))
        {
            return "FAIL vmring3check: boot CPU and sealed x64 ELF context required.";
        }

        ulong* state = stackalloc ulong[13];
        X64CpuNative.ReadUserEntryState(state);
        bool tss = X64UserDescriptors.IsBusyTss(state[6], state[7], state[8]);
        bool idt = state[2] != 0 && state[3] >= 4095;
        bool frameReady = X64UserEntryFrame.TryCreate(context, state[9], state[10],
            state[11], state[12], out var frame);
        Serial.WriteString("[vmring3check] GDTR base/limit: 0x");
        Serial.WriteHex(state[0]);
        Serial.WriteString("/0x");
        Serial.WriteHex(state[1]);
        Serial.WriteString("; IDTR base/limit: 0x");
        Serial.WriteHex(state[2]);
        Serial.WriteString("/0x");
        Serial.WriteHex(state[3]);
        Serial.WriteString("\n");
        Serial.WriteString("[vmring3check] CS/SS/TR: 0x");
        Serial.WriteHex(state[4]);
        Serial.WriteString("/0x");
        Serial.WriteHex(state[5]);
        Serial.WriteString("/0x");
        Serial.WriteHex(state[6]);
        Serial.WriteString("; TR rights/limit: 0x");
        Serial.WriteHex(state[7]);
        Serial.WriteString("/0x");
        Serial.WriteHex(state[8]);
        Serial.WriteString("\n");
        Serial.WriteString("[vmring3check] user CS/SS rights: 0x");
        Serial.WriteHex(state[9]);
        Serial.WriteString("/0x");
        Serial.WriteHex(state[10]);
        Serial.WriteString("; 0x");
        Serial.WriteHex(state[11]);
        Serial.WriteString("/0x");
        Serial.WriteHex(state[12]);
        Serial.WriteString("\n");
        if (frameReady)
        {
            Span<ulong> words = stackalloc ulong[5];
            if (!frame.TryWrite(words))
            {
                return "FAIL vmring3check: could not construct IRETQ frame.";
            }
            Serial.WriteString("[vmring3check] IRETQ RIP/CS/RFLAGS/RSP/SS:");
            foreach (ulong word in words)
            {
                Serial.WriteString(" 0x");
                Serial.WriteHex(word);
            }
            Serial.WriteString("\n");
        }

        return "PASS vmring3check: live descriptor snapshot completed. User CS/SS and ELF IRETQ frame: " +
            (frameReady ? "available" : "missing") + "; busy 64-bit TSS: " +
            (tss ? "present" : "missing") + "; IDT capacity 256: " + (idt ? "yes" : "no") +
            ". CS=0x" + state[9].ToString("X") + ", SS=0x" + state[11].ToString("X") +
            ", TR=0x" + state[6].ToString("X") + ". General userland execution remains disabled.";
    }

    private static string RunAdmitted(X64InactiveProcessPageTable table, X64KernelRootTemplate template,
        AddressSpaceLifetime lifetime, byte bootId, ulong probeAddress, Func<bool> retire, string label,
        ulong stackAddress = 0, ulong expectedCode = 0, ulong expectedArgc = 0, bool execute = false, bool syscall = false)
    {
        if (!lifetime.TryEnter(0, out ulong ticket))
        {
            return "FAIL " + label + ": local root admission failed.";
        }
        // Every returning path of the native probe either refused before
        // entering or restored the original CR3 (non-global flush).
        // The native code halts rather than returning on restore failure.
        Serial.WriteString("[vmroot] Checking mappings and performing native round trip...\n");
        bool print = syscall && (expectedArgc == 1 || expectedCode == ArgsCodeWord);
        bool exit = syscall && expectedCode == ExitCodeWord;
        bool fault = syscall && expectedCode == FaultCodeWord;
        bool script = syscall && expectedCode == ScriptCodeWord;
        bool instructionBudget = syscall && expectedCode == BudgetCodeWord;
        Span<byte> output = stackalloc byte[script ? 515 : exit || fault || instructionBudget ? 1 : print ? 512 : 15];
        string? refusal = DeviceMapper.ProbePrivateRoot(table, template, bootId, probeAddress,
            stackAddress, expectedCode, expectedArgc, execute, syscall ? output : Span<byte>.Empty);
        if (!lifetime.TryConfirmExit(0, ticket))
        {
            return "FAIL " + label + ": local root exit not recorded.";
        }
        ulong generation = lifetime.RequestRetirement();
        if (refusal is not null)
        {
            // The private root was never entered, or the native routine
            // returned only after restoring/flushing the original root.
            lifetime.TryAcknowledgeInvalidation(0, generation);
            Serial.WriteString("[vmroot] CR3 probe refused: ");
            Serial.WriteString(refusal);
            Serial.WriteString("\n");
            return "FAIL " + label + ": CR3 probe refused: " + refusal + ".";
        }

        string? retirementFailure = CompleteRetirement(lifetime, generation, bootId, retire);
        if (retirementFailure is not null)
        {
            return "FAIL " + label + ": " + retirementFailure;
        }
        if (instructionBudget)
        {
            byte steps = output[0];
            if (steps == 0)
            {
                return "FAIL vmbudget: missing captured step count; frames reclaimed.";
            }
            Serial.WriteString("[vmbudget] Hardware instruction budget exhausted after " + steps + " steps.\n");
            return "PASS vmbudget: boot state restored and frames reclaimed.\n" + steps;
        }
        if (script)
        {
            int length = output[1] | (output[2] << 8);
            if (length > 512)
            {
                return "FAIL vmscript: invalid capture length; frames reclaimed.";
            }
            Span<char> chars = stackalloc char[length];
            for (int i = 0; i < length; i++)
            {
                byte b = output[i + 3];
                if (b != 10 && (b < 32 || b > 126))
                {
                    return "FAIL vmscript: invalid captured output; frames reclaimed.";
                }
                chars[i] = (char)b;
            }
            string text = new string(chars);
            Serial.WriteString("[vmscript] Actual exit code: " + output[0] + "\n");
            return "PASS vmscript: boot state restored and frames reclaimed.\n" + output[0] + "\n" + text;
        }
        if (fault)
        {
            byte vector = output[0];
            if (vector != 6 && vector != 13 && vector != 14)
            {
                return "FAIL vmfault: unexpected captured vector; frames reclaimed.";
            }
            Serial.WriteString("[vmfault] Contained hardware user exception vector " + vector + "\n");
            return "PASS vmfault: boot state restored and frames reclaimed.\n" + vector;
        }
        if (exit)
        {
            string code = output[0].ToString();
            Serial.WriteString("[vmexit] Captured native exit status: " + code + "\n");
            return "PASS vmexit: boot state restored and frames reclaimed.\n" + code;
        }
        if (print)
        {
            int length = output.IndexOf((byte)0);
            if (length < 0)
            {
                length = output.Length;
            }
            if (length == 0)
            {
                return "FAIL " + label + ": empty captured output; frames reclaimed.";
            }
            Span<char> printChars = stackalloc char[length];
            for (int i = 0; i < length; i++)
            {
                printChars[i] = (char)output[i];
            }
            string capturedPrint = new string(printChars);
            Serial.WriteString("[" + label + "] Captured actual user write: ");
            Serial.WriteString(capturedPrint);
            Serial.WriteString("\n[" + label + "] PASS: boot state restored and frames reclaimed.\n");
            return "PASS " + label + ": boot state restored and frames reclaimed.\n" + capturedPrint;
        }
        if (syscall)
        {
            Span<char> chars = stackalloc char[15];
            for (int i = 0; i < output.Length; i++)
            {
                chars[i] = (char)output[i];
            }
            string captured = new string(chars);
            Serial.WriteString("[vmsyscall] Captured actual user write: ");
            Serial.WriteString(captured);
            if (captured != "Hello, Cosmos!\n")
            {
                Serial.WriteString("[vmsyscall] FAIL: captured split-write bytes differed.\n");
                return "FAIL vmsyscall: captured split-write bytes differed; frames reclaimed.";
            }
            Serial.WriteString("[vmsyscall] PASS: RX write=7, read=2+6, EOF=0, cross-page RW stack write=8, EBADF=-9, EFAULT=-14, empty=0, ENOSPC=-28, ENOSYS=-38, exit(0); MSRs restored and frames reclaimed.\n");
            return captured + "PASS vmsyscall: RX=7; read=2+6; EOF=0; stack-cross-page=8; badfd=-9; badptr=-14; empty=0; full=-28; unknown=-38; exit=0; boot state restored and frames reclaimed.";
        }
        if (execute)
        {
            Serial.WriteString("[vmring3] PASS: CPL3 frame and result 42 verified; boot state restored and private frames reclaimed.\n");
            return "PASS vmring3: ELF executed at CPL3; argc + 40 = 42; TSS/INT return, boot CR3 and IDTR restored, IPI acknowledged and frames reclaimed.";
        }
        return stackAddress == 0 ? "PASS vmroot: private CR3 entered, boot CR3 restored, LAPIC IPI acknowledged, private frames reclaimed." :
            "PASS vmelf: ELF entry bytes and initial argc verified through private CR3; boot CR3 restored, LAPIC IPI acknowledged, private frames reclaimed.";
    }

    private static string? CompleteRetirement(AddressSpaceLifetime lifetime, ulong generation, byte bootId,
        Func<bool> retire)
    {
        Serial.WriteString("[vmroot] Native root round trip verified; requesting LAPIC retirement IPI.\n");
        bool delivered = false;
        if (lifetime.TryGetInvalidationRequest(0, generation, out var request))
        {
            var pending = new PendingRequest(request, (byte)bootId);
            Volatile.Write(ref s_pending, pending);
            // Do not wait for an IPI while IRQs are masked or on another
            // CPU. The pinned baseline runs its scheduler on the BSP.
            if (LocalApic.GetId() == bootId && InternalCpu.InterruptsEnabled)
            {
                LocalApic.SendSelfIpi(RetirementVector);
                // Bounded TSC and iteration budget; a lost IPI must not
                // hang the shell (including if calibration is invalid).
                ulong start = X64CpuNative.ReadTsc();
                ulong budget = (ulong)Math.Max(1L, X64CpuOps.TscFrequency);
                for (int i = 0; i < 10_000_000; i++)
                {
                    if (Volatile.Read(ref pending._completed) != 0)
                    {
                        delivered = lifetime.TryDrainInvalidation(0, generation);
                        break;
                    }
                    if (X64CpuNative.ReadTsc() - start >= budget)
                    {
                        break;
                    }
                }
            }
            Volatile.Write(ref s_pending, null);
        }

        if (!delivered)
        {
            // Safe cleanup is possible even when the IPI was lost:
            // the only participant restored its original CR3 with
            // PCID disabled. Our private leaf is never global; borrowed
            // boot mappings remain identical in the restored root.
            // Do not report an IPI pass based on this fallback.
            lifetime.TryAcknowledgeInvalidation(0, generation);
            Serial.WriteString("[vmroot] LAPIC retirement IPI was not acknowledged.\n");
            return "CR3 restored, but LAPIC retirement IPI was not acknowledged.";
        }
        if (!retire())
        {
            return "retirement gate did not permit reclamation.";
        }
        Serial.WriteString("[vmroot] PASS: IPI acknowledged and private frames reclaimed.\n");
        return null;
    }

    private static bool EnsureHandler()
    {
        if (s_registered)
        {
            return InterruptManager.HasHandler(RetirementVector);
        }
        if (InterruptManager.HasHandler(RetirementVector))
        {
            return false;
        }
        InterruptManager.SetHandler(RetirementVector, HandleRetirement);
        s_registered = InterruptManager.HasHandler(RetirementVector);
        return s_registered;
    }

    // Actual IDT -> dispatch -> LAPIC EOI path. No allocator, mapping
    // writer lock, or lifetime thread-context lock is acquired here.
    private static void HandleRetirement(ref IRQContext context)
    {
        PendingRequest? pending = Volatile.Read(ref s_pending);
        if (pending is not null && LocalApic.GetId() == pending.ApicId &&
            DeviceMapper.TryCompleteLocalRetirement(pending.Request, 0))
        {
            Volatile.Write(ref pending._completed, 1);
        }
    }
}
