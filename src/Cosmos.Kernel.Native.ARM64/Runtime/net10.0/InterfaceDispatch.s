// Interface dispatch stubs for Cosmos OS (ARM64)
//
// Modeled after the upstream NativeAOT UniversalTransition thunk.
// We must save ALL AAPCS64 argument registers (integer x0-x7 and
// FP d0-d7) before calling RhpCidResolve, and x8 with them (the
// address a result too large for registers is written at), then
// restore them so the resolved target method receives the original
// arguments intact.

.global RhpInitialDynamicInterfaceDispatch

// External C# function
.extern RhpCidResolve

// The calls resolved so far: 4096 entries of 32 bytes (cell, type, target,
// sequence), each at the index a hash of its cell and its type gives.
// CachedInterfaceDispatch.Remember writes them, the sequence odd meanwhile;
// the stub below reads them without a lock.
.bss
.balign 64
g_interfaceDispatchCache:
    .zero 4096 * 32

.text
.align 4

// Dispatch on an interface: the target from the cache of resolved calls,
// else resolved by RhpCidResolve (which caches it). Every dispatch site
// calls it, its cell never changes.
//
// On entry (AAPCS64):
//   x0 = 'this' pointer (the object we're dispatching on)
//   x1-x7 = parameters to the interface method
//   d0-d7 = floating-point parameters
//   x8 = the address the method writes a result of more than 16 bytes at
//   x11 = pointer to the interface dispatch cell
//
// x9, x10, x12, x13 and x16 carry no argument: they are free until the target.
//
RhpInitialDynamicInterfaceDispatch:
    // The object's type. On a null this, the fault the caller expects.
    ldr     x9, [x0]

    // The cache entry of this cell and type, at
    // ((cell ^ type) * 0x9E3779B97F4A7C15) >> 52, times 32 (as Remember
    // computes it).
    eor     x10, x9, x11
    movz    x12, #0x7C15
    movk    x12, #0x7F4A, lsl #16
    movk    x12, #0x79B9, lsl #32
    movk    x12, #0x9E37, lsl #48
    mul     x10, x10, x12
    lsr     x10, x10, #52
    adrp    x12, g_interfaceDispatchCache
    add     x12, x12, :lo12:g_interfaceDispatchCache
    add     x12, x12, x10, lsl #5

    // A hit: the entry holds this cell and this type, and was not written
    // while it was read (its sequence even, and the same after). The first
    // read of the sequence is an acquire, and the reads of the entry are
    // ordered before the second one.
    add     x10, x12, #24
    ldar    x13, [x10]
    tbnz    x13, #0, .Lresolve
    ldr     x10, [x12]
    cmp     x10, x11
    b.ne    .Lresolve
    ldr     x10, [x12, #8]
    cmp     x10, x9
    b.ne    .Lresolve
    ldr     x16, [x12, #16]
    dmb     ishld
    ldr     x10, [x12, #24]
    cmp     x10, x13
    b.ne    .Lresolve
    br      x16

.Lresolve:
    // Allocate stack frame: 8 int regs (64) + LR (8) + x8 (8) + 8 FP regs (64) = 144 bytes
    // Frame is 16-byte aligned.
    sub     sp, sp, #144

    // Save all 8 integer argument registers
    stp     x0, x1, [sp, #0]
    stp     x2, x3, [sp, #16]
    stp     x4, x5, [sp, #32]
    stp     x6, x7, [sp, #48]

    // Save link register (return address) and x8, which the call below
    // is free to change
    stp     x30, x8, [sp, #64]

    // Save all 8 floating-point argument registers
    stp     d0, d1, [sp, #80]
    stp     d2, d3, [sp, #96]
    stp     d4, d5, [sp, #112]
    stp     d6, d7, [sp, #128]

    // Set up parameters for RhpCidResolve (AAPCS64):
    //   x0 = 'this' pointer (already in x0)
    //   x1 = dispatch cell pointer
    mov     x1, x11

    // Call RhpCidResolve to resolve the interface method
    // It returns the target method address in x0
    bl      RhpCidResolve

    // Save the resolved method address in a scratch register
    mov     x16, x0

    // Restore all 8 floating-point argument registers
    ldp     d0, d1, [sp, #80]
    ldp     d2, d3, [sp, #96]
    ldp     d4, d5, [sp, #112]
    ldp     d6, d7, [sp, #128]

    // Restore link register and x8
    ldp     x30, x8, [sp, #64]

    // Restore all 8 integer argument registers
    ldp     x6, x7, [sp, #48]
    ldp     x4, x5, [sp, #32]
    ldp     x2, x3, [sp, #16]
    ldp     x0, x1, [sp, #0]

    // Deallocate stack frame
    add     sp, sp, #144

    // Tail-call to the resolved method address (in x16)
    br      x16

// void* get_interface_dispatch_cache(void)
// The cache RhpInitialDynamicInterfaceDispatch looks calls up in, for
// CachedInterfaceDispatch.Remember to fill.
.global get_interface_dispatch_cache
get_interface_dispatch_cache:
    adrp    x0, g_interfaceDispatchCache
    add     x0, x0, :lo12:g_interfaceDispatchCache
    ret

// void* get_initial_dynamic_interface_dispatch(void)
// The stub RhNewInterfaceDispatchCell puts in the cells it creates at runtime
// (the type loader's generic dictionaries).
.global get_initial_dynamic_interface_dispatch
get_initial_dynamic_interface_dispatch:
    adrp    x0, RhpInitialDynamicInterfaceDispatch
    add     x0, x0, :lo12:RhpInitialDynamicInterfaceDispatch
    ret
