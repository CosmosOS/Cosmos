// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.Intrinsics.X86;
using Cosmos.Kernel.Boot.Limine;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.X64.Bridge;
using SchedSpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.Core.X64.Cpu;

/// <summary>
/// Adds MMIO mappings into Limine's existing page tables on demand, the x64
/// counterpart of the ARM64 <c>DeviceMapper</c>. Limine's blanket map (base
/// revision 0) covers the low 4 GiB plus memory-map regions, so MMIO below
/// 4 GiB is already reachable through the HHDM — but 64-bit BARs relocated
/// above 4 GiB are in no memory-map region and their HHDM alias page-faults.
/// This class walks CR3's 4-level tables and inserts 2 MiB uncacheable
/// (PCD|PWT) mappings so <c>phys + HHDM offset</c> dereferences work for
/// any BAR placement. <see cref="EnsureMapped"/> leaves already-present
/// mappings untouched: the low 4 GiB keeps Limine's attributes (MTRRs make
/// QEMU/PC MMIO uncacheable there, and rewriting live Limine entries under
/// registers is not worth the risk). A block Limine mapped in 4 KiB pages
/// may be mapped only in part: Limine maps the boot framebuffer to its last
/// byte, so the block holding its end has a table with the framebuffer's
/// pages and nothing after them. The pages such a table leaves out are
/// mapped uncacheable too, and the ones it maps keep Limine's attributes.
/// <para>
/// A framebuffer block is mapped write-combining instead
/// (<see cref="EnsureWriteCombining"/>), through the PAT entry that holds
/// WC, so stores to it leave in bursts rather than one bus transaction
/// each. Such a block belongs to one framebuffer whole, so the mappings
/// already there are changed too, Limine's included: a 1 GiB page of the
/// low 4 GiB is first split into 2 MiB pages with its own attributes.
/// </para>
/// </summary>
public static unsafe class DeviceMapper
{
    private const ulong FlagPresent = 1UL << 0;
    private const ulong FlagWritable = 1UL << 1;
    private const ulong FlagWriteThrough = 1UL << 3;
    private const ulong FlagCacheDisable = 1UL << 4;
    private const ulong FlagPageSize = 1UL << 7;
    private const ulong FlagNoExecute = 1UL << 63;

    /// <summary>The PAT index's high bit in a 4 KiB page entry.</summary>
    private const ulong FlagSmallPat = 1UL << 7;
    /// <summary>The PAT index's high bit in a 2 MiB or 1 GiB page entry, where bit 7 is the page size.</summary>
    private const ulong FlagLargePat = 1UL << 12;
    /// <summary>The bits of a 4 KiB page entry that pick its PAT entry.</summary>
    private const ulong SmallCacheMask = FlagWriteThrough | FlagCacheDisable | FlagSmallPat;
    /// <summary>The bits of a 2 MiB page entry that pick its PAT entry.</summary>
    private const ulong LargeCacheMask = FlagWriteThrough | FlagCacheDisable | FlagLargePat;

    /// <summary>The <c>IA32_PAT</c> MSR: eight memory types, one per byte, picked by an entry's PAT, PCD and PWT bits.</summary>
    private const uint PatMsr = 0x277;
    /// <summary>The PAT's encoding of the write-combining memory type.</summary>
    private const ulong PatWriteCombining = 0x01;
    /// <summary>Mask of one PAT entry's memory type.</summary>
    private const ulong PatTypeMask = 0x07;
    /// <summary>Entries in the PAT.</summary>
    private const int PatEntries = 8;
    /// <summary>Bits per PAT entry.</summary>
    private const int PatEntryBits = 8;
    /// <summary>The bit of a PAT index an entry's PWT sets.</summary>
    private const int PatIndexWriteThrough = 1;
    /// <summary>The bit of a PAT index an entry's PCD sets.</summary>
    private const int PatIndexCacheDisable = 2;
    /// <summary>The bit of a PAT index an entry's PAT bit sets.</summary>
    private const int PatIndexPat = 4;
    /// <summary><see cref="s_writeCombiningIndex"/> before the PAT was read.</summary>
    private const int PatUnread = -2;
    /// <summary><see cref="s_writeCombiningIndex"/> when no PAT entry holds write-combining.</summary>
    private const int PatWithoutWriteCombining = -1;

