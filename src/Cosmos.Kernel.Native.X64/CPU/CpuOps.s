.intel_syntax noprefix

// Absolute constants declared before use for LLVM Intel syntax.
// The fixture-end assertions below prevent these from drifting.
.equ SYSCALL_FIXTURE_LENGTH, 528
.equ PRINT_CODE_LENGTH, 42
.equ PRINT_MAX_BYTES, 512
.equ BUDGET_CODE_WORD, 0x900b0ffbebc4ff49
// 22 integer words, 6 xstate metadata words, scope mode/old XCR0/restore flag, reserved, image.
// Additional eight words: FS/GS bases and counters, fresh-page marker, three reserved.
.equ BUDGET_FX_OFFSET, 320
.equ LOOP_CODE_WORD, 0x0000002504ff4864
.equ LOOP_CODE_LENGTH, 25
.equ BUDGET_FX_BYTES, 512
.equ BUDGET_XSTATE_BYTES, 4096
.equ BUDGET_XSTATE_MASK, 0xe7 // x87/SSE/AVX/opmask/ZMMhi/Hi16ZMM
.equ SCRIPT_CODE_WORD, 0x4353334700841f0f
.equ SCRIPT_DATA_OFFSET, 256
.equ SCRIPT_MAX_WRITES, 8
.equ SCRIPT_WRITE_LENGTH, 24
.equ SCRIPT_EXIT_LENGTH, 14
.equ SCRIPT_CAPTURE_BYTES, 515
.equ FAULT_CODE_LENGTH, 39
.equ FAULT_CODE_WORD, 0x753e801024748b48
.equ FAULT_PF_OFFSET, 30
.equ FAULT_UD_OFFSET, 34
.equ FAULT_GP_OFFSET, 36
.equ EXIT_CODE_LENGTH, 67
.equ EXIT_CODE_WORD, 0x31ff311024748b48
.equ ARGS_CODE_LENGTH, 107
.equ ARGS_MAX_COUNT, 8
.equ ARGS_CODE_WORD, 0x0001bd4124248b4c
.equ SYSCALL_FIXTURE_CODE_LENGTH, 513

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
.global _native_cpu_resume_elf_budget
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
// The seven-argument resume entry is internal to the serialized mapper.
_native_cpu_resume_elf_budget:
    mov     r10, [rsp+8]
    mov     [rip + .Lbudget_context], r10
    jmp     .Luser_run_common
_native_cpu_run_elf_user_probe:
    mov     qword ptr [rip + .Lbudget_context], 0
.Luser_run_common:
    mov     qword ptr [rip + .Lbudget_prior], 0
    pushfq
    pop     rax
    test    eax, 0x40700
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
// Nonprivileged instruction-word allowlist, before switching CR3.
.Luser_check_code_word:
    movabs  rax, 0xf2cd28c08324048b
    cmp     r8, rax
    je      .Luser_plain_code_allowed
    movabs  rax, BUDGET_CODE_WORD
    cmp     r8, rax
    je      .Luser_budget_code_allowed
    movabs  rax, LOOP_CODE_WORD
    cmp     r8, rax
    jne     .Luser_check_script_word
    // Persistent TLS is never admitted through the one-shot entry point.
    // Only the mapper's aligned supervisor context may accompany it.
    mov     r10, [rip + .Lbudget_context]
    movabs  rax, 0xffff800000000000
    cmp     r10, rax
    jb      .Luser_refuse_tls_profile
    test    r10b, 63
    jnz     .Luser_refuse_tls_profile
    mov     r10, rdx
    and     r10d, 0xfff
    cmp     r10d, 4096-LOOP_CODE_LENGTH
    ja      .Luser_refuse_address
.Luser_budget_code_allowed:
    cmp     r9, 2
    jne     .Luser_refuse_code
    jmp     .Luser_args_code_allowed
.Luser_check_script_word:
    movabs  rax, SCRIPT_CODE_WORD
    cmp     r8, rax
    jne     .Luser_check_fault_word
    cmp     r9, 1
    jne     .Luser_refuse_code
    cmp     rcx, 0x3000
    jb      .Luser_refuse_address
    mov     eax, edx
    and     eax, 0xfff
    cmp     eax, 4096-SCRIPT_DATA_OFFSET-PRINT_MAX_BYTES
    ja      .Luser_refuse_address
    jmp     .Luser_code_allowed
.Luser_check_fault_word:
    movabs  rax, FAULT_CODE_WORD
    cmp     r8, rax
    jne     .Luser_check_exit_word
    cmp     r9, 2
    jne     .Luser_refuse_code
    jmp     .Luser_args_code_allowed
.Luser_check_exit_word:
    movabs  rax, EXIT_CODE_WORD
    cmp     r8, rax
    jne     .Luser_check_args_word
    cmp     r9, 2
    jne     .Luser_refuse_code
    jmp     .Luser_args_code_allowed
.Luser_check_args_word:
    movabs  rax, ARGS_CODE_WORD
    cmp     r8, rax
    je      .Luser_args_code_allowed
    movabs  rax, 0x0001bf00000001b8
    cmp     r8, rax
    jne     .Luser_refuse_code
    mov     eax, edx
    and     eax, 0xfff
    // Each syscall shape must fit in the single verified RX page.
    cmp     rcx, 0x3000
    jb      .Luser_refuse_address
    cmp     r9, 1
    jne     .Luser_diagnostic_bound
    cmp     eax, 4096-PRINT_CODE_LENGTH-PRINT_MAX_BYTES
    ja      .Luser_refuse_address
    jmp     .Luser_code_allowed
.Luser_args_code_allowed:
    cmp     r9, 2
    jb      .Luser_refuse_code
    cmp     r9, ARGS_MAX_COUNT+1
    ja      .Luser_refuse_code
    cmp     rcx, 0x3000
    jb      .Luser_refuse_address
    mov     eax, edx
    and     eax, 0xfff
    cmp     eax, 4096-ARGS_CODE_LENGTH-1
    ja      .Luser_refuse_address
    // argc, argv[0..argc-1], and the null sentinel must fit within
    // the validated upper stack page before any pointer is loaded.
    mov     r10, rcx
    and     r10d, 0xfff
    lea     r10, [r10+r9*8+16]
    cmp     r10, 4096
    ja      .Luser_refuse_address
    jmp     .Luser_code_allowed
.Luser_diagnostic_bound:
    cmp     eax, 4096-SYSCALL_FIXTURE_LENGTH
    ja      .Luser_refuse_address
.Luser_plain_code_allowed:
    cmp     r9, 2
    jne     .Luser_refuse_code
.Luser_code_allowed:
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
    mov     qword ptr [rip + .Lsyscall_output_count], 0
    mov     qword ptr [rip + .Lsyscall_input_cursor], 0
    mov     qword ptr [rip + .Lsyscall_print_length], 0
    mov     qword ptr [rip + .Largs_count], 0
    mov     qword ptr [rip + .Largs_next], 0
    mov     qword ptr [rip + .Largs_separator], 0
    mov     qword ptr [rip + .Lsyscall_msr_active], 0
    mov     qword ptr [rip + .Lbudget_tls_mode], 0
    mov     qword ptr [rip + .Lbudget_limit], 0
    mov     qword ptr [rip + .Lbudget_steps], 0
    mov     qword ptr [rip + .Lbudget_debug_active], 0
    mov     qword ptr [rip + .Lbudget_fx_active], 0
    mov     qword ptr [rip + .Lbudget_scope_active], 0
    mov     qword ptr [rip + .Lbudget_scope_changed], 0
    mov     qword ptr [rip + .Lbudget_scope_old], 0
    mov     qword ptr [rip + .Lscript_data_length], 0
    mov     qword ptr [rip + .Lscript_code_end], 0
    mov     qword ptr [rip + .Lscript_exit_code], 0
    mov     qword ptr [rip + .Lfault_vector], 0
    mov     qword ptr [rip + .Lfault_rip], 0
    mov     qword ptr [rip + .Lexit_expected], 0
    movabs  rax, BUDGET_CODE_WORD
    cmp     rbx, rax
    je      .Lbudget_debug_setup
    movabs  rax, LOOP_CODE_WORD
    cmp     rbx, rax
    jne     .Lcheck_fault_fixture
    mov     qword ptr [rip + .Lbudget_tls_mode], 1
.Lbudget_debug_setup:
    // Debug stepping is a diagnostic for a known immutable loop only.
    // No hardware breakpoints may be armed on the boot CPU.
    mov     rax, dr7
    test    eax, 0x20ff
    jnz     .Lbudget_debug_busy
    mov     rax, dr6
    mov     [rip + .Lbudget_saved_dr6], rax
    and     rax, -57360                // clear B0-B3, BD, BS, BT
    mov     dr6, rax
    mov     qword ptr [rip + .Lbudget_debug_active], 1
    mov     qword ptr [rip + .Lsyscall_mode], 7
    jmp     .Lsyscall_mode_ready
.Lcheck_fault_fixture:
    movabs  rax, FAULT_CODE_WORD
    cmp     rbx, rax
    jne     .Lcheck_syscall_fixture
    // This fixed fault-only image does not need to install SYSCALL MSRs.
    mov     qword ptr [rip + .Lsyscall_mode], 5
    jmp     .Lsyscall_mode_ready
.Lcheck_syscall_fixture:
    movabs  rax, SCRIPT_CODE_WORD
    cmp     rbx, rax
    je      .Lsyscall_check_support
    movabs  rax, EXIT_CODE_WORD
    cmp     rbx, rax
    je      .Lsyscall_check_support
    movabs  rax, ARGS_CODE_WORD
    cmp     rbx, rax
    je      .Lsyscall_check_support
    movabs  rax, 0x0001bf00000001b8
    cmp     rbx, rax
    jne     .Lsyscall_mode_ready
.Lsyscall_check_support:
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
    movabs  rax, SCRIPT_CODE_WORD
    cmp     rbx, rax
    jne     .Lsyscall_check_exit
    mov     qword ptr [rip + .Lsyscall_mode], 6
    jmp     .Lsyscall_mode_ready
.Lsyscall_check_exit:
    movabs  rax, EXIT_CODE_WORD
    cmp     rbx, rax
    jne     .Lsyscall_check_args
    mov     qword ptr [rip + .Lsyscall_mode], 4
    jmp     .Lsyscall_mode_ready
.Lsyscall_check_args:
    movabs  rax, ARGS_CODE_WORD
    cmp     rbx, rax
    jne     .Lsyscall_check_print
    mov     qword ptr [rip + .Lsyscall_mode], 3
    jmp     .Lsyscall_mode_ready
