.intel_syntax noprefix

.global _native_cpu_halt
.global _native_cpu_rdtsc
.global _native_cpu_disable_interrupts
.global _native_cpu_enable_interrupts
.global _native_cpu_save_irq_and_disable
.global _native_cpu_restore_irq
.global _native_cpu_read_irq_flags
.global _native_cpu_read_cr3
.global _native_cpu_read_cr4
.global _native_cpu_flush_process_tlb
.global _native_cpu_probe_process_root
.global _native_cpu_probe_elf_words
.global _native_cpu_read_user_entry_state
.global _native_cpu_user_entry_storage
.global _native_cpu_install_user_entry
.global _native_cpu_verify_user_entry
.global _native_cpu_run_elf_user_probe
.global _native_cpu_copy_syscall_output
.global _native_cpu_invlpg
.global _native_cpu_rdmsr
.global X86Base_CpuId
.global RhCpuIdEx

.text

_native_cpu_halt:
    hlt
    ret

// Disable interrupts (CLI)
_native_cpu_disable_interrupts:
    cli
    ret

// Enable interrupts (STI)
_native_cpu_enable_interrupts:
    sti
    ret

// Save RFLAGS and disable interrupts.
// Returns: previous RFLAGS in RAX (System V ABI).
_native_cpu_save_irq_and_disable:
    pushfq
    pop     rax
    cli
    ret

// Restore RFLAGS from first argument (RDI on System V ABI).
_native_cpu_restore_irq:
    push    rdi
    popfq
    ret

// Read RFLAGS without changing it: the interrupt state, with no window closed.
// Returns: RFLAGS in RAX.
_native_cpu_read_irq_flags:
    pushfq
    pop     rax
    ret

// Read Time Stamp Counter
// Returns: 64-bit TSC value in RAX
_native_cpu_rdtsc:
    rdtsc                   // EDX:EAX = timestamp counter
    shl     rdx, 32         // Shift high 32 bits to upper half of RDX
    or      rax, rdx        // Combine into RAX (return value)
    ret

// Read CR3 (page-table root physical address plus control flags).
// Returns: CR3 in RAX.
_native_cpu_read_cr3:
    mov     rax, cr3
    ret

// Read CR4 (paging mode and control flags).
_native_cpu_read_cr4:
    mov     rax, cr4
    ret

// Restricted Ring-0 root round trip, not a process launch.
// RDI: expected boot-root physical, RSI: validated private root physical.
// Return 1 only after reading back the private CR3 and restoring the exact
// original CR3. Return refusal codes 2..8 only without switching or after exact restoration. No data accesses,
// calls, stack operations or interrupt enable between the two CR3 writes.
_native_cpu_probe_process_root:
    pushfq
    pop     rax
    test    rax, 0x200
    jnz     .Lprobe_irq
    mov     rax, cr4
    test    rax, 0x21000
    jnz     .Lprobe_mode
    movabs  rdx, 0xffff800000000000
    cmp     rsp, rdx
    jb      .Lprobe_stack
    lea     rcx, [rip + .Lprobe_switch]
    cmp     rcx, rdx
    jb      .Lprobe_code
    movabs  rdx, 0x000ffffffffFF000
    test    rsi, rsi
    jz      .Lprobe_address
    mov     rcx, rsi
    and     rcx, rdx
    cmp     rcx, rsi
    jne     .Lprobe_address
    cmp     rsi, rdi
    je      .Lprobe_address
    mov     rax, cr3
    mov     rcx, rax
    and     rcx, rdx
    cmp     rcx, rdi
    jne     .Lprobe_boot
.Lprobe_switch:
    mov     cr3, rsi
    mov     rcx, cr3
    mov     cr3, rax
    mov     rdx, cr3
    cmp     rdx, rax
    jne     .Lprobe_restore_failed
    cmp     rcx, rsi
    jne     .Lprobe_readback
    mov     eax, 1
    ret
.Lprobe_irq:
    mov     eax, 2
    ret
.Lprobe_mode:
    mov     eax, 3
    ret
.Lprobe_stack:
    mov     eax, 4
    ret
.Lprobe_code:
    mov     eax, 5
    ret
.Lprobe_address:
    mov     eax, 6
    ret
.Lprobe_boot:
    mov     eax, 7
    ret
.Lprobe_readback:
    mov     eax, 8
    ret
.Lprobe_restore_failed:
    // Never resume managed execution or free frames on an unknown root.
    cli
.Lprobe_halt:
    hlt
    jmp     .Lprobe_halt

// Read two prevalidated 8-byte words through the actual ELF root.
// SysV: RDI boot root, RSI private root, RDX entry, RCX initial SP,
// R8 expected entry word, R9 expected argc. No instruction execution from
// user pages, no stack access while private CR3 is active. Refuse SMAP/AC
// rather than changing supervisor-access policy. All returns restore CR3.
_native_cpu_probe_elf_words:
    pushfq
    pop     rax
    test    eax, 0x40200
    jnz     .Lelf_irq
    mov     rax, cr4
    test    eax, 0x221000
    jnz     .Lelf_mode
    movabs  r10, 0xffff800000000000
    cmp     rsp, r10
    jb      .Lelf_stack
    lea     r11, [rip + .Lelf_switch]
    cmp     r11, r10
    jb      .Lelf_code
    movabs  r10, 0x00007ffffffffff8
    cmp     rdx, 0x1000
    jb      .Lelf_address
    cmp     rcx, 0x1000
    jb      .Lelf_address
    cmp     rdx, r10
    ja      .Lelf_address
    cmp     rcx, r10
    ja      .Lelf_address
    mov     r11, rdx
    and     r11d, 0xfff
    cmp     r11d, 0xff8
    ja      .Lelf_address
    mov     r11, rcx
    and     r11d, 0xfff
    cmp     r11d, 0xff8
    ja      .Lelf_address
    movabs  r10, 0x000ffffffffFF000
    test    rsi, rsi
    jz      .Lelf_physical
    mov     r11, rsi
    and     r11, r10
    cmp     r11, rsi
    jne     .Lelf_physical
    cmp     rsi, rdi
    je      .Lelf_physical
    mov     rax, cr3
    mov     r11, rax
    and     r11, r10
    cmp     r11, rdi
    jne     .Lelf_boot
    mov     rdi, rax
    // Evict even stale global translations for the two addresses before use.
    invlpg  [rdx]
    invlpg  [rcx]