    // Physical-address field of a table entry (bits 51:12).
    private const ulong AddrMask = 0x000F_FFFF_FFFF_F000;
    // Physical-address field of a 1 GiB page entry (bits 51:30).
    private const ulong HugeAddrMask = 0x000F_FFFF_C000_0000;
    // 2 MiB alignment of a physical address (low 21 bits cleared).
    private const ulong Align2MiB = 0xFFFF_FFFF_FFE0_0000;
    /// <summary>Bytes a 2 MiB page entry maps.</summary>
    private const ulong LargePageSize = 0x20_0000;

    /// <summary>Right shift extracting the PML4 index from a virtual address (bits 47:39).</summary>
    private const int Pml4Shift = 39;
    /// <summary>Right shift extracting the PDPT index from a virtual address (bits 38:30).</summary>
    private const int PdptShift = 30;
    /// <summary>Right shift extracting the PD index from a virtual address (bits 29:21).</summary>
    private const int PdShift = 21;
    /// <summary>Mask isolating a 9-bit page-table index (512 entries per table).</summary>
    private const ulong TableIndexMask = 0x1FF;
    /// <summary>Entries in one page table.</summary>
    private const int TableEntries = 512;
    /// <summary>Bytes in one page a page table maps.</summary>
    private const ulong SmallPageSize = 0x1000;

    /// <summary>
    /// Serializes page-table walks and edits. Without it, two threads
    /// mapping blocks under the same empty PML4 or PDPT slot can each
    /// allocate a table and link it: the second link overwrites the first,
    /// and the mappings made through the first table vanish with it.
    /// IRQ-safe so a preemption never parks a holder mid-edit while another
    /// thread spins on it. Lock order: this lock may take the
    /// <see cref="PageAllocator"/> lock beneath it (table allocation), never
    /// the reverse, and nothing under it may call <see cref="EnsureMapped"/>
    /// or <see cref="EnsureWriteCombining"/> again: the lock is not reentrant.
    /// </summary>
    private static SchedSpinLock s_lock;

    // Boot kernel root, recorded before process preparation is enabled.
    // Until the Pager guarantees upper-half coherence, MMIO edits from
    // another root are refused rather than modifying a private PML4.
    private static ulong s_kernelRoot;
    // Once published, every upper slot points at a permanent kernel PDPT.
    // Never reset this snapshot or replace a published branch.
    private static ulong[]? s_sharedKernelEntries;

    /// <summary>The PAT entry holding write-combining, <see cref="PatWithoutWriteCombining"/> when none does, or <see cref="PatUnread"/>. Read under <see cref="s_lock"/>.</summary>
    private static int s_writeCombiningIndex = PatUnread;

    /// <summary>
    /// Ensures the 2 MiB block containing <paramref name="physBase"/> is
    /// mapped at (phys + HHDM offset). No-op when the block is already
    /// mapped (in particular the whole Limine-covered low 4 GiB). Safe to
    /// call multiple times and from concurrent threads.
    /// </summary>
    /// <returns>
    /// True when the block is mapped on return, whether this call installed
    /// the mapping or found one; false when there is no HHDM or a page-table
    /// allocation failed.
    /// </returns>
    public static bool EnsureMapped(ulong physBase)
    {
        return EnsureBlockMapped(physBase, writeCombining: false);
    }

    /// <summary>
    /// Ensures the 2 MiB block containing <paramref name="physBase"/> is
    /// mapped at (phys + HHDM offset) write-combining, for a framebuffer:
    /// a new mapping is installed so, and the mappings already there are
    /// changed to it, a 1 GiB page being split first. The whole block must
    /// belong to the framebuffer, since registers in it would lose their
    /// ordering. Mapped uncacheable, as <see cref="EnsureMapped"/>
    /// maps it, when no PAT entry holds write-combining (logged once). Safe
    /// to call multiple times and from concurrent threads.
    /// </summary>
    /// <returns>
    /// True when the block is mapped on return; false when there is no HHDM
    /// or a page-table allocation failed.
    /// </returns>
    public static bool EnsureWriteCombining(ulong physBase)
    {
        return EnsureBlockMapped(physBase, writeCombining: true);
    }