.Lsyscall_check_print:
    cmp     rbp, 1
    jne     .Lsyscall_mode_ready
    mov     qword ptr [rip + .Lsyscall_mode], 2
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
    mov     rax, cr2
    mov     [rip + .Luser_run_cr2], rax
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
    // The debug gate preserves the original generic behavior outside the
    // budget profile and resumes only a verified user step.
    lea     rax, [rip + .Luser_debug_gate]
    lea     rdi, [rip + .Luser_run_idt+1*16]
    call    .Luser_write_gate
    // Override three synchronous gates with vector-specific hardware stubs.
    // Other exceptions continue to use the generic containment path.
    lea     rax, [rip + .Luser_fault_ud]
    lea     rdi, [rip + .Luser_run_idt+6*16]
    call    .Luser_write_gate
    lea     rax, [rip + .Luser_fault_gp]
    lea     rdi, [rip + .Luser_run_idt+13*16]
    call    .Luser_write_gate
    lea     rax, [rip + .Luser_fault_pf]
    lea     rdi, [rip + .Luser_run_idt+14*16]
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
    cmp     qword ptr [rip + .Lsyscall_mode], 0
    je      .Lsyscall_entry_ready
    cmp     qword ptr [rip + .Lsyscall_mode], 2
    je      .Lprint_check_code
    cmp     qword ptr [rip + .Lsyscall_mode], 3
    je      .Largs_check_code
    cmp     qword ptr [rip + .Lsyscall_mode], 4
    je      .Lexit_check_code
    cmp     qword ptr [rip + .Lsyscall_mode], 5
    je      .Lfault_check_code
    cmp     qword ptr [rip + .Lsyscall_mode], 6
    je      .Lscript_check_code
    cmp     qword ptr [rip + .Lsyscall_mode], 7
    je      .Lbudget_check_code
    // Verify the COMPLETE immutable diagnostic program and message, within
    // the already verified RX page. Never admit arbitrary executable bytes.
    lea     rdi, [rip + .Lsyscall_fixture]
    mov     rsi, r14
    mov     ecx, SYSCALL_FIXTURE_LENGTH
    repe cmpsb
    jne     .Luser_bad_code
    jmp     .Lsyscall_checked
.Lprint_check_code:
    // Revalidate every instruction in the mapped RX page, allowing only
    // the bounded message length immediate to vary.
    lea     rdi, [rip + .Lprint_fixture_prefix]
    mov     rsi, r14
    mov     ecx, 18
    repe cmpsb
    jne     .Luser_bad_code
    mov     eax, [r14+18]
    test    eax, eax
    jz      .Luser_bad_code
    cmp     eax, PRINT_MAX_BYTES
    ja      .Luser_bad_code
    mov     [rip + .Lsyscall_print_length], rax
    lea     rdi, [rip + .Lprint_fixture_suffix]
    lea     rsi, [r14+22]
    mov     ecx, PRINT_CODE_LENGTH-22
    repe cmpsb
    jne     .Luser_bad_code
    jmp     .Lsyscall_checked
.Largs_check_code:
    lea     rdi, [rip + .Largs_fixture]
    mov     rsi, r14
    mov     ecx, ARGS_CODE_LENGTH+1
    repe cmpsb
    jne     .Luser_bad_code
    call    .Largs_validate_stack
    test    eax, eax
    jz      .Luser_bad_argc
    jmp     .Lsyscall_checked
.Lexit_check_code:
    lea     rdi, [rip + .Lexit_fixture]
    mov     rsi, r14
    mov     ecx, EXIT_CODE_LENGTH
    repe cmpsb
    jne     .Luser_bad_code
    call    .Largs_validate_stack
    test    eax, eax
    jz      .Luser_bad_argc
    call    .Lexit_validate_argument
    test    eax, eax
    jz      .Luser_bad_argc
    jmp     .Lsyscall_checked
// The complete eight-byte loop is already compared at the mapped entry.
// Independently validate argv[1] and seed a positive instruction budget.
.Lbudget_check_code:
    cmp     qword ptr [rip + .Lbudget_tls_mode], 0
    je      .Lbudget_check_args
    cmp     qword ptr [rip + .Lbudget_context], 0
    je      .Luser_bad_tls_code
    // Verify complete immutable TLS loop before any user entry.
    mov     rax, r14
    and     eax, 4095
    cmp     eax, 4096-LOOP_CODE_LENGTH
    ja      .Luser_bad_tls_code
    lea     rdi, [rip + .Ltls_fixture]
    mov     rsi, r14
    mov     ecx, LOOP_CODE_LENGTH
    repe cmpsb
    jne     .Luser_bad_tls_code
.Lbudget_check_args:
    call    .Largs_validate_stack
    test    eax, eax
    jz      .Luser_bad_argc
    call    .Lexit_validate_argument
    test    eax, eax
    jz      .Luser_bad_argc
    mov     rax, [rip + .Lexit_expected]
    test    rax, rax
    jz      .Luser_bad_argc
    mov     [rip + .Lbudget_limit], rax
    mov     r10, [rip + .Lbudget_context]
    test    r10, r10
    jz      .Lsyscall_entry_ready
    test    r10b, 63
    jnz     .Lbudget_fx_refused
    // The caller owns this supervisor-only higher-half buffer.
    // Validate the process-owned TLS mapping contents before every resume.
    cmp     qword ptr [rip + .Lbudget_tls_mode], 0
    je      .Lbudget_check_frame
    mov     rdi, r10
    call    .Lbudget_check_tls
    test    eax, eax
    jz      .Luser_bad_tls_state
    mov     r10, [rip + .Lbudget_context]
.Lbudget_check_frame:
    mov     rax, [r10+160]
    test    rax, rax
    jz      .Lsyscall_entry_ready
    cmp     rax, 76500
    jae     .Luser_bad_argc
    mov     rdx, [rip + .Luser_run_root]
    cmp     [r10+168], rdx
    jne     .Luser_bad_argc
    cmp     [r10+144], r15
    jne     .Luser_bad_argc
    mov     rdx, [rip + .Luser_run_cs]
    cmp     [r10+128], rdx
    jne     .Luser_bad_argc
    mov     rdx, [rip + .Luser_run_ss]
    cmp     [r10+152], rdx
    jne     .Luser_bad_argc
    mov     r8, r10
    mov     r11, rax
    call    .Lbudget_expected
    cmp     [r8+120], r10
    jne     .Luser_bad_argc
    cmp     [r8+24], rdx
    mov     r10, r8
    jne     .Luser_bad_argc
    // Only arithmetic status flags, reserved bit 1 and TF are allowed.
    mov     rdx, [r10+136]
    and     rdx, -2520                // complement of 0x9d7
    jnz     .Luser_bad_argc
    test    qword ptr [r10+136], 0x100
    jz      .Luser_bad_argc
    mov     [rip + .Lbudget_prior], rax
    jmp     .Lsyscall_entry_ready

// The script grammar is finite: marker, 0-8 exact 24-byte writes,
// one exact 14-byte exit, and a bounded immutable ASCII data area.
.Lscript_check_code:
    mov     rdi, r14
    call    .Lscript_validate
    test    eax, eax
    jz      .Luser_bad_code
    jmp     .Lsyscall_checked
// RDI is the beginning of the previously verified RX range.
// No branches or indirect transfers are admitted in user code.
.Lscript_validate:
    movabs  rax, SCRIPT_CODE_WORD
    cmp     [rdi], rax
    jne     .Lscript_invalid
    lea     r8, [rdi+8]
    xor     r9d, r9d
    xor     r10d, r10d
.Lscript_next:
    cmp     byte ptr [r8], 0xbf
    je      .Lscript_validate_exit
    cmp     r10d, SCRIPT_MAX_WRITES
    jae     .Lscript_invalid
    cmp     byte ptr [r8], 0xb8
    jne     .Lscript_invalid
    cmp     dword ptr [r8+1], 1
    jne     .Lscript_invalid
    cmp     byte ptr [r8+5], 0xbf
    jne     .Lscript_invalid
    mov     eax, [r8+6]
    cmp     eax, 1
    je      .Lscript_fd_valid
    cmp     eax, 2
    jne     .Lscript_invalid
.Lscript_fd_valid:
    cmp     word ptr [r8+10], 0x8d48
    jne     .Lscript_invalid
    cmp     byte ptr [r8+12], 0x35
    jne     .Lscript_invalid
    movsxd  rax, dword ptr [r8+13]
    lea     rcx, [r8+17]
    add     rax, rcx
    lea     rcx, [rdi+r9+SCRIPT_DATA_OFFSET]
    cmp     rax, rcx
    jne     .Lscript_invalid
    cmp     byte ptr [r8+17], 0xba
    jne     .Lscript_invalid
    mov     edx, [r8+18]
    test    edx, edx
    jz      .Lscript_invalid
    add     r9, rdx
    cmp     r9, PRINT_MAX_BYTES
    ja      .Lscript_invalid
    cmp     word ptr [r8+22], 0x050f
    jne     .Lscript_invalid
    add     r8, SCRIPT_WRITE_LENGTH
    inc     r10d
    jmp     .Lscript_next
.Lscript_validate_exit:
    cmp     dword ptr [r8+1], 255
    ja      .Lscript_invalid
    cmp     dword ptr [r8+5], 0x00003cb8
    jne     .Lscript_invalid
    cmp     byte ptr [r8+9], 0
    jne     .Lscript_invalid
    cmp     dword ptr [r8+10], 0x0b0f050f
    jne     .Lscript_invalid
    mov     r10d, [r8+1]
    add     r8, SCRIPT_EXIT_LENGTH
    mov     [rip + .Lscript_code_end], r8
    lea     rcx, [rdi+SCRIPT_DATA_OFFSET]
.Lscript_code_padding:
    cmp     r8, rcx
    jae     .Lscript_padding_done
    cmp     byte ptr [r8], 0
    jne     .Lscript_invalid
    inc     r8
    jmp     .Lscript_code_padding
.Lscript_padding_done:
    lea     rdx, [rcx+r9]
.Lscript_data_loop:
    cmp     rcx, rdx
    jae     .Lscript_data_padding
    movzx   eax, byte ptr [rcx]
    cmp     eax, 10
    je      .Lscript_data_next
    cmp     eax, 32
    jb      .Lscript_invalid
    cmp     eax, 126
    ja      .Lscript_invalid
.Lscript_data_next:
    inc     rcx
    jmp     .Lscript_data_loop
.Lscript_data_padding:
    lea     rdx, [rdi+SCRIPT_DATA_OFFSET+PRINT_MAX_BYTES]
    cmp     rcx, rdx
    jae     .Lscript_valid
    cmp     byte ptr [rcx], 0
    jne     .Lscript_invalid
    inc     rcx
    jmp     .Lscript_data_padding
.Lscript_valid:
    mov     [rip + .Lscript_data_length], r9
    mov     [rip + .Lscript_exit_code], r10
    mov     eax, 1
    ret
.Lscript_invalid:
    xor     eax, eax
    ret

// Validate the exact fault fixture and its actual mapped argv before IRETQ.
.Lfault_check_code:
    lea     rdi, [rip + .Lfault_fixture]
    mov     rsi, r14
    mov     ecx, FAULT_CODE_LENGTH
    repe cmpsb
    jne     .Luser_bad_code
    call    .Largs_validate_stack
    test    eax, eax
    jz      .Luser_bad_argc
    call    .Lfault_validate_argument
    test    eax, eax
    jz      .Luser_bad_argc
    jmp     .Lsyscall_entry_ready