.Lelf_switch:
    mov     cr3, rsi
    mov     rax, cr3
    cmp     rax, rsi
    jne     .Lelf_readback
    mov     r10, [rdx]
    mov     r11, [rcx]
    mov     cr3, rdi
    mov     rax, cr3
    cmp     rax, rdi
    jne     .Lelf_halt
    cmp     r10, r8
    jne     .Lelf_bad_entry
    cmp     r11, r9
    jne     .Lelf_bad_argc
    mov     eax, 1
    ret
.Lelf_readback:
    mov     cr3, rdi
    mov     rax, cr3
    cmp     rax, rdi
    jne     .Lelf_halt
    mov     eax, 8
    ret
.Lelf_irq:
    mov     eax, 2
    ret
.Lelf_mode:
    mov     eax, 3
    ret
.Lelf_stack:
    mov     eax, 4
    ret
.Lelf_code:
    mov     eax, 5
    ret
.Lelf_physical:
    mov     eax, 6
    ret
.Lelf_boot:
    mov     eax, 7
    ret
.Lelf_bad_entry:
    mov     eax, 9
    ret
.Lelf_bad_argc:
    mov     eax, 10
    ret
.Lelf_address:
    mov     eax, 11
    ret
.Lelf_halt:
    cli
.Lelf_halt_loop:
    hlt
    jmp     .Lelf_halt_loop

// Flush local non-global translations after restoring the boot kernel root.
// RDI: expected kernel root physical address. Returns EAX=1 on success.
// Refuse PCID, five-level paging, unmasked interrupts or a different root.
// Process leaves are never global. Shared kernel/global shootdown is a
// separate operation and must not be acknowledged with this helper.
_native_cpu_flush_process_tlb:
    pushfq
    pop     rax
    test    rax, 0x200
    jnz     .flush_refused
    mov     rax, cr4
    test    rax, 0x21000
    jnz     .flush_refused
    test    rdi, rdi
    jz      .flush_refused
    mov     rax, cr3
    mov     rcx, rax
    movabs  rdx, 0x000ffffffffFF000
    and     rcx, rdx
    cmp     rcx, rdi
    jne     .flush_refused
    mov     cr3, rax
    mov     eax, 1
    ret
.flush_refused:
    xor     eax, eax
    ret

// Invalidate the TLB entry covering the virtual address in RDI.
_native_cpu_invlpg:
    invlpg  [rdi]
    ret

// Read the model-specific register whose index is in EDI.
// Returns: the 64-bit MSR value in RAX.
_native_cpu_rdmsr:
    mov     ecx, edi        // MSR index
    rdmsr                   // EDX:EAX = MSR (upper halves zeroed)
    shl     rdx, 32         // Shift high 32 bits to upper half of RDX
    or      rax, rdx        // Combine into RAX (return value)
    ret

// The helper behind System.Runtime.Intrinsics.X86.X86Base.CpuId: the QCall
// X86Base_CpuId of .NET 11, RhCpuIdEx in .NET 10.
// void X86Base_CpuId(int* cpuInfo /*RDI*/, int functionId /*ESI*/, int subFunctionId /*EDX*/)
// Mirrors dotnet/runtime nativeaot amd64 MiscStubs; RBX is callee-saved and
// clobbered by CPUID, so preserve it.
X86Base_CpuId:
RhCpuIdEx:
    push    rbx
    mov     r8, rdi         // cpuInfo out pointer (CPUID clobbers all four regs)
    mov     eax, esi        // leaf
    mov     ecx, edx        // subleaf
    cpuid
    mov     dword ptr [r8], eax
    mov     dword ptr [r8+4], ebx
    mov     dword ptr [r8+8], ecx
    mov     dword ptr [r8+12], edx
    pop     rbx
    ret

// Read CPU-local descriptor state; never install a GDT/IDT/TSS or execute
// IRET. RDI points to 13 writable qwords on the kernel stack. LAR/LSL
// validate selectors using hardware rather than dereferencing TSS memory.
// Save and restore flags so scanning cannot be preempted onto another CPU.
_native_cpu_read_user_entry_state:
    pushfq
    cli
    sub     rsp, 32
    sgdt    [rsp]
    sidt    [rsp+16]
    mov     rax, [rsp+2]
    mov     [rdi], rax
    movzx   eax, word ptr [rsp]
    mov     [rdi+8], rax
    mov     rax, [rsp+18]
    mov     [rdi+16], rax
    movzx   eax, word ptr [rsp+16]
    mov     [rdi+24], rax
    xor     eax, eax
    mov     ax, cs
    mov     [rdi+32], rax
    xor     eax, eax
    mov     ax, ss
    mov     [rdi+40], rax
    xor     eax, eax
    str     ax
    mov     [rdi+48], rax
    xor     r8d, r8d
    lar     r8d, eax
    jz      .Lentry_tss_ar
    xor     r8d, r8d
.Lentry_tss_ar:
    mov     [rdi+56], r8
    xor     r8d, r8d
    lsl     r8d, eax
    jz      .Lentry_tss_limit
    xor     r8d, r8d
.Lentry_tss_limit:
    mov     [rdi+64], r8
    xor     r8d, r8d
    mov     [rdi+72], r8
    mov     [rdi+80], r8
    mov     [rdi+88], r8
    mov     [rdi+96], r8
    movzx   ecx, word ptr [rsp]
    mov     edx, 8