    // Called during platform initialization, before private roots exist.
    // The identity is never changed by later calls or process preparation.
    internal static void InitializeKernelRoot()
    {
        using (s_lock.AcquireIrqSafe())
        {
            if (s_kernelRoot == 0 && (X64CpuNative.ReadCr4() & (1UL << 12)) == 0)
            {
                Volatile.Write(ref s_kernelRoot, X64CpuNative.ReadCr3() & AddrMask);
            }
        }
    }

    // Before producing the first process template, permanently populate
    // missing upper slots. Subsequent captures verify the same topology.
    // Managed allocations occur outside the IRQ-safe writer lock.
    internal static X64KernelRootTemplate? CaptureKernelRoot()
    {
        if (Limine.HHDM.Response == null || !X86Base.IsSupported)
        {
            return null;
        }
        const int extendedLeaf = unchecked((int)0x80000000);
        const int addressLeaf = unchecked((int)0x80000008);
        if (unchecked((uint)X86Base.CpuId(extendedLeaf, 0).Eax) < 0x80000008U)
        {
            return null;
        }
        int physicalBits = X86Base.CpuId(addressLeaf, 0).Eax & 0xff;
        if (physicalBits is < 32 or > 52)
        {
            return null;
        }
        ulong mask = ((1UL << physicalBits) - 1) & AddrMask;
        ulong hhdm = Limine.HHDM.Response->Offset;
        var entries = new ulong[X64KernelRootTemplate.UpperEntries];
        Func<ulong, ulong> allocate = AllocateSharedKernelBranch;

        ulong root;
        using (s_lock.AcquireIrqSafe())
        {
            // Reject five-level paging and NX disabled before interpreting
            // the root. The current CR3 itself is never modified.
            if ((X64CpuNative.ReadCr4() & (1UL << 12)) != 0 ||
                (X64CpuNative.ReadMsr(0xC0000080) & (1UL << 11)) == 0)
            {
                return null;
            }
            root = s_kernelRoot;
            if (root == 0 || (root & ~mask) != 0 || hhdm < AddressSpace.KernelSpaceStart ||
                root > ulong.MaxValue - hhdm)
            {
                return null;
            }
            // Only the boot root may establish the shared topology.
            if ((X64CpuNative.ReadCr3() & AddrMask) != root)
            {
                return null;
            }
            ulong* pml4 = (ulong*)(root + hhdm);
            var upper = new Span<ulong>(pml4 + X64KernelRootTemplate.UpperEntries, entries.Length);
            if (s_sharedKernelEntries is null)
            {
                if (!X64SharedKernelMappings.TryComplete(upper, root, hhdm, physicalBits, allocate))
                {
                    return null;
                }
                upper.CopyTo(entries);
                s_sharedKernelEntries = entries;
            }
            else
            {
                if (!X64SharedKernelMappings.Matches(s_sharedKernelEntries, upper))
                {
                    return null;
                }
                upper.CopyTo(entries);
            }
        }
        return X64KernelRootTemplate.Create(root, hhdm, physicalBits, entries);
    }

    // PageDirectory frames are owned by the kernel, never by a user root.
    // DeviceMapper never reclaims a published branch.
    private static ulong AllocateSharedKernelBranch(ulong mask)
    {
        void* page = PageAllocator.AllocPages(PageType.PageDirectory, 1, zero: true);
        if (page == null)
        {
            return 0;
        }
        ulong physical = PageAllocator.VirtualToPhysical((ulong)page);
        if (physical == 0 || physical == s_kernelRoot || (physical & ~mask) != 0)
        {
            PageAllocator.Free(page);
            return 0;
        }
        return physical;
    }