.Lfault_validate_argument:
    xor     eax, eax
    cmp     qword ptr [rip + .Largs_count], 1
    jne     .Lfault_argument_done
    cmp     qword ptr [rip + .Largs_lengths], 2
    jne     .Lfault_argument_done
    mov     rsi, [rip + .Largs_pointers]
    mov     rdx, [rip + .Luser_run_rip]
    cmp     word ptr [rsi], 0x6475  // ud
    jne     .Lfault_arg_gp
    mov     ecx, 6
    add     rdx, FAULT_UD_OFFSET
    jmp     .Lfault_arg_valid
.Lfault_arg_gp:
    cmp     word ptr [rsi], 0x7067  // gp
    jne     .Lfault_arg_pf
    mov     ecx, 13
    add     rdx, FAULT_GP_OFFSET
    jmp     .Lfault_arg_valid
.Lfault_arg_pf:
    cmp     word ptr [rsi], 0x6670  // pf
    jne     .Lfault_argument_done
    mov     ecx, 14
    add     rdx, FAULT_PF_OFFSET
.Lfault_arg_valid:
    mov     [rip + .Lfault_vector], rcx
    mov     [rip + .Lfault_rip], rdx
    mov     eax, 1
.Lfault_argument_done:
    ret

// The stack validator has already checked the entire argument range.
.Lexit_validate_argument:
    cmp     qword ptr [rip + .Largs_count], 1
    jne     .Lexit_invalid
    mov     rcx, [rip + .Largs_lengths]
    test    rcx, rcx
    jz      .Lexit_invalid
    cmp     rcx, 3
    ja      .Lexit_invalid
    mov     rsi, [rip + .Largs_pointers]
    xor     eax, eax
.Lexit_digit:
    movzx   edx, byte ptr [rsi]
    sub     edx, 48
    cmp     edx, 9
    ja      .Lexit_invalid
    imul    eax, eax, 10
    add     eax, edx
    inc     rsi
    dec     rcx
    jnz     .Lexit_digit
    cmp     eax, 255
    ja      .Lexit_invalid
    mov     [rip + .Lexit_expected], rax
    mov     eax, 1
    ret
.Lexit_invalid:
    xor     eax, eax
    ret
.Largs_validate_stack:
    cmp     rbp, 2
    jb      .Largs_bad_stack
    cmp     rbp, ARGS_MAX_COUNT+1
    ja      .Largs_bad_stack
    // Validate the actual argc/argv vector and each complete string in
    // the upper verified RW/NX page while the private root is active.
    // No user input is dereferenced before the pointer/range is checked.
    mov     r9, r15
    and     r9, -4096
    add     r9, 4096
    lea     r10, [r15+rbp*8+16]
    cmp     r10, r9
    ja      .Largs_bad_stack
    cmp     [r15], rbp
    jne     .Largs_bad_stack
    cmp     qword ptr [r10-8], 0
    jne     .Largs_bad_stack
    mov     rdi, rbp
    dec     rdi
    mov     [rip + .Largs_count], rdi
    xor     r8d, r8d
    xor     r11d, r11d
.Largs_validate_next:
    mov     rsi, [r15+r8*8+16]
    cmp     rsi, r10
    jb      .Largs_bad_stack
    cmp     rsi, r9
    jae     .Largs_bad_stack
    mov     rcx, rsi
    xor     edx, edx
.Largs_validate_byte:
    cmp     rcx, r9
    jae     .Largs_bad_stack
    cmp     edx, PRINT_MAX_BYTES
    jae     .Largs_bad_stack
    mov     al, [rcx]
    test    al, al
    jz      .Largs_validate_end
    cmp     al, 32
    jb      .Largs_bad_stack
    cmp     al, 126
    ja      .Largs_bad_stack
    inc     rcx
    inc     edx
    jmp     .Largs_validate_byte
.Largs_validate_end:
    test    edx, edx
    jz      .Largs_bad_stack
    lea     r11, [r11+rdx+1]
    cmp     r11, PRINT_MAX_BYTES
    ja      .Largs_bad_stack
    lea     rcx, [rip + .Largs_pointers]
    mov     [rcx+r8*8], rsi
    lea     rcx, [rip + .Largs_lengths]
    mov     [rcx+r8*8], rdx
    inc     r8
    cmp     r8, [rip + .Largs_count]
    jb      .Largs_validate_next
    mov     [rip + .Lsyscall_print_length], r11
    mov     eax, 1
    ret
.Largs_bad_stack:
    xor     eax, eax
    ret
.Lsyscall_checked:
    call    .Lsyscall_install_msrs
.Lsyscall_entry_ready:
    // The persistent fixture owns an independent FP/SSE/extended context.
    // Reject lazy/disabled FPU configurations before issuing FXSAVE.
    mov     rdi, [rip + .Lbudget_context]
    test    rdi, rdi
    jz      .Luser_entry_segments
    mov     rax, cr0
    test    eax, 0xc                   // EM or TS
    jnz     .Lbudget_fx_refused
    mov     rax, cr4
    test    eax, 0x200                 // OSFXSR
    jz      .Lbudget_fx_refused
    // If the platform has not enabled OSXSAVE, negotiate a temporary
    // BSP-only activation under the IRQ-safe mapper lock. No managed
    // or normal interrupt handler runs with the altered configuration.
    call    .Lbudget_scope_begin
    cmp     eax, -1
    je      .Lbudget_xstate_refused
    mov     rdi, [rip + .Lbudget_context]
    cmp     qword ptr [rip + .Lbudget_prior], 0
    jne     .Lbudget_scope_match
    mov     [rdi+224], rax            // 0=FX, 1=platform XSAVE, 2=scoped
    mov     rcx, [rip + .Lbudget_scope_old]
    mov     [rdi+232], rcx
    jmp     .Lbudget_scope_selected
.Lbudget_scope_match:
    cmp     [rdi+224], rax
    jne     .Lbudget_xstate_refused
    mov     rcx, [rip + .Lbudget_scope_old]
    cmp     [rdi+232], rcx
    jne     .Lbudget_xstate_refused
.Lbudget_scope_selected:
    xor     edx, edx
    test    eax, eax
    setne   dl
    xor     esi, esi
    cmp     qword ptr [rip + .Lbudget_prior], 0
    sete    sil
    call    .Lbudget_xstate_configure
    test    eax, eax
    jz      .Lbudget_xstate_refused
    mov     rdi, [rip + .Lbudget_context]
    add     rdi, BUDGET_FX_OFFSET
    xor     esi, esi
    cmp     qword ptr [rip + .Lbudget_prior], 0
    sete    sil
    call    .Lbudget_fx_begin
.Luser_entry_segments:
    xor     eax, eax
    mov     fs, ax
    mov     gs, ax
    xor     edx, edx
    mov     ecx, 0xc0000100
    wrmsr
    mov     ecx, 0xc0000101
    wrmsr
    cmp     qword ptr [rip + .Lbudget_tls_mode], 0
    je      .Lbudget_segments_ready
    // Only the validated lower user addresses may be installed.
    mov     rdi, [rip + .Lbudget_context]
    mov     rax, [rdi+256]
    mov     rdx, rax
    shr     rdx, 32
    mov     ecx, 0xc0000100
    wrmsr
    mov     rax, [rdi+264]
    mov     rdx, rax
    shr     rdx, 32
    mov     ecx, 0xc0000101
    wrmsr
.Lbudget_segments_ready:
    // Resume a hardware-captured frame rather than restart the entry point.
    cmp     qword ptr [rip + .Lbudget_prior], 0
    jne     .Lbudget_resume_context
    // IRETQ frame using only verified descriptors and lower addresses.
    push    qword ptr [rip + .Luser_run_ss]
    push    r15
    mov     eax, 2
    cmp     qword ptr [rip + .Lsyscall_mode], 7
    jne     .Luser_push_flags
    or      eax, 0x100                 // TF: only the immutable loop
.Luser_push_flags:
    push    rax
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
.Lbudget_resume_context:
    xor     eax, eax
    mov     ds, ax
    mov     es, ax
    mov     rax, [rip + .Lbudget_context]
    push    qword ptr [rax+152]
    push    qword ptr [rax+144]
    push    qword ptr [rax+136]
    push    qword ptr [rax+128]
    push    qword ptr [rax+120]
    mov     r15, [rax]
    mov     r14, [rax+8]
    mov     r13, [rax+16]
    mov     r12, [rax+24]
    mov     rbp, [rax+32]
    mov     rbx, [rax+40]
    mov     r11, [rax+48]
    mov     r10, [rax+56]
    mov     r9, [rax+64]
    mov     r8, [rax+72]
    mov     rsi, [rax+80]
    mov     rdi, [rax+88]
    mov     rdx, [rax+96]
    mov     rcx, [rax+104]
    mov     rax, [rax+112]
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

// Hardware #DB trap after an instruction in the fixed CPL3 loop.
// The frame validator needs the original RSP; keep its one clobber (R11)
// in boot-CPU-only storage until validation completes. Then preserve all
// caller-saved registers while the stepping helper examines the frame.
.Luser_debug_gate:
    cmp     qword ptr [rip + .Lsyscall_mode], 7
    jne     .Luser_fault_noerr
    cld
    mov     [rip + .Lbudget_saved_r11], r11
    call    .Luser_validate_frame
    push    rax
    push    rcx
    push    rdx
    push    rdi
    push    rsi
    push    r8
    push    r9
    push    r10
    mov     rax, dr6
    test    eax, 0x4000                // BS: single-step trap
    jz      .Lbudget_bad
    test    eax, 0xa00f                // not a breakpoint, BD or task switch
    jnz     .Lbudget_bad
    and     rax, -57360
    mov     dr6, rax
    lea     r8, [rsp+64]
    mov     rdi, [r8]                 // saved user RIP
    mov     rsi, [r8+24]              // saved user RSP
    mov     rdx, [r8+16]              // saved user RFLAGS
    mov     rcx, r12                  // actual loop counter
    call    .Lbudget_step
    cmp     eax, 2
    je      .Lbudget_capture
    cmp     eax, 1
    jne     .Lbudget_bad
    pop     r10
    pop     r9
    pop     r8
    pop     rsi
    pop     rdi
    pop     rdx
    pop     rcx
    pop     rax
    mov     r11, [rip + .Lbudget_saved_r11]
    iretq