.Lentry_scan:
    lea     eax, [rdx+7]
    cmp     eax, ecx
    ja      .Lentry_done
    // A 64-bit LDT, TSS or call gate consumes two GDT slots.
    // Do not interpret the high half of a system descriptor as user code.
    lar     r8d, edx
    jnz     .Lentry_user
    test    r8d, 0x1000
    jnz     .Lentry_user
    mov     r9d, r8d
    and     r9d, 0x0f00
    cmp     r9d, 0x0200
    je      .Lentry_skip_system
    cmp     r9d, 0x0900
    je      .Lentry_skip_system
    cmp     r9d, 0x0b00
    je      .Lentry_skip_system
    cmp     r9d, 0x0c00
    jne     .Lentry_user
.Lentry_skip_system:
    add     edx, 16
    jmp     .Lentry_scan
.Lentry_user:
    lea     eax, [rdx+3]
    lar     r8d, eax
    jnz     .Lentry_next
    mov     r9d, r8d
    and     r9d, 0x60fe00
    cmp     r9d, 0x20fa00
    jne     .Lentry_data
    cmp     qword ptr [rdi+72], 0
    jne     .Lentry_data
    mov     [rdi+72], rax
    mov     [rdi+80], r8
.Lentry_data:
    mov     r9d, r8d
    and     r9d, 0x20fe00
    cmp     r9d, 0xf200
    jne     .Lentry_next
    cmp     qword ptr [rdi+88], 0
    jne     .Lentry_next
    mov     [rdi+88], rax
    mov     [rdi+96], r8
.Lentry_next:
    cmp     qword ptr [rdi+72], 0
    je      .Lentry_advance
    cmp     qword ptr [rdi+88], 0
    jne     .Lentry_done
.Lentry_advance:
    add     edx, 8
    jmp     .Lentry_scan
.Lentry_done:
    add     rsp, 32
    popfq
    ret

// Permanently reserved BSP descriptor storage. These are deliberately not
// GC objects, not process frames and not reused when a process exits.
// No AP may load this GDT/TSS or use this stack.
_native_cpu_user_entry_storage:
    lea     rax, [rip + .Luser_gdt]
    mov     [rdi], rax
    lea     rax, [rip + .Luser_tss]
    mov     [rdi+8], rax
    lea     rax, [rip + .Luser_rsp0_base]
    mov     [rdi+16], rax
    lea     rax, [rip + .Luser_rsp0_top]
    mov     [rdi+24], rax
    ret

// RDI: read-user-entry state, RSI: validated 8-word descriptor plan.
// Caller holds a BSP-only IRQ-safe lock and has checked old TR has limit 0.
// Refuse before changing GDTR/TR on incompatible hardware, stale snapshots,
// or active IST gates. The original selectors and IDT are retained.
_native_cpu_install_user_entry:
    pushfq
    pop     rax
    test    eax, 0x600
    jnz     .Linstall_mode
    mov     rax, cr4
    test    eax, 0x801000
    jnz     .Linstall_mode
    mov     r10, rdi
    mov     r11, rsi
    sub     rsp, 32
    sgdt    [rsp]
    sidt    [rsp+16]
    mov     rax, [rsp+2]
    cmp     rax, [r10]
    jne     .Linstall_stale
    lea     r8, [rip + .Luser_gdt]
    cmp     rax, r8
    je      .Linstall_stale
    movzx   eax, word ptr [rsp]
    cmp     rax, [r10+8]
    jne     .Linstall_stale
    inc     eax
    cmp     eax, 4064
    ja      .Linstall_stale
    test    eax, 7
    jnz     .Linstall_stale
    cmp     rax, [r11]
    jne     .Linstall_stale
    lea     edx, [rax+16]
    cmp     rdx, [r11+40]
    jne     .Linstall_stale
    lea     edx, [rax+31]
    cmp     rdx, [r11+48]
    jne     .Linstall_stale
    xor     eax, eax
    mov     ax, cs
    cmp     rax, [r10+32]
    jne     .Linstall_stale
    xor     eax, eax
    mov     ax, ss
    cmp     rax, [r10+40]
    jne     .Linstall_stale
    xor     eax, eax
    str     ax
    cmp     rax, [r10+48]
    jne     .Linstall_stale
    lsl     edx, eax
    jnz     .Linstall_stale
    test    edx, edx
    jnz     .Linstall_stale
    mov     rax, [rsp+18]
    cmp     rax, [r10+16]
    jne     .Linstall_stale
    movzx   ecx, word ptr [rsp+16]
    cmp     rcx, [r10+24]
    jne     .Linstall_stale
    cmp     ecx, 4095
    jne     .Linstall_idt
    test    rax, rax
    jz      .Linstall_idt
    mov     ecx, 256
.Linstall_ist_scan:
    test    byte ptr [rax+4], 7
    jnz     .Linstall_ist
    add     rax, 16
    dec     ecx
    jnz     .Linstall_ist_scan
    lea     rax, [rip + .Luser_rsp0_top]
    cmp     rax, [r11+56]
    jne     .Linstall_stale

    // Preserve all old descriptors including the active kernel selectors.
    // REP MOVSB ends with RDI pointing at the append position.
    mov     rsi, [r10]
    lea     rdi, [rip + .Luser_gdt]
    mov     rcx, [r11]
    rep movsb
    mov     rax, [r11+8]
    stosq
    mov     rax, [r11+16]
    stosq
    mov     rax, [r11+24]
    stosq
    mov     rax, [r11+32]
    stosq

    // 104-byte long-mode TSS: RSP0 at byte 4, I/O bitmap offset at 102.
    // Bitmap starts beyond limit 103: all user port I/O denied at IOPL=0.
    lea     rdi, [rip + .Luser_tss]
    xor     eax, eax
    mov     ecx, 13
    rep stosq
    lea     rax, [rip + .Luser_rsp0_top]
    mov     [rip + .Luser_tss+4], rax
    mov     word ptr [rip + .Luser_tss+102], 104
    mov     rax, [r11+48]
    mov     word ptr [rsp], ax
    lea     rax, [rip + .Luser_gdt]
    mov     [rsp+2], rax
    // Only the BSP's GDTR/TR change. Existing CS/SS caches and IDT
    // selectors remain valid because the old entries are identical.
    lgdt    [rsp]
    mov     rax, [r11+40]
    ltr     ax

    // Commit boundary: do not return to managed code on inconsistent
    // hardware state. The new table and TSS have permanent storage.
    sgdt    [rsp]
    lea     rax, [rip + .Luser_gdt]
    cmp     [rsp+2], rax
    jne     .Linstall_halt
    movzx   eax, word ptr [rsp]
    cmp     rax, [r11+48]
    jne     .Linstall_halt
    xor     eax, eax
    str     ax
    cmp     rax, [r11+40]
    jne     .Linstall_halt
    lar     edx, eax
    jnz     .Linstall_halt
    and     edx, 0xff00
    cmp     edx, 0x8b00
    jne     .Linstall_halt
    lsl     edx, eax
    jnz     .Linstall_halt
    cmp     edx, 103
    jne     .Linstall_halt
    add     rsp, 32
    mov     eax, 1
    ret