    // Read the boot root while holding the existing writer lock. Select an
    // empty lower slot now, and revalidate it before the native round trip.
    internal static bool TrySelectProbeAddress(X64KernelRootTemplate template, out ulong address)
    {
        address = 0;
        if (Limine.HHDM.Response == null)
        {
            return false;
        }
        ulong hhdm = Limine.HHDM.Response->Offset;
        using (s_lock.AcquireIrqSafe())
        {
            ulong root = s_kernelRoot;
            if (root == 0 || root != template.SourceRoot || hhdm < AddressSpace.KernelSpaceStart ||
                root > ulong.MaxValue - hhdm || (X64CpuNative.ReadCr3() & AddrMask) != root ||
                (X64CpuNative.ReadCr4() & (1UL << 12)) != 0)
            {
                return false;
            }
            var lower = new ReadOnlySpan<ulong>((ulong*)(root + hhdm), X64KernelRootTemplate.UpperEntries);
            return X64SharedKernelMappings.TryFindDiagnosticAddress(lower, out address);
        }
    }

    // Restricted diagnostic. Preserve every boot lower branch
    // in the temporary private root, apart from the separately owned slot
    // that was empty on the boot root. Keep the IRQ-safe writer lock until
    // native restoration and detachment. For controlled user execution the
    // borrowed branches are supervisor-only, and native code flushes globals.
    // Return null on success; constant failure strings require no allocation
    // under the lock. A non-returning native restoration failure never frees
    // the root or its pages.
    internal static string? ProbePrivateRoot(X64InactiveProcessPageTable table,
        X64KernelRootTemplate template, byte bootApicId, ulong probeAddress,
        ulong stackAddress = 0, ulong expectedCode = 0, ulong expectedArgc = 0,
        bool execute = false, Span<byte> syscallOutput = default) =>
        ProbePrivateRoot(table, template, bootApicId, probeAddress, stackAddress,
            expectedCode, expectedArgc, execute, syscallOutput, null);