.Lbudget_capture:
    cmp     qword ptr [rip + .Lbudget_context], 0
    je      .Lsyscall_publish
    // Caller-saved registers are already on the stack. The remaining
    // registers were not modified by the validated step helper.
    push    qword ptr [rip + .Lbudget_saved_r11]
    push    rbx
    push    rbp
    push    r12
    push    r13
    push    r14
    push    r15
    mov     rdi, [rip + .Lbudget_context]
    add     rdi, BUDGET_FX_OFFSET
    call    .Lbudget_save_image
    mov     rdi, [rip + .Lbudget_context]
    mov     rsi, rsp
    call    .Lbudget_copy_context
    cmp     qword ptr [rip + .Lbudget_tls_mode], 0
    je      .Lsyscall_publish
    mov     rdi, [rip + .Lbudget_context]
    call    .Lbudget_capture_tls
    test    eax, eax
    jz      .Luser_bad_tls_capture
    jmp     .Lsyscall_publish

// Copy an already validated integer frame; RDI=destination, RSI=frame.
.Lbudget_copy_context:
    mov     ecx, 20
    rep movsq
    mov     rax, [rip + .Lbudget_steps]
    add     rax, [rip + .Lbudget_prior]
    stosq
    mov     rax, [rip + .Luser_run_root]
    stosq
    ret
// RDI = supervisor context; all addresses derived from the admitted RX
// entry, not from user GPRs. The mapper has verified a distinct RW/NX leaf.
.Lbudget_check_tls:
    mov     r8, [rip + .Luser_run_rip]
    and     r8, -4096
    add     r8, 4096
    lea     r9, [r8+64]
    cmp     qword ptr [rdi+160], 0
    jne     .Ltls_check_resume
    // Never clear stale memory here: require the ELF loader to have
    // supplied an entirely zero-filled, independently owned TLS page.
    cmp     qword ptr [rdi+288], 0
    jne     .Ltls_invalid
    xor     ecx, ecx
.Ltls_check_zero_page:
    cmp     qword ptr [r8+rcx*8], 0
    jne     .Ltls_invalid
    inc     ecx
    cmp     ecx, 512
    jb      .Ltls_check_zero_page
    mov     [rdi+256], r8
    mov     [rdi+264], r9
    mov     qword ptr [rdi+272], 0
    mov     qword ptr [rdi+280], 0
    mov     qword ptr [rdi+288], 1      // initial whole-page zero check
    jmp     .Ltls_valid
.Ltls_check_resume:
    cmp     qword ptr [rdi+288], 1
    jne     .Ltls_invalid
    cmp     [rdi+256], r8
    jne     .Ltls_invalid
    cmp     [rdi+264], r9
    jne     .Ltls_invalid
    mov     rax, [rdi+160]
    lea     rdx, [rax+3]
    shr     rdx, 2
    cmp     [rdi+272], rdx
    jne     .Ltls_invalid
    cmp     [r8], rdx
    jne     .Ltls_invalid
    lea     rdx, [rax+2]
    shr     rdx, 2
    cmp     [rdi+280], rdx
    jne     .Ltls_invalid
    cmp     [r9], rdx
    jne     .Ltls_invalid
.Ltls_valid:
    mov     eax, 1
    ret
.Ltls_invalid:
    xor     eax, eax
    ret

// Capture hardware bases and actual memory after the last verified CPL3
// instruction. Never dereference an unexpected MSR value.
.Lbudget_capture_tls:
    mov     ecx, 0xc0000100
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    cmp     rax, [rdi+256]
    jne     .Ltls_invalid
    mov     [rdi+256], rax
    mov     r8, rax
    mov     ecx, 0xc0000101
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    cmp     rax, [rdi+264]
    jne     .Ltls_invalid
    mov     [rdi+264], rax
    mov     r9, rax
    mov     rax, [r8]
    mov     [rdi+272], rax
    mov     rax, [r9]
    mov     [rdi+280], rax
    jmp     .Lbudget_check_tls

// Return EAX=0 no hardware XSAVE, 1 platform already enabled,
// 2 scoped activation, -1 incompatible configuration. The original
// CR4 has already been saved by the root gate. Never enable AVX
// globally; restore the exact old XCR0 before restoring that CR4.
.Lbudget_scope_begin:
    mov     rax, cr4
    test    eax, 0x40000
    jnz     .Lbudget_scope_platform
    push    rbx
    xor     eax, eax
    cpuid
    cmp     eax, 1
    jb      .Lbudget_scope_no_hw
    mov     r11d, eax
    mov     eax, 1
    cpuid
    test    ecx, 0x04000000           // CPUID.1:ECX.XSAVE
    jz      .Lbudget_scope_no_hw
    cmp     r11d, 0xd
    jb      .Lbudget_scope_invalid
    mov     r8d, ecx                  // AVX capability, not OSXSAVE
    mov     eax, 0xd
    xor     ecx, ecx
    cpuid
    mov     r10d, eax                 // supported XCR0 low bits
    mov     eax, r10d
    and     eax, 3
    cmp     eax, 3
    jne     .Lbudget_scope_invalid

    mov     rax, cr4
    or      rax, 0x40000
    mov     cr4, rax
    mov     rdx, cr4
    cmp     rdx, rax
    jne     .Luser_failstop
    xor     ecx, ecx
    xgetbv
    mov     [rip + .Lbudget_scope_old], eax
    mov     [rip + .Lbudget_scope_old+4], edx
    mov     qword ptr [rip + .Lbudget_scope_active], 1
    test    edx, edx
    jnz     .Lbudget_scope_invalid
    mov     edi, eax
    mov     esi, r10d
    mov     edx, r8d
    call    .Lbudget_choose_scoped_mask
    test    eax, eax
    jz      .Lbudget_scope_invalid
    cmp     eax, [rip + .Lbudget_scope_old]
    je      .Lbudget_scope_done
    // Choose only architecturally valid supported bits; never narrow an
    // existing mask. Read back the new value before any XSAVE operation.
    mov     r8d, eax
    xor     ecx, ecx
    xor     edx, edx
    xsetbv
    mov     qword ptr [rip + .Lbudget_scope_changed], 1
    xgetbv
    test    edx, edx
    jnz     .Luser_failstop
    cmp     eax, r8d
    jne     .Luser_failstop
.Lbudget_scope_done:
    mov     eax, 2
    pop     rbx
    ret
.Lbudget_scope_no_hw:
    xor     eax, eax
    pop     rbx
    ret
.Lbudget_scope_invalid:
    mov     eax, -1
    pop     rbx
    ret
.Lbudget_scope_platform:
    mov     eax, 1
    ret

// Pure policy, independently host-tested. EDI=old XCR0, ESI=CPUID.D
// supported bits, EDX=CPUID.1 ECX. Return an exact safe target or 0.
.Lbudget_choose_scoped_mask:
    xor     eax, eax
    test    edi, 1
    jz      .Lbudget_choose_done
    mov     ecx, edi
    and     ecx, ~BUDGET_XSTATE_MASK
    jnz     .Lbudget_choose_done
    // Validate dependencies even for the old mask (CPU normally does).
    test    edi, 4
    jz      .Lbudget_choose_zmm
    test    edi, 2
    jz      .Lbudget_choose_done
    test    edx, 0x10000000
    jz      .Lbudget_choose_done
.Lbudget_choose_zmm:
    mov     ecx, edi
    and     ecx, 0xe0
    jz      .Lbudget_choose_target
    cmp     ecx, 0xe0
    jne     .Lbudget_choose_done
    test    edi, 4
    jz      .Lbudget_choose_done
.Lbudget_choose_target:
    mov     eax, edi
    or      eax, 3
    test    edx, 0x10000000           // AVX exposed by the CPU
    jz      .Lbudget_choose_supported
    test    esi, 4
    jz      .Lbudget_choose_supported
    or      eax, 4
.Lbudget_choose_supported:
    not     esi
    test    eax, esi
    jz      .Lbudget_choose_done
    xor     eax, eax
.Lbudget_choose_done:
    ret

// Must be called after the saved kernel image is restored but before
// CR4.OSXSAVE is cleared. Verify the original XCR0 even if unchanged.
.Lbudget_scope_end:
    cmp     qword ptr [rip + .Lbudget_scope_active], 0
    je      .Lbudget_scope_end_done
    xor     ecx, ecx
    cmp     qword ptr [rip + .Lbudget_scope_changed], 0
    je      .Lbudget_scope_readback
    mov     eax, [rip + .Lbudget_scope_old]
    mov     edx, [rip + .Lbudget_scope_old+4]
    xsetbv
.Lbudget_scope_readback:
    xgetbv
    cmp     eax, [rip + .Lbudget_scope_old]
    jne     .Luser_failstop
    cmp     edx, [rip + .Lbudget_scope_old+4]
    jne     .Luser_failstop
    mov     qword ptr [rip + .Lbudget_scope_active], 0
    mov     qword ptr [rip + .Lbudget_scope_changed], 0
.Lbudget_scope_end_done:
    ret

// RDI=context base, ESI=first entry, EDX=OSXSAVE available.
// CPUID/XGETBV select a standard (noncompacted) image. Preserve the
// original metadata between admissions; do not silently narrow XCR0.
.Lbudget_xstate_configure:
    push    rbx
    push    r12
    push    r13
    push    r14
    mov     r12, rdi
    mov     r13d, esi
    mov     r14d, edx
    lea     rdi, [rip + .Lbudget_xstate_meta]
    xor     eax, eax
    mov     ecx, 6
    rep stosq
    mov     qword ptr [rip + .Lbudget_xstate_size], BUDGET_FX_BYTES
    test    r14d, r14d
    jz      .Lbudget_xstate_compare
    xor     eax, eax
    cpuid
    cmp     eax, 0xd
    jb      .Lbudget_xstate_invalid
    mov     eax, 1
    cpuid
    and     ecx, 0x0c000000            // XSAVE + OSXSAVE
    cmp     ecx, 0x0c000000
    jne     .Lbudget_xstate_invalid
    xor     ecx, ecx
    xgetbv
    test    edx, edx
    jnz     .Lbudget_xstate_invalid
    mov     ecx, eax
    and     ecx, ~BUDGET_XSTATE_MASK
    jnz     .Lbudget_xstate_invalid
    mov     ecx, eax
    and     ecx, 3
    cmp     ecx, 3
    jne     .Lbudget_xstate_invalid
    mov     [rip + .Lbudget_xstate_mask], rax
    mov     eax, 0xd
    xor     ecx, ecx
    cpuid
    mov     ecx, [rip + .Lbudget_xstate_mask]
    not     eax
    test    eax, ecx
    jnz     .Lbudget_xstate_invalid
    cmp     ebx, 576
    jb      .Lbudget_xstate_invalid
    cmp     ebx, BUDGET_XSTATE_BYTES
    ja      .Lbudget_xstate_invalid
    mov     [rip + .Lbudget_xstate_size], rbx
    mov     r8d, 2
    mov     r9d, 256
    lea     r10, [rip + .Lbudget_xstate_offsets]
    call    .Lbudget_xstate_component
    test    eax, eax
    jz      .Lbudget_xstate_invalid
    mov     r8d, 5
    mov     r9d, 64
    add     r10, 8
    call    .Lbudget_xstate_component
    test    eax, eax
    jz      .Lbudget_xstate_invalid
    mov     r8d, 6
    mov     r9d, 512
    add     r10, 8
    call    .Lbudget_xstate_component
    test    eax, eax
    jz      .Lbudget_xstate_invalid
    mov     r8d, 7
    mov     r9d, 1024
    add     r10, 8
    call    .Lbudget_xstate_component
    test    eax, eax
    jz      .Lbudget_xstate_invalid
