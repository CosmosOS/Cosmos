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
        string label = syscall ? "vmsyscall" : execute ? "vmring3" : "vmelf";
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
            if (template is null || !process.TryGetX64DiagnosticContext(out var table, out var context) ||
                table is null || !process.Lifetime.TryConfigureCpuTracking(1))
            {
                return "FAIL " + label + ": sealed ELF context or shared kernel root unavailable.";
            }
            Serial.WriteString(syscall ? "[vmsyscall] Running fixed write/unknown/exit SYSCALL ELF.\n" :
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

    // Explicit opt-in BSP-only installation. The old kernel selectors and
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
        Span<byte> output = stackalloc byte[15];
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
            return "FAIL " + label + ": CR3 restored, but LAPIC retirement IPI was not acknowledged.";
        }
        if (!retire())
        {
            return "FAIL " + label + ": retirement gate did not permit reclamation.";
        }
        Serial.WriteString("[vmroot] PASS: IPI acknowledged and private frames reclaimed.\n");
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
            Serial.WriteString("[vmsyscall] PASS: write returned 15, unsupported syscall returned -38, exit(0), MSRs restored and frames reclaimed.\n");
            return captured + "PASS vmsyscall: write=15; unknown=-38; exit=0; boot state restored and frames reclaimed.";
        }
        if (execute)
        {
            Serial.WriteString("[vmring3] PASS: CPL3 frame and result 42 verified; boot state restored and private frames reclaimed.\n");
            return "PASS vmring3: ELF executed at CPL3; argc + 40 = 42; TSS/INT return, boot CR3 and IDTR restored, IPI acknowledged and frames reclaimed.";
        }
        return stackAddress == 0 ? "PASS vmroot: private CR3 entered, boot CR3 restored, LAPIC IPI acknowledged, private frames reclaimed." :
            "PASS vmelf: ELF entry bytes and initial argc verified through private CR3; boot CR3 restored, LAPIC IPI acknowledged, private frames reclaimed.";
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