    // Only the persistent native execution path needs an unsafe context.
    // Preserve the original pointer-free overload for all existing callers.
    internal static string? ProbePrivateRoot(X64InactiveProcessPageTable table,
        X64KernelRootTemplate template, byte bootApicId, ulong probeAddress,
        ulong stackAddress, ulong expectedCode, ulong expectedArgc, bool execute,
        Span<byte> syscallOutput, ulong* budgetContext)
    {
        if (Limine.HHDM.Response == null || !LocalApic.IsInitialized)
        {
            return "HHDM or LAPIC unavailable";
        }
        ulong hhdm = Limine.HHDM.Response->Offset;
        using (s_lock.AcquireIrqSafe())
        {
            ulong root = s_kernelRoot;
            if (root == 0 || root != template.SourceRoot || hhdm < AddressSpace.KernelSpaceStart ||
                root > ulong.MaxValue - hhdm || s_sharedKernelEntries is null)
            {
                return "boot-root identity or shared mappings unavailable";
            }
            if (LocalApic.GetId() != bootApicId)
            {
                return "not running on the recorded boot CPU";
            }
            if ((X64CpuNative.ReadCr3() & AddrMask) != root)
            {
                return "current CR3 differs from recorded boot root";
            }
            ulong cr4 = X64CpuNative.ReadCr4();
            if ((cr4 & (1UL << 12)) != 0)
            {
                return "five-level paging is enabled";
            }
            if ((cr4 & (1UL << 17)) != 0)
            {
                return "PCID is enabled";
            }
            if (stackAddress != 0 && (cr4 & (1UL << 21)) != 0)
            {
                return "SMAP is enabled; ELF word probe requires supervisor access";
            }
            if ((X64CpuNative.ReadMsr(0xC0000080) & (1UL << 11)) == 0)
            {
                return "NXE is disabled";
            }
            ulong* pml4 = (ulong*)(root + hhdm);
            var lower = new ReadOnlySpan<ulong>(pml4, X64KernelRootTemplate.UpperEntries);
            var upper = new ReadOnlySpan<ulong>(pml4 + X64KernelRootTemplate.UpperEntries,
                X64KernelRootTemplate.UpperEntries);
            if (!X64SharedKernelMappings.Matches(s_sharedKernelEntries, upper))
            {
                return "boot upper PML4 topology changed";
            }
            if (!table.TryGetDiagnosticRoot(template, root, upper, out ulong processRoot))
            {
                return "private PML4 validation failed";
            }
            if (expectedCode == 0x0000002504FF4864UL)
            {
                ulong tls = (probeAddress & ~0xfffUL) + 4096;
                const ulong tlsFlags = (1UL << 63) | 7UL; // NX, user, writable, present
                if (budgetContext == null || !execute ||
                    !table.TryGetLeafEntry(tls, out ulong tlsLeaf) ||
                    (tlsLeaf & tlsFlags) != tlsFlags || (tlsLeaf & AddrMask) == 0 ||
                    !table.TryGetLeafEntry(probeAddress & ~0xfffUL, out ulong codeLeaf) ||
                    (tlsLeaf & AddrMask) == (codeLeaf & AddrMask) ||
                    !table.TryGetLeafEntry(stackAddress & ~0xfffUL, out ulong stackLeaf) ||
                    (tlsLeaf & AddrMask) == (stackLeaf & AddrMask) ||
                    !table.TryGetLeafEntry((stackAddress & ~0xfffUL) - 4096, out ulong lowerStackLeaf) ||
                    (tlsLeaf & AddrMask) == (lowerStackLeaf & AddrMask))
                {
                    return "persistent process TLS mapping is not a distinct RW/NX user page";
                }
            }
            if (!table.TryBorrowDiagnosticLower(lower, probeAddress & ~0xfffUL, supervisorOnly: execute))
            {
                return "boot lower PML4 cannot be borrowed safely or probe slot is occupied";
            }
            // Every native return means either no switch or verified restore.
            uint result = budgetContext != null ?
                X64CpuNative.ResumeElfBudget(root, processRoot, probeAddress, stackAddress, expectedCode, expectedArgc, budgetContext) : execute ?
                X64CpuNative.RunElfUserProbe(root, processRoot, probeAddress, stackAddress, expectedCode, expectedArgc) :
                stackAddress == 0 ? X64CpuNative.ProbeProcessRoot(root, processRoot) :
                X64CpuNative.ProbeElfWords(root, processRoot, probeAddress, stackAddress, expectedCode, expectedArgc);
            table.DetachDiagnosticLower();
            if (result == 1 && !syscallOutput.IsEmpty)
            {
                fixed (byte* destination = syscallOutput)
                {
                    if (X64CpuNative.CopySyscallOutput(destination, (ulong)syscallOutput.Length) != (uint)syscallOutput.Length)
                    {
                        result = 19;
                    }
                }
            }
            return result switch
            {
                1 => null,
                2 => "native check: interrupts enabled or alignment-check flag set",
                3 => "native check: incompatible CR4",
                4 => "native check: stack not in higher half",
                5 => "native check: probe code not in higher half",
                6 => "native check: invalid private physical CR3",
                7 => "native check: boot CR3 changed",
                8 => "native check: private CR3 readback differed; boot CR3 restored",
                9 => "ELF entry bytes did not match; boot CR3 restored",
                10 => "ELF initial argc did not match; boot CR3 restored",
                11 => "native check: unsafe diagnostic word address",
                12 => "BSP GDT/TSS not installed; run vmring3setup first",
                13 => "native check: unsupported FS or GS selector",
                14 => "native user execution already active",
                15 => "Ring 3 exit frame or computed result differed",
                16 => "user exception contained; boot CPU state restored",
                17 => "SYSCALL unavailable or kernel selectors incompatible with STAR",
                18 => "syscall return frame, fixture result or exit status differed; boot state restored",
                19 => "syscall output capture missing after return",
                20 => "debug stepping refused: hardware breakpoints active",
                21 => "persistent FP/SSE context refused: FPU disabled or buffer not aligned",
                22 => "persistent XSAVE context refused: unsupported CPU feature policy, enabled state, image size or changed configuration",
                23 => "persistent TLS admission refused: missing or invalid supervisor context",
                24 => "persistent TLS entry refused: full immutable instruction sequence differed; boot state restored",
                25 => "persistent TLS entry refused: initial or saved TLS memory state differed; boot state restored",
                26 => "persistent TLS capture refused: FS/GS bases or hardware counters differed; boot state restored",
                _ => "native check: unexpected status"
            };
        }
    }

