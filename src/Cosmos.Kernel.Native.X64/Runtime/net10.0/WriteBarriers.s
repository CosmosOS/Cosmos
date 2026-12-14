// The x64 write barrier of the .NET 10 JIT that the runtime does not inline:
// the copy of one reference field. The JIT of .NET 11 copies reference fields
// without it. Cosmos.Kernel.Native.X64.props assembles the folder of the .NET
// the kernel targets.

.intel_syntax noprefix

.text

// RhpByRefAssignRef - Copy one reference field with write barrier
// Input:  RDI = pointer to destination
//         RSI = pointer to source
// Output: RDI advanced by 8, RSI advanced by 8
// ILC expects this to copy 8 bytes from [RSI] to [RDI] and advance both pointers
.global RhpByRefAssignRef
RhpByRefAssignRef:
    movsq                    // Copy 8 bytes: [RDI] = [RSI], then RDI+=8, RSI+=8
    ret