.Linstall_stale:
    add     rsp, 32
    mov     eax, 3
    ret
.Linstall_idt:
    add     rsp, 32
    mov     eax, 4
    ret
.Linstall_ist:
    add     rsp, 32
    mov     eax, 5
    ret
.Linstall_mode:
    mov     eax, 2
    ret
.Linstall_halt:
    cli
    hlt
    jmp     .Linstall_halt

// Return 0 if the BSP is still using its original table, 1 if our table
// and TSS read back correctly, 2 if our table is active but inconsistent.
// RDI points to 6 qwords: GDT limit, TR, RSP0, IOPB, user CS, user SS.
_native_cpu_verify_user_entry:
    sub     rsp, 16
    sgdt    [rsp]
    lea     rax, [rip + .Luser_gdt]
    cmp     [rsp+2], rax
    jne     .Lverify_absent
    movzx   ecx, word ptr [rsp]
    cmp     ecx, 63
    jb      .Lverify_bad
    cmp     ecx, 4095
    ja      .Lverify_bad
    mov     edx, ecx
    and     edx, 7
    cmp     edx, 7
    jne     .Lverify_bad
    mov     [rdi], rcx
    xor     eax, eax
    str     ax
    lea     edx, [rcx-15]
    cmp     eax, edx
    jne     .Lverify_bad
    mov     [rdi+8], rax
    lar     edx, eax
    jnz     .Lverify_bad
    and     edx, 0xff00
    cmp     edx, 0x8b00
    jne     .Lverify_bad
    lsl     edx, eax
    jnz     .Lverify_bad
    cmp     edx, 103
    jne     .Lverify_bad
    // Check the loaded TSS descriptor still refers to our reserved TSS.
    lea     r8, [rip + .Luser_gdt]
    mov     r9, [r8+rax]
    mov     r10, r9
    shr     r10, 16
    and     r10d, 0xffffff
    shr     r9, 32
    and     r9d, 0xff000000
    or      r10, r9
    mov     r9d, [r8+rax+8]
    shl     r9, 32
    or      r10, r9
    lea     r9, [rip + .Luser_tss]
    cmp     r10, r9
    jne     .Lverify_bad
    mov     rax, [rip + .Luser_tss+4]
    lea     rdx, [rip + .Luser_rsp0_top]
    cmp     rax, rdx
    jne     .Lverify_bad
    mov     [rdi+16], rax
    movzx   eax, word ptr [rip + .Luser_tss+102]
    cmp     eax, 104
    jne     .Lverify_bad
    mov     [rdi+24], rax
    lea     eax, [rcx-23]
    or      eax, 3
    lar     edx, eax
    jnz     .Lverify_bad
    and     edx, 0x60fe00
    cmp     edx, 0x20fa00
    jne     .Lverify_bad
    mov     [rdi+32], rax
    lea     eax, [rcx-31]
    or      eax, 3
    lar     edx, eax
    jnz     .Lverify_bad
    and     edx, 0x20fe00
    cmp     edx, 0xf200
    jne     .Lverify_bad
    mov     [rdi+40], rax
    add     rsp, 16
    mov     eax, 1
    ret
.Lverify_bad:
    add     rsp, 16
    mov     eax, 2
    ret
.Lverify_absent:
    add     rsp, 16
    xor     eax, eax
    ret

.bss
.balign 4096
.Luser_gdt:
    .zero 4096
.balign 16
.Luser_tss:
    .zero 104
.balign 4096
.Luser_rsp0_base:
    .zero 16384
.Luser_rsp0_top:
.text

// Controlled BSP-only execution of the fixed eight-byte ELF probe.
// SysV arguments match ProbeElfWords. All returning paths either refuse
// before switching or restore CR3, CR4, segment bases, IDTR and kernel RSP.
// The temporary IDT is private to this CPU and is never published to HAL.
// No arbitrary user binaries or asynchronous scheduling are admitted.
_native_cpu_run_elf_user_probe:
    pushfq
    pop     rax
    test    eax, 0x40600
    jnz     .Luser_refuse_irq
    mov     rax, cr4
    test    eax, 0xe21000
    jnz     .Luser_refuse_mode
    movabs  rax, 0xffff800000000000
    cmp     rsp, rax
    jb      .Luser_refuse_stack
    lea     r10, [rip + .Luser_run_idt]
    cmp     r10, rax
    jb      .Luser_refuse_stack
    movabs  rax, 0x00007ffffffffff8
    cmp     rdx, 0x1000
    jb      .Luser_refuse_address
    cmp     rcx, 0x1000
    jb      .Luser_refuse_address
    cmp     rdx, rax
    ja      .Luser_refuse_address
    cmp     rcx, rax
    ja      .Luser_refuse_address
    test    cl, 15
    jnz     .Luser_refuse_address
    mov     rax, rdx
    and     eax, 0xfff
    cmp     eax, 0xff8
    ja      .Luser_refuse_address
    movabs  rax, 0xf2cd28c08324048b
    cmp     r8, rax
    je      .Luser_code_allowed
    movabs  rax, 0x0001bf00000001b8
    cmp     r8, rax
    jne     .Luser_refuse_code
    mov     eax, edx
    and     eax, 0xfff
    cmp     eax, 4096-83
    ja      .Luser_refuse_address