    // Future SMP IPI adapter: caller supplies the actual dense CPU index
    // and guarantees IRQs are masked. The native helper checks CR3 and
    // rejects PCID/LA57. No mapping lock is taken in interrupt context.
    // Only process (non-global) translations are covered by this flush.
    internal static bool TryCompleteLocalRetirement(AddressSpaceLifetime.InvalidationRequest request, int actualCpu)
    {
        ulong kernelRoot = Volatile.Read(ref s_kernelRoot);
        return kernelRoot != 0 && request.IsIssued && actualCpu == request.Cpu &&
            X64CpuNative.FlushProcessTlb(kernelRoot) != 0 && request.TryCompleteAfterFlush(actualCpu);
    }

    private static bool EnsureBlockMapped(ulong physBase, bool writeCombining)
    {
        if (Limine.HHDM.Response == null)
        {
            return false;
        }

        ulong hhdm = Limine.HHDM.Response->Offset;
        ulong alignedPhys = physBase & Align2MiB;
        if (hhdm < AddressSpace.KernelSpaceStart || alignedPhys > ulong.MaxValue - hhdm)
        {
            return false;
        }
        ulong virt = alignedPhys + hhdm;

        using (s_lock.AcquireIrqSafe())
        {
            int patIndex = writeCombining ? WriteCombiningIndex() : PatWithoutWriteCombining;
            return MapBlock(alignedPhys, virt, hhdm, patIndex);
        }
    }

    /// <summary>
    /// Walks CR3's tables to the PD slot covering <paramref name="virt"/>
    /// and installs a 2 MiB mapping there when nothing maps it yet, or fills
    /// in the pages a 4 KiB table there leaves out: uncacheable, or through
    /// PAT entry <paramref name="patIndex"/> when it names one (0 to 7), in
    /// which case the mappings already there take it too. Caller holds
    /// <see cref="s_lock"/>.
    /// </summary>
    private static bool MapBlock(ulong alignedPhys, ulong virt, ulong hhdm, int patIndex)
    {
        // The tables themselves live in low RAM, which the HHDM covers.
        ulong currentRoot = X64CpuNative.ReadCr3() & AddrMask;
        if (s_kernelRoot != 0 && currentRoot != s_kernelRoot)
        {
            // Until the Pager coordinates remote invalidation, do not report
            // MMIO success or edit from a process context.
            return false;
        }
        ulong* pml4 = (ulong*)(currentRoot + hhdm);

        int pml4Index = (int)((virt >> Pml4Shift) & TableIndexMask);
        ulong* pdpt;
        if (s_sharedKernelEntries is not null)
        {
            // The topology is frozen. Never allocate a replacement top-level
            // branch or silently accept a changed entry.
            int sharedIndex = pml4Index - X64KernelRootTemplate.UpperEntries;
            if ((uint)sharedIndex >= (uint)s_sharedKernelEntries.Length ||
                !X64SharedKernelMappings.MatchesEntry(s_sharedKernelEntries[sharedIndex], pml4[pml4Index]))
            {
                return false;
            }
            pdpt = (ulong*)((pml4[pml4Index] & AddrMask) + hhdm);
        }
        else
        {
            pdpt = GetOrCreateTable(pml4, pml4Index, hhdm);
        }
        if (pdpt == null)
        {
            return false;
        }

        bool recache = patIndex >= 0;
        int pdptIndex = (int)((virt >> PdptShift) & TableIndexMask);
        ulong pdptEntry = pdpt[pdptIndex];
        if ((pdptEntry & FlagPresent) != 0 && (pdptEntry & FlagPageSize) != 0)
        {
            // 1 GiB page already covers this block (Limine's low-4-GiB map).
            if (!recache)
            {
                return true;
            }

            if (!SplitHugePage(pdpt, pdptIndex, virt))
            {
                return false;
            }
        }

        // The 1 GiB case returned or was split above, so null is an
        // allocation failure.
        ulong* pd = GetOrCreateTable(pdpt, pdptIndex, hhdm);
        if (pd == null)
        {
            return false;
        }

        int pdIndex = (int)((virt >> PdShift) & TableIndexMask);
        ulong pdEntry = pd[pdIndex];
        if ((pdEntry & FlagPresent) != 0)
        {
            // A 2 MiB page maps the whole block; a 4 KiB table may map only
            // part of it.
            if ((pdEntry & FlagPageSize) == 0)
            {
                FillTable((ulong*)((pdEntry & AddrMask) + hhdm), alignedPhys, virt, patIndex);
            }
            else if (recache)
            {
                pd[pdIndex] = (pdEntry & ~LargeCacheMask) | LargeCacheBits(patIndex);
                X64CpuNative.InvalidatePage(virt);
            }

            return true;
        }

        Serial.WriteString("[DeviceMapper] Mapping MMIO phys 0x");
        Serial.WriteHex(alignedPhys);
        Serial.WriteString(" -> virt 0x");
        Serial.WriteHex(virt);
        Serial.WriteString(recache ? " (2MiB, WC)\n" : " (2MiB, UC)\n");

        // Uncacheable (PCD|PWT -> PAT UC) and non-executable: device
        // registers must not be prefetched, combined, or fetched as code.
        // A framebuffer's block is write-combining instead.
        pd[pdIndex] = alignedPhys | FlagPresent | FlagWritable
                    | (recache ? LargeCacheBits(patIndex) : FlagCacheDisable | FlagWriteThrough)
                    | FlagPageSize | FlagNoExecute;
        X64CpuNative.InvalidatePage(virt);
        return true;
    }