.Lbudget_xstate_compare:
    lea     rsi, [rip + .Lbudget_xstate_meta]
    lea     rdi, [r12+176]
    mov     ecx, 6
    test    r13d, r13d
    jz      .Lbudget_xstate_match
    rep movsq
    jmp     .Lbudget_xstate_valid
.Lbudget_xstate_match:
    repe cmpsq
    jne     .Lbudget_xstate_invalid
.Lbudget_xstate_valid:
    mov     eax, 1
    jmp     .Lbudget_xstate_return
.Lbudget_xstate_invalid:
    xor     eax, eax
.Lbudget_xstate_return:
    pop     r14
    pop     r13
    pop     r12
    pop     rbx
    ret

// R8=component bit, R9=architectural standard size, R10=metadata slot.
.Lbudget_xstate_component:
    bt      qword ptr [rip + .Lbudget_xstate_mask], r8
    jnc     .Lbudget_component_valid
    mov     eax, 0xd
    mov     ecx, r8d
    cpuid
    cmp     eax, r9d
    jne     .Lbudget_component_invalid
    cmp     ebx, 576
    jb      .Lbudget_component_invalid
    test    ebx, 7
    jnz     .Lbudget_component_invalid
    lea     rdx, [rbx+rax]
    cmp     rdx, [rip + .Lbudget_xstate_size]
    ja      .Lbudget_component_invalid
    mov     [r10], rbx
.Lbudget_component_valid:
    mov     eax, 1
    ret
.Lbudget_component_invalid:
    xor     eax, eax
    ret

// RDI=aligned standard image. The same selected mask is used for
// both kernel and process images, on every save and restore.
.Lbudget_save_image:
    mov     eax, [rip + .Lbudget_xstate_mask]
    test    eax, eax
    jz      .Lbudget_save_legacy
    xor     edx, edx
    xsave64 [rdi]
    ret
.Lbudget_save_legacy:
    fxsave64 [rdi]
    ret
.Lbudget_load_image:
    mov     eax, [rip + .Lbudget_xstate_mask]
    test    eax, eax
    jz      .Lbudget_load_legacy
    xor     edx, edx
    xrstor64 [rdi]
    ret
.Lbudget_load_legacy:
    fxrstor64 [rdi]
    ret

// RDI=aligned process image, ESI=first entry. The mapper lock
// protects the separate BSP kernel image.
.Lbudget_fx_begin:
    push    rdi
    lea     rdi, [rip + .Lbudget_kernel_fx]
    call    .Lbudget_save_image
    pop     rdi
    mov     qword ptr [rip + .Lbudget_fx_active], 1
    test    esi, esi
    jz      .Lbudget_fx_load
    // Seed a clean image without exposing any kernel FPU registers.
    // Each XMM lane has a distinct value, ST0 contains 1.0, and both
    // control words use non-default rounding for readback verification.
    push    rdi
    xor     eax, eax
    mov     ecx, BUDGET_XSTATE_BYTES/8
    rep stosq
    pop     rdi
    mov     word ptr [rdi], 0x077f      // x87 FCW, exceptions masked
    mov     byte ptr [rdi+4], 1        // abridged x87 tag: ST0 nonempty
    mov     dword ptr [rdi+24], 0x3f80 // MXCSR, exceptions masked
    movabs  rax, 0x8000000000000000
    mov     [rdi+32], rax              // x87 80-bit 1.0 significand
    mov     word ptr [rdi+40], 0x3fff // x87 exponent
    lea     rdx, [rdi+160]
    movabs  rax, 0x4758334658500000
    mov     ecx, 32
.Lbudget_fx_seed_xmm:
    mov     [rdx], rax
    inc     rax
    add     rdx, 8
    dec     ecx
    jnz     .Lbudget_fx_seed_xmm
    mov     rax, [rip + .Lbudget_xstate_mask]
    test    rax, rax
    jz      .Lbudget_fx_load
    mov     [rdi+512], rax             // XSTATE_BV; XCOMP_BV remains zero
    // Each enabled extended component gets a distinct, nonzero pattern.
    // These are only ordinary vector and opmask register payloads.
    mov     r8d, 0
    lea     r10, [rip + .Lbudget_xstate_offsets]
.Lbudget_seed_component:
    mov     rdx, [r10+r8*8]
    test    rdx, rdx
    jz      .Lbudget_next_component
    mov     ecx, 32
    cmp     r8d, 0
    je      .Lbudget_component_size
    mov     ecx, 8
    cmp     r8d, 1
    je      .Lbudget_component_size
    mov     ecx, 64
    cmp     r8d, 2
    je      .Lbudget_component_size
    mov     ecx, 128
.Lbudget_component_size:
    movabs  rax, 0x4758335853000000
    add     rax, r8
    add     rdx, rdi
.Lbudget_seed_word:
    mov     [rdx], rax
    add     rdx, 8
    dec     ecx
    jnz     .Lbudget_seed_word
.Lbudget_next_component:
    inc     r8d
    cmp     r8d, 4
    jb      .Lbudget_seed_component
.Lbudget_fx_load:
    jmp     .Lbudget_load_image

.Lbudget_fx_end:
    cmp     qword ptr [rip + .Lbudget_fx_active], 0
    je      .Lbudget_fx_end_done
    lea     rdi, [rip + .Lbudget_kernel_fx]
    call    .Lbudget_load_image
    mov     qword ptr [rip + .Lbudget_fx_active], 0
    // No live vector instruction between restore and return to kernel.
    lea     rdi, [rip + .Lbudget_kernel_fx]
    xor     eax, eax
    mov     ecx, BUDGET_XSTATE_BYTES/8
    rep stosq
.Lbudget_fx_end_done:
    ret

.Lbudget_xstate_refused:
    mov     eax, 22
    jmp     .Luser_restore
.Lbudget_fx_refused:
    mov     eax, 21
    jmp     .Luser_restore

.Lbudget_bad:
    mov     eax, 16
    jmp     .Luser_restore

// Pure bounded-step state machine, called only after the hardware frame,
// root and DR6 status are verified. The immutable loop is INC R12; JMP
// back. Odd traps follow INC; even traps follow JMP. No user pointer is
// dereferenced and the count is advanced only on exact agreement.
.Lbudget_step:
    xor     eax, eax
    cmp     qword ptr [rip + .Lsyscall_mode], 7
    jne     .Lbudget_step_done
    cmp     rsi, [rip + .Luser_run_usp]
    jne     .Lbudget_step_done
    test    edx, 0x100
    jz      .Lbudget_step_done
    test    edx, 0x3600
    jnz     .Lbudget_step_done
    mov     r8, [rip + .Lbudget_limit]
    test    r8, r8
    jz      .Lbudget_step_done
    cmp     r8, 255
    ja      .Lbudget_step_done
    mov     r9, [rip + .Lbudget_steps]
    cmp     r9, r8
    jae     .Lbudget_step_done
    cmp     qword ptr [rip + .Lsyscall_output_count], 0
    jne     .Lbudget_step_done
    inc     r9
    mov     r11, r9
    add     r11, [rip + .Lbudget_prior]
    call    .Lbudget_expected
    cmp     rcx, rdx
    jne     .Lbudget_step_done
    cmp     rdi, r10
    jne     .Lbudget_step_done
    mov     [rip + .Lbudget_steps], r9
    mov     eax, 1
    cmp     r9, r8
    jb      .Lbudget_step_done
    mov     [rip + .Lsyscall_output], r9b
    mov     qword ptr [rip + .Lsyscall_output_count], 1
    mov     eax, 2
.Lbudget_step_done:
    ret

// R11=cumulative steps; R10=expected RIP, RDX=expected R12.
.Lbudget_expected:
    cmp     qword ptr [rip + .Lbudget_tls_mode], 0
    jne     .Lbudget_expected_tls
    lea     rdx, [r11+1]
    shr     rdx, 1
    mov     r10, [rip + .Luser_run_rip]
    test    r11b, 1
    jz      .Lbudget_expected_done
    add     r10, 3
.Lbudget_expected_done:
    ret
.Lbudget_expected_tls:
    mov     r10, r11
    and     r10d, 3
    lea     rdx, [rip + .Ltls_offsets]
    movzx   r10d, byte ptr [rdx+r10]
    add     r10, [rip + .Luser_run_rip]
    lea     rdx, [r11+1]
    shr     rdx, 2
    ret

.Ltls_offsets:
    .byte 0, 9, 18, 21
.Ltls_fixture:
    .byte 0x64,0x48,0xff,0x04,0x25,0,0,0,0
    .byte 0x65,0x48,0xff,0x04,0x25,0,0,0,0
    .byte 0x49,0xff,0xc4,0xeb,0xe9,0x0f,0x0b
.Ltls_fixture_end:
.if .Ltls_fixture_end - .Ltls_fixture != LOOP_CODE_LENGTH
.error "TLS fixture length mismatch"
.endif

// Normalize error-code and no-error frames before using the shared
// CPL3/CR3/TSS validation. Never recover kernel-mode faults as user faults.
.Luser_fault_ud:
    mov     edi, 6
    xor     esi, esi
    jmp     .Luser_fault_classified
.Luser_fault_gp:
    mov     edi, 13
    mov     rsi, [rsp]
    add     rsp, 8
    jmp     .Luser_fault_classified
.Luser_fault_pf:
    mov     edi, 14
    mov     rsi, [rsp]
    add     rsp, 8
.Luser_fault_classified:
    cld
    call    .Luser_validate_frame
    cmp     qword ptr [rip + .Lsyscall_mode], 5
    jne     .Luser_fault_unexpected
    test    qword ptr [rsp+16], 0x3200
    jnz     .Luser_fault_unexpected
    mov     rdx, cr2
    mov     rcx, [rsp]
    mov     r8, [rsp+24]
    call    .Lfault_stage
    test    eax, eax
    jz      .Luser_fault_unexpected
    jmp     .Lsyscall_publish
.Luser_fault_unexpected:
    mov     eax, 16
    jmp     .Luser_restore

// Pure verification/staging helper. RDI vector, RSI error code, RDX CR2,
// RCX saved RIP, R8 saved RSP. No user address is dereferenced here.
.Lfault_stage:
    xor     eax, eax
    cmp     qword ptr [rip + .Lsyscall_mode], 5
    jne     .Lfault_stage_done
    cmp     rdi, [rip + .Lfault_vector]
    jne     .Lfault_stage_done
    cmp     rcx, [rip + .Lfault_rip]
    jne     .Lfault_stage_done
    cmp     r8, [rip + .Luser_run_usp]
    jne     .Lfault_stage_done
    cmp     qword ptr [rip + .Lsyscall_output_count], 0
    jne     .Lfault_stage_done
    cmp     edi, 14
    je      .Lfault_stage_page
    cmp     edi, 6
    je      .Lfault_stage_zero_error
    cmp     edi, 13
    jne     .Lfault_stage_done