.Luser_code_allowed:
    cmp     r9, 2
    jne     .Luser_refuse_code
    movabs  rax, 0x000ffffffffff000
    test    rsi, rsi
    jz      .Luser_refuse_phys
    mov     r10, rsi
    and     r10, rax
    cmp     r10, rsi
    jne     .Luser_refuse_phys
    cmp     rdi, rsi
    je      .Luser_refuse_phys
    mov     r10, cr3
    and     r10, rax
    cmp     r10, rdi
    jne     .Luser_refuse_boot
    // Accept null or the current kernel data selector for FS/GS. More
    // complex segment/TLS policies require a general context switcher.
    xor     r10d, r10d
    mov     r10w, ss
    xor     eax, eax
    mov     ax, fs
    test    eax, eax
    jz      .Luser_check_gs
    cmp     eax, r10d
    jne     .Luser_refuse_segments
.Luser_check_gs:
    mov     ax, gs
    test    eax, eax
    jz      .Luser_segments_ok
    cmp     eax, r10d
    jne     .Luser_refuse_segments
.Luser_segments_ok:
    cmp     qword ptr [rip + .Luser_run_active], 0
    jne     .Luser_refuse_busy

    push    rbx
    push    rbp
    push    r12
    push    r13
    push    r14
    push    r15
    sub     rsp, 56
    mov     r12, rdi
    mov     r13, rsi
    mov     r14, rdx
    mov     r15, rcx
    mov     rbx, r8
    mov     rbp, r9
    mov     rdi, rsp
    call    _native_cpu_verify_user_entry
    cmp     eax, 1
    jne     .Luser_no_tss
    mov     qword ptr [rip + .Lsyscall_mode], 0
    mov     qword ptr [rip + .Lsyscall_phase], 0
    mov     qword ptr [rip + .Lsyscall_msr_active], 0
    movabs  rax, 0x0001bf00000001b8
    cmp     rbx, rax
    jne     .Lsyscall_mode_ready
    // CPUID extended SYSCALL feature, and STAR requires kernel SS=CS+8.
    push    rbx
    mov     eax, 0x80000000
    cpuid
    cmp     eax, 0x80000001
    jb      .Lsyscall_cpu_missing
    mov     eax, 0x80000001
    cpuid
    test    edx, 0x800
    jz      .Lsyscall_cpu_missing
    pop     rbx
    xor     eax, eax
    xor     edx, edx
    mov     ax, cs
    mov     dx, ss
    add     eax, 8
    cmp     eax, edx
    jne     .Lsyscall_no_support
    mov     qword ptr [rip + .Lsyscall_mode], 1
.Lsyscall_mode_ready:
    mov     rax, [rsp+32]
    mov     [rip + .Luser_run_cs], rax
    mov     rax, [rsp+40]
    mov     [rip + .Luser_run_ss], rax
    mov     rax, [rsp+16]
    mov     [rip + .Luser_run_rsp0], rax
    mov     [rip + .Luser_run_rip], r14
    mov     [rip + .Luser_run_usp], r15
    mov     [rip + .Luser_run_root], r13
    mov     [rip + .Luser_run_krsp], rsp
    mov     rax, cr3
    mov     [rip + .Luser_run_boot], rax
    mov     rax, cr4
    mov     [rip + .Luser_run_cr4], rax
    sidt    [rip + .Luser_run_old_idtr]
    xor     eax, eax
    mov     ax, cs
    mov     [rip + .Luser_run_kcs], rax
    mov     ax, ss
    mov     [rip + .Luser_run_kss], ax
    mov     ax, ds
    mov     [rip + .Luser_run_ds], ax
    mov     ax, es
    mov     [rip + .Luser_run_es], ax
    mov     ax, fs
    mov     [rip + .Luser_run_fssel], ax
    mov     ax, gs
    mov     [rip + .Luser_run_gssel], ax
    // Save FS/GS selectors and bases. Never expose kernel TLS bases to
    // the probe, and restore before returning to HAL.
    mov     ecx, 0xc0000100
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    mov     [rip + .Luser_run_fs], rax
    mov     ecx, 0xc0000101
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    mov     [rip + .Luser_run_gs], rax

    // All 256 gates initially fail-stop (no unacknowledged hardware IRQ
    // or NMI may be silently returned from). Install recoverable exception
    // gates only for synchronous faults from the known user context.
    // Exception vectors with a hardware error code get a separate stub.
    lea     rdi, [rip + .Luser_run_idt]
    mov     r12d, 256
.Luser_gate_loop:
    lea     rax, [rip + .Luser_failstop]
    mov     edx, 0x8e
    call    .Luser_write_gate
    add     rdi, 16
    dec     r12d
    jnz     .Luser_gate_loop
    lea     rax, [rip + .Luser_fault_noerr]
    lea     rdi, [rip + .Luser_run_idt]
    mov     r12d, 32
    xor     r11d, r11d
.Luser_exception_loop:
    cmp     r11d, 2
    je      .Luser_exception_next
    cmp     r11d, 8
    je      .Luser_exception_next
    cmp     r11d, 18
    je      .Luser_exception_next
    call    .Luser_write_gate