    /// <summary>
    /// Maps the pages of the 4 KiB table <paramref name="table"/> that map
    /// nothing yet, uncacheable and non-executable like a 2 MiB block, and
    /// leaves the present ones alone; with a PAT entry in
    /// <paramref name="patIndex"/>, every page is mapped through it, the
    /// present ones too. The table maps the 2 MiB block at
    /// <paramref name="alignedPhys"/>, seen at <paramref name="virt"/>.
    /// Silent when the table was full. Caller holds <see cref="s_lock"/>.
    /// </summary>
    private static void FillTable(ulong* table, ulong alignedPhys, ulong virt, int patIndex)
    {
        bool recache = patIndex >= 0;
        ulong cacheBits = recache ? SmallCacheBits(patIndex) : FlagCacheDisable | FlagWriteThrough;
        int filled = 0;
        for (int i = 0; i < TableEntries; i++)
        {
            ulong offset = (ulong)i * SmallPageSize;
            if ((table[i] & FlagPresent) != 0)
            {
                if (recache)
                {
                    table[i] = (table[i] & ~SmallCacheMask) | cacheBits;
                    X64CpuNative.InvalidatePage(virt + offset);
                }

                continue;
            }

            table[i] = (alignedPhys + offset) | FlagPresent | FlagWritable
                     | cacheBits | FlagNoExecute;
            X64CpuNative.InvalidatePage(virt + offset);
            filled++;
        }

        if (filled == 0)
        {
            return;
        }

        Serial.WriteString("[DeviceMapper] Mapping MMIO phys 0x");
        Serial.WriteHex(alignedPhys);
        Serial.WriteString(" -> virt 0x");
        Serial.WriteHex(virt);
        Serial.WriteString(" (");
        Serial.WriteNumber(filled);
        Serial.WriteString(" of ");
        Serial.WriteNumber(TableEntries);
        Serial.WriteString(recache ? " 4KiB pages, WC)\n" : " 4KiB pages, UC)\n");
    }

