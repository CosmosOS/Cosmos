// ARM64 write barriers of the .NET 11 JIT
//
// The JIT of .NET 11 keeps using x14 after the call, so the barriers leave
// it as it was, and copies reference fields without a byref barrier.
// The collector is neither generational nor concurrent, so a barrier is the
// store itself; RhpAssignRefArm64 adds the fence the heap's stores need.
// Cosmos.Kernel.Native.ARM64.props assembles the folder of the .NET the
// kernel targets.

.global RhpCheckedAssignRefArm64
.global RhpCheckedAssignRefAVLocation
.global RhpAssignRefArm64
.global RhpAssignRefAVLocation

.text
.align 4

// void RhpCheckedAssignRefArm64()
//
// Write barrier for assignments to locations that may not be on the managed heap
// (e.g., static fields, stack locations)
//
// On entry:
//   x14 : destination address
//   x15 : object reference to store
//
// On exit:
//   x14 : preserved: since .NET 11 the JIT keeps using it after the call
RhpCheckedAssignRefArm64:
RhpCheckedAssignRefAVLocation:
        // Store the object reference
        str     x15, [x14]
        ret

// void RhpAssignRefArm64()
//
// Write barrier for assignments to the managed heap
// Ensures proper memory ordering for concurrent GC
//
// On entry:
//   x14 : destination address (on managed heap)
//   x15 : object reference to store
//
// On exit:
//   x14 : preserved: since .NET 11 the JIT keeps using it after the call
RhpAssignRefArm64:
RhpAssignRefAVLocation:
        // Store the object reference
        str     x15, [x14]

        // Memory barrier to ensure stores are visible to other cores and GC
        dmb     ish                 // Inner shareable domain barrier (sufficient for ARM64)

        ret