.Luser_exception_next:
    add     rdi, 16
    inc     r11d
    dec     r12d
    jnz     .Luser_exception_loop
    lea     rax, [rip + .Luser_fault_err]
    mov     edx, 0x8e
    lea     rdi, [rip + .Luser_run_idt+10*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+11*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+12*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+13*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+14*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+17*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+21*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+29*16]
    call    .Luser_write_gate
    lea     rdi, [rip + .Luser_run_idt+30*16]
    call    .Luser_write_gate
    lea     rax, [rip + .Luser_exit_gate]
    mov     edx, 0xee
    lea     rdi, [rip + .Luser_run_idt+0xf2*16]
    call    .Luser_write_gate
    mov     word ptr [rip + .Luser_run_new_idtr], 4095
    lea     rax, [rip + .Luser_run_idt]
    mov     [rip + .Luser_run_new_idtr+2], rax

    mov     qword ptr [rip + .Luser_run_active], 1
    lidt    [rip + .Luser_run_new_idtr]
    // Clear PGE while private root is active so stale global translations
    // cannot bypass the supervisor-only top-level borrowed mappings.
    mov     rax, cr4
    and     rax, -129
    mov     cr4, rax
    mov     cr3, r13
    mov     rax, cr3
    cmp     rax, r13
    jne     .Luser_bad_private
    cmp     [r14], rbx
    jne     .Luser_bad_code
    cmp     [r15], rbp
    jne     .Luser_bad_argc
    cmp     qword ptr [rip + .Lsyscall_mode], 1
    jne     .Lsyscall_entry_ready
    // Verify the COMPLETE immutable diagnostic program and message, within
    // the already verified RX page. Never admit arbitrary executable bytes.
    lea     rdi, [rip + .Lsyscall_fixture]
    mov     rsi, r14
    mov     ecx, 83
    repe cmpsb
    jne     .Luser_bad_code
    call    .Lsyscall_install_msrs
.Lsyscall_entry_ready:
    xor     eax, eax
    mov     fs, ax
    mov     gs, ax
    xor     edx, edx
    mov     ecx, 0xc0000100
    wrmsr
    mov     ecx, 0xc0000101
    wrmsr
    // IRETQ frame using only verified descriptors and lower addresses.
    push    qword ptr [rip + .Luser_run_ss]
    push    r15
    push    2
    push    qword ptr [rip + .Luser_run_cs]
    push    r14
    xor     eax, eax
    mov     ds, ax
    mov     es, ax
    xor     ebx, ebx
    xor     ecx, ecx
    xor     edx, edx
    xor     esi, esi
    xor     edi, edi
    xor     ebp, ebp
    xor     r8d, r8d
    xor     r9d, r9d
    xor     r10d, r10d
    xor     r11d, r11d
    xor     r12d, r12d
    xor     r13d, r13d
    xor     r14d, r14d
    xor     r15d, r15d
    iretq

// RAX handler address, EDX gate attributes, RDI gate address.
// Preserve input registers so the same error stub can populate several gates.
.Luser_write_gate:
    mov     [rdi], ax
    mov     r8w, [rip + .Luser_run_kcs]
    mov     [rdi+2], r8w
    mov     byte ptr [rdi+4], 0
    mov     [rdi+5], dl
    mov     r8, rax
    shr     r8, 16
    mov     [rdi+6], r8w
    shr     r8, 16
    mov     [rdi+8], r8d
    mov     dword ptr [rdi+12], 0
    ret

// Expected DPL3 INT 0xF2: CPU used TSS.RSP0, pushed the user privilege
// frame, and entered our DPL0 gate. Require exact frame and result.
.Luser_exit_gate:
    cld
    mov     r9d, eax
    call    .Luser_validate_frame
    mov     eax, 15
    cmp     qword ptr [rip + .Lsyscall_mode], 0
    jne     .Luser_restore
    mov     r10, [rip + .Luser_run_rip]
    add     r10, 8
    cmp     [rsp], r10
    jne     .Luser_restore
    mov     r10, [rip + .Luser_run_usp]
    cmp     [rsp+24], r10
    jne     .Luser_restore
    test    qword ptr [rsp+16], 0x3200
    jnz     .Luser_restore
    cmp     r9d, 42
    jne     .Luser_restore
    mov     eax, 1
    jmp     .Luser_restore

// A fault delivered from CPL3 can be contained by returning to the saved
// kernel stack/root with a failing status. A fault in our Ring-0 transition
// code is not recoverable by this experimental trampoline: fail-stop.
.Luser_fault_err:
    add     rsp, 8
.Luser_fault_noerr:
    cld
    call    .Luser_validate_frame
    mov     eax, 16
    jmp     .Luser_restore

// CALL adds 8 to the expected hardware frame location. Validate the complete
// CPL3 frame (hardware INT frame or SYSCALL RCX/R11-derived IRET frame)
// before trusting any control return.
.Luser_validate_frame:
    cmp     qword ptr [rip + .Luser_run_active], 1
    jne     .Luser_failstop
    mov     r11, [rip + .Luser_run_rsp0]
    sub     r11, 48
    cmp     rsp, r11
    jne     .Luser_failstop
    mov     r11, [rsp+16]
    cmp     r11, [rip + .Luser_run_cs]
    jne     .Luser_failstop
    mov     r11, [rsp+40]
    cmp     r11, [rip + .Luser_run_ss]
    jne     .Luser_failstop
    mov     r11, cr3
    cmp     r11, [rip + .Luser_run_root]
    jne     .Luser_failstop
    ret

.Luser_bad_private:
    mov     eax, 8
    jmp     .Luser_restore
.Luser_bad_code:
    mov     eax, 9
    jmp     .Luser_restore
.Luser_bad_argc:
    mov     eax, 10
.Luser_restore:
    cli
    cld
    mov     r9d, eax
    mov     rax, [rip + .Luser_run_boot]
    mov     cr3, rax
    mov     rdx, cr3
    cmp     rdx, rax
    jne     .Luser_failstop
    mov     rax, [rip + .Luser_run_cr4]
    mov     cr4, rax
    mov     rdx, cr4
    cmp     rdx, rax
    jne     .Luser_failstop
    cmp     qword ptr [rip + .Lsyscall_msr_active], 0
    je      .Lsyscall_msrs_restored
    // Still on known kernel/TSS stack, IRQ masked, before restoring TLS.
    call    .Lsyscall_restore_msrs
