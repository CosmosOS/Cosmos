// Interface dispatch stubs for Cosmos OS (ARM64)
//
// Modeled after the upstream NativeAOT UniversalTransition thunk.
// We must save ALL AAPCS64 argument registers (integer x0-x7 and
// FP d0-d7) before calling RhpCidResolve, and x8 with them (the
// address a result too large for registers is written at), then
// restore them so the resolved target method receives the original
// arguments intact.

.global RhpInterfaceDispatch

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

// Dispatch on an interface: the target the cell holds when the object has
// the cell's type, else the one from the cache of resolved calls, else the
// one RhpCidResolve resolves (and caches). Every interface call site calls
// it with its own cell.
//
// On entry (AAPCS64):
//   x0 = 'this' pointer (the object we're dispatching on)
//   x1-x7 = parameters to the interface method
//   d0-d7 = floating-point parameters
//   x8 = the address the method writes a result of more than 16 bytes at
//   x11 = pointer to the interface dispatch cell
//
// The dispatch cell (zero until the site's first call) is:
//   [x11]     = the type of the object the cell resolved for first
//   [x11, #8] = the target resolved for it
//
// x9, x10, x12, x13 and x16 carry no argument: they are free until the target.
//
RhpInterfaceDispatch:
    // The object's type. On a null this, the exception the caller expects.
    ldr     x12, [x0]

    // The type the cell resolved for: jump to its target. RhpCidResolve
    // writes the target before the type, and the load-acquire of the type
    // orders the load of the target after it.
    ldar    x13, [x11]
    cmp     x12, x13
    bne     .Lcache
    ldr     x9, [x11, #8]
    br      x9

.Lcache:
    // The cache entry of this cell and type, at
    // ((cell ^ type) * 0x9E3779B97F4A7C15) >> 52, times 32 (as Remember
    // computes it).
    eor     x9, x12, x11
    movz    x10, #0x7C15
    movk    x10, #0x7F4A, lsl #16
    movk    x10, #0x79B9, lsl #32
    movk    x10, #0x9E37, lsl #48
    mul     x9, x9, x10
    lsr     x9, x9, #52
    adrp    x10, g_interfaceDispatchCache
    add     x10, x10, :lo12:g_interfaceDispatchCache
    add     x10, x10, x9, lsl #5

    // A hit: the entry holds this cell and this type, and was not written
    // while it was read (its sequence even, and the same after). The first
    // read of the sequence is an acquire, and the reads of the entry are
    // ordered before the second one.
    add     x9, x10, #24
    ldar    x13, [x9]
    tbnz    x13, #0, .Lresolve
    ldr     x9, [x10]
    cmp     x9, x11
    b.ne    .Lresolve
    ldr     x9, [x10, #8]
    cmp     x9, x12
    b.ne    .Lresolve
    ldr     x16, [x10, #16]
    dmb     ishld
    ldr     x9, [x10, #24]
    cmp     x9, x13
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
// The cache RhpInterfaceDispatch looks calls up in, for
// CachedInterfaceDispatch.Remember to fill.
.global get_interface_dispatch_cache
get_interface_dispatch_cache:
    adrp    x0, g_interfaceDispatchCache
    add     x0, x0, :lo12:g_interfaceDispatchCache
    ret