.Lfault_stage_zero_error:
    test    rsi, rsi
    jnz     .Lfault_stage_done
    jmp     .Lfault_stage_valid
.Lfault_stage_page:
    // P=0, W/R=0, U/S=1: the verified uncommitted stack guard.
    cmp     rsi, 4
    jne     .Lfault_stage_done
    and     r8, -4096
    sub     r8, 8192
    cmp     rdx, r8
    jne     .Lfault_stage_done
.Lfault_stage_valid:
    mov     [rip + .Lsyscall_output], dil
    mov     qword ptr [rip + .Lsyscall_output_count], 1
    mov     eax, 1
.Lfault_stage_done:
    ret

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
.Luser_bad_tls_code:
    mov     eax, 24
    jmp     .Luser_restore
.Luser_bad_tls_state:
    mov     eax, 25
    jmp     .Luser_restore
.Luser_bad_tls_capture:
    mov     eax, 26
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
    // XRSTOR requires the scoped XCR0/OSXSAVE to remain active.
    // Restore the complete kernel image first, then XCR0, then CR4.
    // This order also covers configuration refusal before FP activation.
    call    .Lbudget_fx_end
    call    .Lbudget_scope_end
    mov     rax, [rip + .Luser_run_cr4]
    mov     cr4, rax
    mov     rdx, cr4
    cmp     rdx, rax
    jne     .Luser_failstop
    mov     rax, [rip + .Luser_run_cr2]
    mov     cr2, rax
    cmp     qword ptr [rip + .Lbudget_debug_active], 0
    je      .Lbudget_debug_restored
    mov     rax, [rip + .Lbudget_saved_dr6]
    mov     dr6, rax
    mov     rdx, dr6
    cmp     rdx, rax
    jne     .Luser_failstop
    mov     qword ptr [rip + .Lbudget_debug_active], 0
.Lbudget_debug_restored:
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
    // Verify exact original FS/GS selectors and MSR bases before managed
    // code or ordinary interrupt handling can run again.
    xor     eax, eax
    mov     ax, fs
    cmp     ax, [rip + .Luser_run_fssel]
    jne     .Luser_failstop
    mov     ax, gs
    cmp     ax, [rip + .Luser_run_gssel]
    jne     .Luser_failstop
    mov     ecx, 0xc0000100
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    cmp     rax, [rip + .Luser_run_fs]
    jne     .Luser_failstop
    mov     ecx, 0xc0000101
    rdmsr
    shl     rdx, 32
    or      rax, rdx
    cmp     rax, [rip + .Luser_run_gs]
    jne     .Luser_failstop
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
    // Publish only after both the original CPU configuration and IDT
    // were read back. The managed caller resets this word before entry.
    cmp     r9d, 1
    jne     .Lbudget_restore_report_done
    mov     rax, [rip + .Lbudget_context]
    test    rax, rax
    jz      .Lbudget_restore_report_done
    mov     qword ptr [rax+240], 1
.Lbudget_restore_report_done:
    mov     eax, r9d
    jmp     .Luser_epilogue
.Lsyscall_cpu_missing:
    pop     rbx
.Lsyscall_no_support:
    mov     eax, 17
    jmp     .Luser_epilogue
.Lbudget_debug_busy:
    mov     eax, 20
    jmp     .Luser_epilogue
.Luser_no_tss:
    mov     eax, 12
.Luser_epilogue:
    mov     qword ptr [rip + .Lbudget_context], 0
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
.Luser_refuse_tls_profile:
    mov     eax, 23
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
// for the verified syscall profiles, with IRQs masked and private IDT installed.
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
    je      .Lsyscall_mode_valid
    cmp     qword ptr [rip + .Lsyscall_mode], 2
    je      .Lsyscall_mode_valid
    cmp     qword ptr [rip + .Lsyscall_mode], 3
    je      .Lsyscall_mode_valid
    cmp     qword ptr [rip + .Lsyscall_mode], 4
    je      .Lsyscall_mode_valid
    cmp     qword ptr [rip + .Lsyscall_mode], 6
    jne     .Luser_failstop
.Lsyscall_mode_valid:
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
    // Return RIP must still be inside the completely verified code.
    // The admitted code is immutable; no general executable admission yet.
    mov     r11, [rip + .Luser_run_rip]
    cmp     [rsp], r11
    jb      .Lsyscall_bad
    lea     rcx, [r11+SYSCALL_FIXTURE_CODE_LENGTH]
    cmp     qword ptr [rip + .Lsyscall_mode], 2
    jne     .Lsyscall_args_bound
    lea     rcx, [r11+PRINT_CODE_LENGTH]
    jmp     .Lsyscall_rip_bound
.Lsyscall_args_bound:
    cmp     qword ptr [rip + .Lsyscall_mode], 3
    jne     .Lsyscall_exit_bound
    lea     rcx, [r11+ARGS_CODE_LENGTH]
    jmp     .Lsyscall_rip_bound
.Lsyscall_exit_bound:
    cmp     qword ptr [rip + .Lsyscall_mode], 4
    jne     .Lsyscall_script_bound
    lea     rcx, [r11+EXIT_CODE_LENGTH]
    jmp     .Lsyscall_rip_bound
.Lsyscall_script_bound:
    cmp     qword ptr [rip + .Lsyscall_mode], 6
    jne     .Lsyscall_rip_bound
    mov     rcx, [rip + .Lscript_code_end]
.Lsyscall_rip_bound:
    cmp     [rsp], rcx
    jae     .Lsyscall_bad

    // Dispatch by syscall number, not call sequence or specific call site.
    test    rax, rax
    jz      .Lsyscall_dispatch_read
    cmp     rax, 1
    je      .Lsyscall_dispatch_write
    cmp     rax, 60
    je      .Lsyscall_exit
    mov     rax, -38                 // ENOSYS
    jmp     .Lsyscall_return

.Lsyscall_dispatch_read:
    cmp     qword ptr [rip + .Lsyscall_mode], 1
    je      .Lsyscall_read_diagnostic
    mov     rax, -38
    jmp     .Lsyscall_return
.Lsyscall_read_diagnostic:
    call    .Lsyscall_read
    jmp     .Lsyscall_return

.Lsyscall_dispatch_write:
    cmp     qword ptr [rip + .Lsyscall_mode], 4
    jne     .Lsyscall_write_allowed
    mov     rax, -38
    jmp     .Lsyscall_return
.Lsyscall_write_allowed:
    call    .Lsyscall_write
    jmp     .Lsyscall_return

// Live bounded copy from the verified RX fixture or the two owned RW/NX
// stack pages. Core validates both actual stack leaves and the guard before
// admission; this fixed BSP-only root cannot be remapped while executing. No untrusted
// pointer is dereferenced until the *whole* range has been checked; the
// subtraction form avoids overflowing address + length.
// RDI=fd, RSI=user pointer, RDX=count. Preserve all user GPRs except
// RAX (result) and the architectural SYSCALL clobbers RCX/R11.
.Lsyscall_write:
    cmp     qword ptr [rip + .Lsyscall_mode], 6
    je      .Lscript_write
    cmp     rdi, 1
    jne     .Lsyscall_ebadf
    test    rdx, rdx
    jz      .Lsyscall_empty
    cmp     qword ptr [rip + .Lsyscall_mode], 2
    je      .Lprint_write
    cmp     qword ptr [rip + .Lsyscall_mode], 3
    je      .Largs_write
    mov     r11, [rip + .Luser_run_rip]
    cmp     rsi, r11
    jb      .Lsyscall_check_stack
    lea     rcx, [r11+SYSCALL_FIXTURE_LENGTH]
    cmp     rsi, rcx
    jb      .Lsyscall_validate_range
.Lsyscall_check_stack:
    // The initial SP is in the second verified stack page, and the
    // user fixture never changes it. Use the saved admitted SP, not RSI
    // or a user-provided range. Both bounds are page aligned.
    mov     r11, [rip + .Luser_run_usp]
    and     r11, -4096
    lea     rcx, [r11+4096]
    sub     r11, 4096
    cmp     rsi, r11
    jb      .Lsyscall_efault
    cmp     rsi, rcx
    jae     .Lsyscall_efault
.Lsyscall_validate_range:
    sub     rcx, rsi
    cmp     rdx, rcx
    ja      .Lsyscall_efault
    mov     rcx, 15
    sub     rcx, [rip + .Lsyscall_output_count]
    cmp     rdx, rcx
    ja      .Lsyscall_enospc
    jmp     .Lsyscall_copy_write
// Generic bounded write for structurally admitted scripts. Both console
// streams are captured in execution order; no user pointer can escape data.
.Lscript_write:
    cmp     rdi, 1
    je      .Lscript_write_fd
    cmp     rdi, 2
    jne     .Lsyscall_ebadf
.Lscript_write_fd:
    test    rdx, rdx
    jz      .Lsyscall_empty
    mov     r11, [rip + .Luser_run_rip]
    add     r11, SCRIPT_DATA_OFFSET
    cmp     rsi, r11
    jb      .Lsyscall_efault
    mov     rcx, r11
    add     rcx, [rip + .Lscript_data_length]
    cmp     rsi, rcx
    jae     .Lsyscall_efault
    sub     rcx, rsi
    cmp     rdx, rcx
    ja      .Lsyscall_efault
    mov     rcx, PRINT_MAX_BYTES
    sub     rcx, [rip + .Lsyscall_output_count]
    cmp     rdx, rcx
    ja      .Lsyscall_enospc
    jmp     .Lsyscall_copy_write
.Lprint_write:
    mov     r11, [rip + .Luser_run_rip]
    lea     rcx, [r11+PRINT_CODE_LENGTH]
    cmp     rsi, rcx
    jne     .Lsyscall_efault
    cmp     rdx, [rip + .Lsyscall_print_length]
    jne     .Lsyscall_efault
    cmp     qword ptr [rip + .Lsyscall_output_count], 0
    jne     .Lsyscall_enospc
    jmp     .Lsyscall_copy_write
.Largs_write:
    // Each write must match the next validated argv string or the single
    // immutable RX newline. Preserve all user GPRs except RCX/R11/RAX.
    mov     rcx, [rip + .Lsyscall_print_length]
    sub     rcx, [rip + .Lsyscall_output_count]
    cmp     rdx, rcx
    ja      .Lsyscall_enospc
    mov     rcx, [rip + .Largs_next]
    cmp     rcx, [rip + .Largs_count]
    jae     .Lsyscall_efault
    cmp     qword ptr [rip + .Largs_separator], 0
    jne     .Largs_write_separator
    lea     r11, [rip + .Largs_pointers]
    cmp     rsi, [r11+rcx*8]
    jne     .Lsyscall_efault
    lea     r11, [rip + .Largs_lengths]
    cmp     rdx, [r11+rcx*8]
    jne     .Lsyscall_efault
    mov     qword ptr [rip + .Largs_separator], 1
    jmp     .Lsyscall_copy_write