.Lsyscall_msrs_restored:
    mov     ax, [rip + .Luser_run_kss]
    mov     ss, ax
    mov     ax, [rip + .Luser_run_ds]
    mov     ds, ax
    mov     ax, [rip + .Luser_run_es]
    mov     es, ax
    mov     ax, [rip + .Luser_run_fssel]
    mov     fs, ax
    mov     ax, [rip + .Luser_run_gssel]
    mov     gs, ax
    mov     rax, [rip + .Luser_run_fs]
    mov     rdx, rax
    shr     rdx, 32
    mov     ecx, 0xc0000100
    wrmsr
    mov     rax, [rip + .Luser_run_gs]
    mov     rdx, rax
    shr     rdx, 32
    mov     ecx, 0xc0000101
    wrmsr
    mov     rsp, [rip + .Luser_run_krsp]
    lidt    [rip + .Luser_run_old_idtr]
    sidt    [rsp]
    mov     rax, [rsp+2]
    cmp     rax, [rip + .Luser_run_old_idtr+2]
    jne     .Luser_failstop
    movzx   eax, word ptr [rsp]
    cmp     ax, [rip + .Luser_run_old_idtr]
    jne     .Luser_failstop
    mov     qword ptr [rip + .Luser_run_active], 0
    mov     eax, r9d
    jmp     .Luser_epilogue
.Lsyscall_cpu_missing:
    pop     rbx
.Lsyscall_no_support:
    mov     eax, 17
    jmp     .Luser_epilogue
.Luser_no_tss:
    mov     eax, 12
.Luser_epilogue:
    add     rsp, 56
    pop     r15
    pop     r14
    pop     r13
    pop     r12
    pop     rbp
    pop     rbx
    ret
.Luser_refuse_irq:
    mov     eax, 2
    ret
.Luser_refuse_mode:
    mov     eax, 3
    ret
.Luser_refuse_stack:
    mov     eax, 4
    ret
.Luser_refuse_phys:
    mov     eax, 6
    ret
.Luser_refuse_boot:
    mov     eax, 7
    ret
.Luser_refuse_code:
    mov     eax, 9
    ret
.Luser_refuse_address:
    mov     eax, 11
    ret
.Luser_refuse_segments:
    mov     eax, 13
    ret
.Luser_refuse_busy:
    mov     eax, 14
    ret
.Luser_failstop:
    cli
    hlt
    jmp     .Luser_failstop

// Save, program and verify the four CPU-local syscall MSRs. Only executed
// for the fixed syscall image, with IRQs masked and private IDT installed.
.Lsyscall_install_msrs:
    mov     ecx, 0xc0000080
    lea     rdi, [rip + .Lsyscall_efer]
    call    .Lsyscall_read_msr
    mov     ecx, 0xc0000081
    lea     rdi, [rip + .Lsyscall_star]
    call    .Lsyscall_read_msr
    mov     ecx, 0xc0000082
    lea     rdi, [rip + .Lsyscall_lstar]
    call    .Lsyscall_read_msr
    mov     ecx, 0xc0000084
    lea     rdi, [rip + .Lsyscall_fmask]
    call    .Lsyscall_read_msr
    mov     qword ptr [rip + .Lsyscall_msr_active], 1
    // STAR bits 47:32 = kernel CS; bits 63:48 = user selector base.
    mov     edx, dword ptr [rip + .Luser_run_cs]
    sub     edx, 16
    and     edx, 0xfffc
    shl     edx, 16
    or      edx, dword ptr [rip + .Luser_run_kcs]
    xor     eax, eax
    mov     ecx, 0xc0000081
    mov     r8d, edx
    wrmsr
    rdmsr
    cmp     edx, r8d
    jne     .Luser_failstop
    test    eax, eax
    jnz     .Luser_failstop
    lea     rax, [rip + .Lsyscall_gate]
    mov     rdx, rax
    shr     rdx, 32
    mov     ecx, 0xc0000082
    wrmsr
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    lea     r8, [rip + .Lsyscall_gate]
    cmp     rax, r8
    jne     .Luser_failstop
    mov     eax, 0x54700
    xor     edx, edx
    mov     ecx, 0xc0000084
    wrmsr
    rdmsr
    cmp     eax, 0x54700
    jne     .Luser_failstop
    test    edx, edx
    jnz     .Luser_failstop
    mov     rax, [rip + .Lsyscall_efer]
    or      rax, 1
    mov     rdx, rax
    shr     rdx, 32
    mov     ecx, 0xc0000080
    mov     r8, rax
    wrmsr
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    cmp     rax, r8
    jne     .Luser_failstop
    ret

.Lsyscall_read_msr:
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    mov     [rdi], rax
    ret

// RDI -> saved value, ECX -> MSR. Readback must match before proceeding.
.Lsyscall_write_msr:
    mov     rax, [rdi]
    mov     rdx, rax
    shr     rdx, 32
    wrmsr
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    cmp     rax, [rdi]
    jne     .Luser_failstop
    ret

.Lsyscall_restore_msrs:
    mov     ecx, 0xc0000081
    lea     rdi, [rip + .Lsyscall_star]
    call    .Lsyscall_write_msr
    mov     ecx, 0xc0000082
    lea     rdi, [rip + .Lsyscall_lstar]
    call    .Lsyscall_write_msr
    mov     ecx, 0xc0000084
    lea     rdi, [rip + .Lsyscall_fmask]
    call    .Lsyscall_write_msr
    mov     ecx, 0xc0000080
    lea     rdi, [rip + .Lsyscall_efer]
    call    .Lsyscall_write_msr
    mov     qword ptr [rip + .Lsyscall_msr_active], 0
    ret

// SYSCALL does not switch stacks. Do not touch the user stack before
// replacing RSP. RCX/R11 contain the hardware return RIP/flags; save them
// in an IRETQ frame. User GPRs except RCX/R11/RAX are preserved.
.Lsyscall_gate:
    mov     [rip + .Lsyscall_usp], rsp
    mov     rsp, [rip + .Luser_run_rsp0]
    push    qword ptr [rip + .Luser_run_ss]
    push    qword ptr [rip + .Lsyscall_usp]
    push    r11
    push    qword ptr [rip + .Luser_run_cs]
    push    rcx
    cld
    call    .Luser_validate_frame
    cmp     qword ptr [rip + .Lsyscall_mode], 1
    jne     .Luser_failstop
    cmp     qword ptr [rip + .Lsyscall_msr_active], 1
    jne     .Luser_failstop
    xor     ecx, ecx
    mov     cx, cs
    cmp     rcx, [rip + .Luser_run_kcs]
    jne     .Luser_failstop
    mov     rcx, [rip + .Luser_run_usp]
    cmp     [rsp+24], rcx
    jne     .Lsyscall_bad
    test    qword ptr [rsp+16], 0x3200
    jnz     .Lsyscall_bad
    mov     r11, [rip + .Luser_run_rip]
    cmp     qword ptr [rip + .Lsyscall_phase], 0
    je      .Lsyscall_write
    cmp     qword ptr [rip + .Lsyscall_phase], 1
    je      .Lsyscall_unknown
    cmp     qword ptr [rip + .Lsyscall_phase], 2
    je      .Lsyscall_exit
    jmp     .Lsyscall_bad