    /// <summary>
    /// Replaces the 1 GiB page at <paramref name="pdpt"/>[<paramref name="index"/>]
    /// with a table of 2 MiB pages that map the same memory with the same
    /// attributes (a 2 MiB entry keeps its PAT bit where a 1 GiB entry
    /// does), so one block of it can then take other attributes. The old
    /// translation is invalidated before any block changes, as a page size
    /// change asks. Caller holds <see cref="s_lock"/>.
    /// </summary>
    /// <returns>False when the table could not be allocated; the 1 GiB page stays.</returns>
    private static bool SplitHugePage(ulong* pdpt, int index, ulong virt)
    {
        void* page = PageAllocator.AllocPages(PageType.PageDirectory, 1, zero: true);
        if (page == null)
        {
            Serial.WriteString("[DeviceMapper] ERROR: page-table allocation failed\n");
            return false;
        }

        ulong entry = pdpt[index];
        ulong phys = entry & HugeAddrMask;
        ulong flags = entry & ~HugeAddrMask;
        ulong* pd = (ulong*)page;
        for (int i = 0; i < TableEntries; i++)
        {
            pd[i] = (phys + (ulong)i * LargePageSize) | flags;
        }

        pdpt[index] = PageAllocator.VirtualToPhysical((ulong)page) | FlagPresent | FlagWritable;
        X64CpuNative.InvalidatePage(virt);

        Serial.WriteString("[DeviceMapper] Split the 1GiB page at phys 0x");
        Serial.WriteHex(phys);
        Serial.WriteString(" into 2MiB pages\n");
        return true;
    }

    /// <summary>
    /// The PAT entry that holds write-combining, read from <c>IA32_PAT</c>
    /// once; Limine's protocol puts it at 5. <see cref="PatWithoutWriteCombining"/>
    /// when no entry holds it, logged once. Caller holds <see cref="s_lock"/>.
    /// </summary>
    private static int WriteCombiningIndex()
    {
        if (s_writeCombiningIndex != PatUnread)
        {
            return s_writeCombiningIndex;
        }

        ulong pat = X64CpuNative.ReadMsr(PatMsr);
        s_writeCombiningIndex = PatWithoutWriteCombining;
        for (int i = 0; i < PatEntries; i++)
        {
            if (((pat >> (i * PatEntryBits)) & PatTypeMask) == PatWriteCombining)
            {
                s_writeCombiningIndex = i;
                break;
            }
        }

        if (s_writeCombiningIndex == PatWithoutWriteCombining)
        {
            Serial.WriteString("[DeviceMapper] No PAT entry holds write-combining (IA32_PAT 0x");
            Serial.WriteHex(pat);
            Serial.WriteString("); framebuffers are mapped uncacheable\n");
        }

        return s_writeCombiningIndex;
    }

    /// <summary>The PWT, PCD and PAT bits of a 4 KiB page entry that pick PAT entry <paramref name="patIndex"/>.</summary>
    private static ulong SmallCacheBits(int patIndex)
    {
        return CacheBits(patIndex, FlagSmallPat);
    }

    /// <summary>The PWT, PCD and PAT bits of a 2 MiB page entry that pick PAT entry <paramref name="patIndex"/>.</summary>
    private static ulong LargeCacheBits(int patIndex)
    {
        return CacheBits(patIndex, FlagLargePat);
    }

    private static ulong CacheBits(int patIndex, ulong patFlag)
    {
        ulong bits = 0;
        if ((patIndex & PatIndexWriteThrough) != 0)
        {
            bits |= FlagWriteThrough;
        }

        if ((patIndex & PatIndexCacheDisable) != 0)
        {
            bits |= FlagCacheDisable;
        }

        if ((patIndex & PatIndexPat) != 0)
        {
            bits |= patFlag;
        }

        return bits;
    }

    /// <summary>
    /// Follows <paramref name="parent"/>[<paramref name="index"/>] to its
    /// child table, allocating and linking a zeroed one when the entry is
    /// not present. Returns null when the entry is a huge page (caller
    /// handles that as already-mapped) or the allocation fails. Caller
    /// holds <see cref="s_lock"/>.
    /// </summary>
    private static ulong* GetOrCreateTable(ulong* parent, int index, ulong hhdm)
    {
        ulong entry = parent[index];
        if ((entry & FlagPresent) != 0)
        {
            if ((entry & FlagPageSize) != 0)
            {
                return null;
            }

            return (ulong*)((entry & AddrMask) + hhdm);
        }

        void* page = PageAllocator.AllocPages(PageType.PageDirectory, 1, zero: true);
        if (page == null)
        {
            Serial.WriteString("[DeviceMapper] ERROR: page-table allocation failed\n");
            return null;
        }

        ulong tablePhys = PageAllocator.VirtualToPhysical((ulong)page);
        parent[index] = tablePhys | FlagPresent | FlagWritable;
        return (ulong*)page;
    }
}