.Largs_write_separator:
    mov     r11, [rip + .Luser_run_rip]
    add     r11, ARGS_CODE_LENGTH
    cmp     rsi, r11
    jne     .Lsyscall_efault
    cmp     rdx, 1
    jne     .Lsyscall_efault
    mov     qword ptr [rip + .Largs_separator], 0
    inc     qword ptr [rip + .Largs_next]
.Lsyscall_copy_write:
    push    rdi
    push    rsi
    lea     rdi, [rip + .Lsyscall_output]
    add     rdi, [rip + .Lsyscall_output_count]
    mov     rcx, rdx
    cld
    rep movsb
    pop     rsi
    pop     rdi
    add     [rip + .Lsyscall_output_count], rdx
    mov     rax, rdx
    ret
.Lsyscall_empty:
    xor     eax, eax
    ret
.Lsyscall_ebadf:
    mov     rax, -9                  // EBADF
    ret
.Lsyscall_efault:
    mov     rax, -14                 // EFAULT
    ret
.Lsyscall_enospc:
    mov     rax, -28                 // ENOSPC (diagnostic staging only)
    ret

// Adapted from Cosmospolitan 0.2.79 X64UserMemoryValidation and
// cabi_dispatch.c console-read policy: check complete destination range,
// enforce ownership/permissions and copy only bytes actually received.
// Diagnostic read(0, buffer, count) uses a kernel-owned immutable stream,
// not real keyboard input. The two stack pages are verified before entry.
.Lsyscall_read:
    test    rdi, rdi
    jne     .Lsyscall_ebadf
    test    rdx, rdx
    jz      .Lsyscall_empty
    mov     r11, [rip + .Luser_run_usp]
    and     r11, -4096
    lea     rcx, [r11+4096]
    sub     r11, 4096
    cmp     rsi, r11
    jb      .Lsyscall_efault
    cmp     rsi, rcx
    jae     .Lsyscall_efault
    sub     rcx, rsi
    cmp     rdx, rcx
    ja      .Lsyscall_efault
    mov     rax, 8
    sub     rax, [rip + .Lsyscall_input_cursor]
    cmp     rax, rdx
    cmova   rax, rdx
    test    rax, rax
    jz      .Lsyscall_empty
    push    rdi
    push    rsi
    mov     rdi, rsi
    lea     rsi, [rip + .Lsyscall_input]
    add     rsi, [rip + .Lsyscall_input_cursor]
    mov     rcx, rax
    cld
    rep movsb
    pop     rsi
    pop     rdi
    add     [rip + .Lsyscall_input_cursor], rax
    ret

.Lsyscall_exit:
    cmp     qword ptr [rip + .Lsyscall_mode], 6
    je      .Lscript_exit
    cmp     qword ptr [rip + .Lsyscall_mode], 4
    je      .Lexit_status
    // The user fixture checks all return values and exits nonzero on any
    // mismatch. Publish staging only after successful completion.
    test    rdi, rdi
    jne     .Lsyscall_bad
    cmp     qword ptr [rip + .Lsyscall_mode], 2
    je      .Lprint_exit
    cmp     qword ptr [rip + .Lsyscall_mode], 3
    jne     .Lsyscall_diagnostic_exit
    mov     rcx, [rip + .Largs_count]
    cmp     [rip + .Largs_next], rcx
    jne     .Lsyscall_bad
    cmp     qword ptr [rip + .Largs_separator], 0
    jne     .Lsyscall_bad
    jmp     .Lprint_exit
.Lsyscall_diagnostic_exit:
    cmp     qword ptr [rip + .Lsyscall_output_count], 15
    jne     .Lsyscall_bad
    cmp     qword ptr [rip + .Lsyscall_input_cursor], 8
    jne     .Lsyscall_bad
    jmp     .Lsyscall_publish
.Lprint_exit:
    mov     rcx, [rip + .Lsyscall_print_length]
    cmp     [rip + .Lsyscall_output_count], rcx
    jne     .Lsyscall_bad
    jmp     .Lsyscall_publish
.Lscript_exit:
    call    .Lscript_stage_exit
    test    eax, eax
    jz      .Lsyscall_bad
    jmp     .Lsyscall_publish
.Lscript_stage_exit:
    xor     eax, eax
    cmp     rdi, 255
    ja      .Lscript_stage_done
    cmp     rdi, [rip + .Lscript_exit_code]
    jne     .Lscript_stage_done
    mov     rcx, [rip + .Lscript_data_length]
    cmp     rcx, [rip + .Lsyscall_output_count]
    jne     .Lscript_stage_done
    mov     [rip + .Lscript_captured_exit], dil
    mov     eax, 1
.Lscript_stage_done:
    ret
.Lexit_status:
    call    .Lexit_stage
    test    eax, eax
    jz      .Lsyscall_bad
    jmp     .Lsyscall_publish
// Capture the real syscall argument, never use it as the native success flag.
.Lexit_stage:
    xor     eax, eax
    cmp     rdi, 255
    ja      .Lexit_stage_done
    cmp     rdi, [rip + .Lexit_expected]
    jne     .Lexit_stage_done
    cmp     qword ptr [rip + .Lsyscall_output_count], 0
    jne     .Lexit_stage_done
    mov     [rip + .Lsyscall_output], dil
    mov     qword ptr [rip + .Lsyscall_output_count], 1
    mov     eax, 1
.Lexit_stage_done:
    ret
.Lsyscall_publish:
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
// successful exit with a full staging buffer may publish the captured bytes.
_native_cpu_copy_syscall_output:
    xor     eax, eax
    cmp     qword ptr [rip + .Luser_run_active], 0
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lsyscall_msr_active], 0
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lbudget_debug_active], 0
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lsyscall_phase], 3
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lsyscall_mode], 2
    je      .Lprint_copy_output
    cmp     qword ptr [rip + .Lsyscall_mode], 3
    je      .Lprint_copy_output
    cmp     qword ptr [rip + .Lsyscall_mode], 4
    je      .Lexit_copy_output
    cmp     qword ptr [rip + .Lsyscall_mode], 5
    je      .Lexit_copy_output
    cmp     qword ptr [rip + .Lsyscall_mode], 7
    je      .Lexit_copy_output
    cmp     qword ptr [rip + .Lsyscall_mode], 6
    je      .Lscript_copy_output
    cmp     qword ptr [rip + .Lsyscall_mode], 1
    jne     .Lsyscall_copy_done
    cmp     rsi, 15
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lsyscall_output_count], 15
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
    jmp     .Lsyscall_copy_reset
// Envelope: actual status byte, little-endian output length, 512-byte
// payload (zero padded). Publish once, including zero-output programs.
.Lscript_copy_output:
    cmp     rsi, SCRIPT_CAPTURE_BYTES
    jne     .Lsyscall_copy_done
    mov     rcx, [rip + .Lsyscall_output_count]
    cmp     rcx, PRINT_MAX_BYTES
    ja      .Lsyscall_copy_done
    cmp     rcx, [rip + .Lscript_data_length]
    jne     .Lsyscall_copy_done
    mov     r8, rdi
    mov     ecx, SCRIPT_CAPTURE_BYTES
    cld
    rep stosb
    mov     rdi, r8
    mov     al, [rip + .Lscript_captured_exit]
    stosb
    mov     rcx, [rip + .Lsyscall_output_count]
    mov     [rdi], cx
    add     rdi, 2
    lea     rsi, [rip + .Lsyscall_output]
    rep movsb
    mov     eax, SCRIPT_CAPTURE_BYTES
    jmp     .Lsyscall_copy_reset
.Lexit_copy_output:
    cmp     rsi, 1
    jne     .Lsyscall_copy_done
    cmp     qword ptr [rip + .Lsyscall_output_count], 1
    jne     .Lsyscall_copy_done
    mov     cl, [rip + .Lsyscall_output]
    mov     [rdi], cl
    mov     eax, 1
    jmp     .Lsyscall_copy_reset
.Lprint_copy_output:
    cmp     rsi, PRINT_MAX_BYTES
    jne     .Lsyscall_copy_done
    mov     rcx, [rip + .Lsyscall_print_length]
    test    rcx, rcx
    jz      .Lsyscall_copy_done
    cmp     rcx, PRINT_MAX_BYTES
    ja      .Lsyscall_copy_done
    cmp     rcx, [rip + .Lsyscall_output_count]
    jne     .Lsyscall_copy_done
    mov     r8, rdi
    mov     ecx, PRINT_MAX_BYTES
    cld
    rep stosb
    mov     rdi, r8
    lea     rsi, [rip + .Lsyscall_output]
    mov     rcx, [rip + .Lsyscall_output_count]
    rep movsb
    mov     eax, PRINT_MAX_BYTES
.Lsyscall_copy_reset:
    mov     qword ptr [rip + .Lsyscall_phase], 0
    mov     qword ptr [rip + .Lsyscall_output_count], 0
.Lsyscall_copy_done:
    ret

// Bounded print ABI: all instructions fixed, except message length.
.Lprint_fixture_prefix:
    .byte 0xb8,1,0,0,0,0xbf,1,0,0,0,0x48,0x8d,0x35,25,0,0,0,0xba
.Lprint_fixture_prefix_end:
.Lprint_fixture_suffix:
    .byte 0x0f,0x05,0x31,0xff,0x48,0x39,0xd0,0x40,0x0f,0x95,0xc7
    .byte 0xb8,60,0,0,0,0x0f,0x05,0x0f,0x0b
.Lprint_fixture_suffix_end:
.if (.Lprint_fixture_prefix_end-.Lprint_fixture_prefix) != 18
.error "print prefix size mismatch"
.endif
.if (.Lprint_fixture_suffix_end-.Lprint_fixture_suffix) != PRINT_CODE_LENGTH-22
.error "print suffix size mismatch"
.endif

// Fault-only fixture, assembled from docs/userland/fixtures/native-fault.s.
.Lfault_fixture:
    .byte 0x48,0x8b,0x74,0x24,0x10,0x80,0x3e,0x75,0x74,0x18,0x80,0x3e
    .byte 0x67,0x74,0x15,0x48,0x89,0xe0,0x48,0x25,0x00,0xf0,0xff,0xff
    .byte 0x48,0x2d,0x00,0x20,0x00,0x00,0x8a,0x00,0x0f,0x0b,0x0f,0x0b
    .byte 0xf4,0x0f,0x0b
.Lfault_fixture_end:
.if (.Lfault_fixture_end-.Lfault_fixture) != FAULT_CODE_LENGTH
.error "fault fixture size mismatch"
.endif