.Lsyscall_write:
    cmp     rax, 1
    jne     .Lsyscall_bad
    lea     rcx, [r11+0x18]
    cmp     [rsp], rcx
    jne     .Lsyscall_bad
    cmp     rdi, 1
    jne     .Lsyscall_bad
    cmp     rdx, 15
    jne     .Lsyscall_bad
    lea     rcx, [r11+0x44]
    cmp     rsi, rcx
    jne     .Lsyscall_bad
    // The range is the 15 bytes within the previously verified RX image.
    // Copy actual user bytes to permanent bounded staging, not a pointer.
    mov     rcx, [rsi]
    mov     [rip + .Lsyscall_output], rcx
    mov     ecx, [rsi+8]
    mov     [rip + .Lsyscall_output+8], ecx
    mov     cx, [rsi+12]
    mov     [rip + .Lsyscall_output+12], cx
    mov     cl, [rsi+14]
    mov     [rip + .Lsyscall_output+14], cl
    mov     qword ptr [rip + .Lsyscall_phase], 1
    mov     eax, 15
    jmp     .Lsyscall_return

.Lsyscall_unknown:
    cmp     rax, 0x7fffffff
    jne     .Lsyscall_bad
    lea     rcx, [r11+0x25]
    cmp     [rsp], rcx
    jne     .Lsyscall_bad
    mov     qword ptr [rip + .Lsyscall_phase], 2
    mov     rax, -38
    jmp     .Lsyscall_return

.Lsyscall_exit:
    cmp     rax, 60
    jne     .Lsyscall_bad
    lea     rcx, [r11+0x34]
    cmp     [rsp], rcx
    jne     .Lsyscall_bad
    test    rdi, rdi
    jne     .Lsyscall_bad
    mov     qword ptr [rip + .Lsyscall_phase], 3
    mov     eax, 1
    jmp     .Luser_restore

.Lsyscall_return:
    mov     rcx, [rsp]
    mov     r11, [rsp+16]
    iretq

.Lsyscall_bad:
    mov     eax, 18
    jmp     .Luser_restore

// Caller holds the same IRQ-safe mapper lock. Only successful complete
// write/unknown/exit sequence may publish the 15 captured bytes.
_native_cpu_copy_syscall_output:
    xor     eax, eax
    cmp     rsi, 15
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Luser_run_active], 0
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lsyscall_msr_active], 0
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lsyscall_phase], 3
    jne     .Lsyscall_copy_done
    mov     rcx, [rip + .Lsyscall_output]
    mov     [rdi], rcx
    mov     ecx, [rip + .Lsyscall_output+8]
    mov     [rdi+8], ecx
    mov     cx, [rip + .Lsyscall_output+12]
    mov     [rdi+12], cx
    mov     cl, [rip + .Lsyscall_output+14]
    mov     [rdi+14], cl
    mov     eax, 15
    mov     qword ptr [rip + .Lsyscall_phase], 0
.Lsyscall_copy_done:
    ret

// Bytes of the only authorized syscall probe. Must match the System fixture.
.Lsyscall_fixture:
    .byte 0xb8,0x01,0x00,0x00,0x00,0xbf,0x01,0x00,0x00,0x00,0x48,0x8d
    .byte 0x35,0x33,0x00,0x00,0x00,0xba,0x0f,0x00,0x00,0x00,0x0f,0x05
    .byte 0x48,0x83,0xf8,0x0f,0x75,0x18,0xb8,0xff,0xff,0xff,0x7f,0x0f
    .byte 0x05,0x48,0x83,0xf8,0xda,0x75,0x0b,0x31,0xff,0xb8,0x3c,0x00
    .byte 0x00,0x00,0x0f,0x05,0x0f,0x0b,0xbf,0x01,0x00,0x00,0x00,0xb8
    .byte 0x3c,0x00,0x00,0x00,0x0f,0x05,0x0f,0x0b,0x48,0x65,0x6c,0x6c
    .byte 0x6f,0x2c,0x20,0x43,0x6f,0x73,0x6d,0x6f,0x73,0x21,0x0a

.bss
.balign 4096
.Luser_run_idt:
    .zero 4096
.balign 8
.Luser_run_old_idtr: .zero 16
.Luser_run_new_idtr: .zero 16
.Luser_run_active: .zero 8
.Luser_run_cs: .zero 8
.Luser_run_ss: .zero 8
.Luser_run_rsp0: .zero 8
.Luser_run_usp: .zero 8
.Luser_run_rip: .zero 8
.Luser_run_root: .zero 8
.Luser_run_boot: .zero 8
.Luser_run_cr4: .zero 8
.Luser_run_krsp: .zero 8
.Luser_run_kcs: .zero 8
.Luser_run_kss: .zero 2
.Luser_run_ds: .zero 2
.Luser_run_es: .zero 2
.Luser_run_fssel: .zero 2
.Luser_run_gssel: .zero 2
.balign 8
.Luser_run_fs: .zero 8
.Luser_run_gs: .zero 8
.text

.bss
.balign 8
.Lsyscall_mode: .zero 8
.Lsyscall_phase: .zero 8
.Lsyscall_msr_active: .zero 8
.Lsyscall_usp: .zero 8
.Lsyscall_efer: .zero 8
.Lsyscall_star: .zero 8
.Lsyscall_lstar: .zero 8
.Lsyscall_fmask: .zero 8
.Lsyscall_output: .zero 16
.text