// Exit status fixture, assembled from docs/userland/fixtures/native-exit.s.
.Lexit_fixture:
    .byte 0x48,0x8b,0x74,0x24,0x10,0x31,0xff,0x31,0xc9,0x0f,0xb6,0x14
    .byte 0x0e,0x85,0xd2,0x74,0x1e,0x83,0xf9,0x03,0x73,0x1f,0x83,0xea
    .byte 0x30,0x83,0xfa,0x09,0x77,0x17,0x6b,0xff,0x0a,0x01,0xd7,0x81
    .byte 0xff,0xff,0x00,0x00,0x00,0x77,0x0a,0xff,0xc1,0xeb,0xda,0x85
    .byte 0xc9,0x74,0x02,0xeb,0x05,0xbf,0xff,0x00,0x00,0x00,0xb8,0x3c
    .byte 0x00,0x00,0x00,0x0f,0x05,0x0f,0x0b
.Lexit_fixture_end:
.if (.Lexit_fixture_end-.Lexit_fixture) != EXIT_CODE_LENGTH
.error "exit fixture size mismatch"
.endif

// argv reader, assembled from docs/userland/fixtures/native-args.s.
.Largs_fixture:
    .byte 0x4c,0x8b,0x24,0x24,0x41,0xbd,0x01,0x00,0x00,0x00,0x4a,0x8b
    .byte 0x74,0xec,0x08,0x31,0xd2,0x81,0xfa,0x00,0x02,0x00,0x00,0x73
    .byte 0x0a,0x80,0x3c,0x16,0x00,0x74,0x04,0xff,0xc2,0xeb,0xee,0xb8
    .byte 0x01,0x00,0x00,0x00,0xbf,0x01,0x00,0x00,0x00,0x0f,0x05,0x48
    .byte 0x39,0xd0,0x75,0x29,0x48,0x8d,0x35,0x30,0x00,0x00,0x00,0xba
    .byte 0x01,0x00,0x00,0x00,0xb8,0x01,0x00,0x00,0x00,0xbf,0x01,0x00
    .byte 0x00,0x00,0x0f,0x05,0x48,0x39,0xd0,0x75,0x0c,0x49,0xff,0xc5
    .byte 0x4d,0x39,0xe5,0x72,0xb1,0x31,0xff,0xeb,0x05,0xbf,0x01,0x00
    .byte 0x00,0x00,0xb8,0x3c,0x00,0x00,0x00,0x0f,0x05,0x0f,0x0b,0x0a
.Largs_fixture_end:
.if (.Largs_fixture_end-.Largs_fixture) != ARGS_CODE_LENGTH+1
.error "argv fixture size mismatch"
.endif

// Bytes of the bidirectional diagnostic. Must match the System fixture.
.Lsyscall_fixture:
    .byte 0xb8,0x01,0x00,0x00,0x00,0xbf,0x01,0x00,0x00,0x00,0x48,0x8d
    .byte 0x35,0xf0,0x01,0x00,0x00,0xba,0x07,0x00,0x00,0x00,0x0f,0x05
    .byte 0x48,0x83,0xf8,0x07,0x0f,0x85,0xd1,0x01,0x00,0x00,0xb8,0x01
    .byte 0x00,0x00,0x00,0xbf,0x63,0x00,0x00,0x00,0xba,0x01,0x00,0x00
    .byte 0x00,0x0f,0x05,0x48,0x83,0xf8,0xf7,0x0f,0x85,0xb6,0x01,0x00
    .byte 0x00,0xb8,0x01,0x00,0x00,0x00,0xbf,0x01,0x00,0x00,0x00,0x31
    .byte 0xf6,0x0f,0x05,0x48,0x83,0xf8,0xf2,0x0f,0x85,0x9e,0x01,0x00
    .byte 0x00,0xb8,0x01,0x00,0x00,0x00,0x31,0xd2,0x0f,0x05,0x48,0x85
    .byte 0xc0,0x0f,0x85,0x8c,0x01,0x00,0x00,0xb8,0x01,0x00,0x00,0x00
    .byte 0x48,0x8d,0x35,0x9c,0x01,0x00,0x00,0xba,0x02,0x00,0x00,0x00
    .byte 0x0f,0x05,0x48,0x83,0xf8,0xf2,0x0f,0x85,0x6f,0x01,0x00,0x00
    .byte 0x49,0x89,0xe4,0x49,0x81,0xe4,0x00,0xf0,0xff,0xff,0xb8,0x01
    .byte 0x00,0x00,0x00,0x49,0x8d,0xb4,0x24,0xff,0xef,0xff,0xff,0xba
    .byte 0x02,0x00,0x00,0x00,0x0f,0x05,0x48,0x83,0xf8,0xf2,0x0f,0x85
    .byte 0x47,0x01,0x00,0x00,0xb8,0x01,0x00,0x00,0x00,0x49,0x8d,0xb4
    .byte 0x24,0xff,0x0f,0x00,0x00,0xba,0x02,0x00,0x00,0x00,0x0f,0x05
    .byte 0x48,0x83,0xf8,0xf2,0x0f,0x85,0x29,0x01,0x00,0x00,0x31,0xc0
    .byte 0x31,0xff,0x48,0x8d,0x35,0x2c,0x01,0x00,0x00,0xba,0x01,0x00
    .byte 0x00,0x00,0x0f,0x05,0x48,0x83,0xf8,0xf2,0x0f,0x85,0x0d,0x01
    .byte 0x00,0x00,0x31,0xc0,0x49,0x8d,0xb4,0x24,0xff,0xef,0xff,0xff
    .byte 0xba,0x02,0x00,0x00,0x00,0x0f,0x05,0x48,0x83,0xf8,0xf2,0x0f
    .byte 0x85,0xf2,0x00,0x00,0x00,0x31,0xc0,0x49,0x8d,0xb4,0x24,0xff
    .byte 0x0f,0x00,0x00,0xba,0x02,0x00,0x00,0x00,0x0f,0x05,0x48,0x83
    .byte 0xf8,0xf2,0x0f,0x85,0xd7,0x00,0x00,0x00,0x31,0xc0,0x31,0xf6
    .byte 0x0f,0x05,0x48,0x83,0xf8,0xf2,0x0f,0x85,0xc7,0x00,0x00,0x00
    .byte 0x31,0xc0,0x31,0xd2,0x0f,0x05,0x48,0x85,0xc0,0x0f,0x85,0xb8
    .byte 0x00,0x00,0x00,0x31,0xc0,0xbf,0x63,0x00,0x00,0x00,0x49,0x8d
    .byte 0x74,0x24,0xfc,0xba,0x08,0x00,0x00,0x00,0x0f,0x05,0x48,0x83
    .byte 0xf8,0xf7,0x0f,0x85,0x9b,0x00,0x00,0x00,0x31,0xc0,0x31,0xff
    .byte 0x49,0x8d,0x74,0x24,0xfc,0x48,0xc7,0x06,0x00,0x00,0x00,0x00
    .byte 0xba,0x02,0x00,0x00,0x00,0x0f,0x05,0x48,0x83,0xf8,0x02,0x75
    .byte 0x7e,0x31,0xc0,0x49,0x8d,0x74,0x24,0xfe,0xba,0x08,0x00,0x00
    .byte 0x00,0x0f,0x05,0x48,0x83,0xf8,0x06,0x75,0x6a,0x31,0xc0,0x49
    .byte 0x8d,0x74,0x24,0xfc,0xba,0x08,0x00,0x00,0x00,0x0f,0x05,0x48
    .byte 0x85,0xc0,0x75,0x57,0x48,0xb8,0x43,0x6f,0x73,0x6d,0x6f,0x73
    .byte 0x21,0x0a,0x48,0x39,0x06,0x75,0x48,0xb8,0x01,0x00,0x00,0x00
    .byte 0xbf,0x01,0x00,0x00,0x00,0xba,0x08,0x00,0x00,0x00,0x0f,0x05
    .byte 0x48,0x83,0xf8,0x08,0x75,0x31,0xb8,0x01,0x00,0x00,0x00,0x48
    .byte 0x8d,0x35,0x33,0x00,0x00,0x00,0xba,0x01,0x00,0x00,0x00,0x0f
    .byte 0x05,0x48,0x83,0xf8,0xe4,0x75,0x18,0xb8,0xff,0xff,0xff,0x7f
    .byte 0x0f,0x05,0x48,0x83,0xf8,0xda,0x75,0x0b,0x31,0xff,0xb8,0x3c
    .byte 0x00,0x00,0x00,0x0f,0x05,0x0f,0x0b,0xbf,0x01,0x00,0x00,0x00
    .byte 0xb8,0x3c,0x00,0x00,0x00,0x0f,0x05,0x0f,0x0b
.Lsyscall_fixture_message:
    .byte 0x48,0x65,0x6c,0x6c,0x6f,0x2c,0x20,0x43,0x6f,0x73,0x6d,0x6f
    .byte 0x73,0x21,0x0a
.Lsyscall_fixture_end:
.if (.Lsyscall_fixture_end-.Lsyscall_fixture) != SYSCALL_FIXTURE_LENGTH
    .error "SYSCALL fixture length mismatch"
.endif
.if (.Lsyscall_fixture_message-.Lsyscall_fixture) != SYSCALL_FIXTURE_CODE_LENGTH
    .error "SYSCALL fixture code length mismatch"
.endif

// Kernel-side input bytes, outside the user fixture.
.Lsyscall_input:
    .ascii "Cosmos!\n"
.Lsyscall_input_end:
.if (.Lsyscall_input_end-.Lsyscall_input) != 8
    .error "SYSCALL diagnostic input length mismatch"
.endif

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
.Luser_run_cr2: .zero 8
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
.Lsyscall_input_cursor: .zero 8
.Lsyscall_output_count: .zero 8
.Lsyscall_print_length: .zero 8
.Largs_count: .zero 8
.Largs_next: .zero 8
.Largs_separator: .zero 8
.Lexit_expected: .quad 0
.Lfault_vector: .zero 8
.Lfault_rip: .zero 8
.Lbudget_tls_mode: .zero 8
.Lbudget_context: .zero 8
.Lbudget_prior: .zero 8
.Lbudget_limit: .zero 8
.Lbudget_steps: .zero 8
.Lbudget_saved_r11: .zero 8
.Lbudget_saved_dr6: .zero 8
.Lbudget_debug_active: .zero 8
.Lbudget_fx_active: .zero 8
.Lbudget_scope_active: .zero 8
.Lbudget_scope_changed: .zero 8
.Lbudget_scope_old: .zero 8
.balign 8
.Lbudget_xstate_meta:
.Lbudget_xstate_mask: .zero 8
.Lbudget_xstate_size: .zero 8
.Lbudget_xstate_offsets: .zero 32
.balign 64
.Lbudget_kernel_fx: .zero BUDGET_XSTATE_BYTES
.balign 8
.Lscript_data_length: .zero 8
.Lscript_code_end: .zero 8
.Lscript_exit_code: .zero 8
.Lscript_captured_exit: .zero 1
.balign 8
.Largs_pointers: .zero ARGS_MAX_COUNT*8
.Largs_lengths: .zero ARGS_MAX_COUNT*8
.Lsyscall_output: .zero PRINT_MAX_BYTES
.text
