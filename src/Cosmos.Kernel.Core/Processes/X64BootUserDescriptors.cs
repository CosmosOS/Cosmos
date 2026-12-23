// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Processes;

// Builds the appended descriptors without replacing existing selector numbers.
// The native installer copies the existing GDT to permanently reserved memory
// and appends these four qwords (data, code, TSS-low, TSS-high).
internal readonly struct X64BootUserDescriptors
{
    internal const ulong UserData = 0x00CFF2000000FFFF;
    internal const ulong UserCode = 0x00AFFA000000FFFF;
    internal const ulong TssLimit = 103;
    internal const ulong TssBytes = 104;
    internal const ulong GdtBytes = 4096;
    internal const ulong StackBytes = 16384;
    private const ulong HighStart = 0xFFFF800000000000;

    internal ulong OldBytes { get; }
    internal ulong DataSelector => OldBytes | 3;
    internal ulong CodeSelector => (OldBytes + 8) | 3;
    internal ulong TssSelector => OldBytes + 16;
    internal ulong NewLimit => OldBytes + 31;
    internal ulong TssLow { get; }
    internal ulong TssHigh { get; }
    internal ulong StackTop { get; }

    private X64BootUserDescriptors(ulong bytes, ulong tss, ulong top)
    {
        OldBytes = bytes;
        TssLow = TssLimit | ((tss & 0xFFFFFF) << 16) | (0x89UL << 40) |
            ((tss & 0xFF000000) << 32);
        TssHigh = tss >> 32;
        StackTop = top;
    }

    internal static bool TryCreate(ulong oldLimit, ulong cs, ulong ss, ulong tr,
        ulong gdt, ulong tss, ulong stackBase, ulong stackTop, out X64BootUserDescriptors plan)
    {
        plan = default;
        if (oldLimit >= GdtBytes - 32 || (oldLimit & 7) != 7 ||
            !IsExistingSelector(cs, oldLimit, 8) || !IsExistingSelector(ss, oldLimit, 8) ||
            !IsExistingSelector(tr, oldLimit, 16) || cs == ss ||
            tr == cs || tr == ss || tr + 8 == cs || tr + 8 == ss ||
            !IsRange(gdt, GdtBytes, 4096) || !IsRange(tss, TssBytes, 16) ||
            !IsRange(stackBase, StackBytes, 4096) ||
            stackTop != stackBase + StackBytes || (stackTop & 15) != 0 ||
            Overlaps(gdt, GdtBytes, tss, TssBytes) ||
            Overlaps(gdt, GdtBytes, stackBase, StackBytes) ||
            Overlaps(tss, TssBytes, stackBase, StackBytes))
        {
            return false;
        }

        plan = new X64BootUserDescriptors(oldLimit + 1, tss, stackTop);
        return true;
    }

    private static bool IsExistingSelector(ulong selector, ulong limit, ulong size) =>
        selector >= 8 && (selector & 7) == 0 && selector <= limit &&
        limit - selector >= size - 1;

    private static bool IsRange(ulong start, ulong length, ulong alignment) =>
        start >= HighStart && (start & (alignment - 1)) == 0 && start <= ulong.MaxValue - length;

    private static bool Overlaps(ulong a, ulong aSize, ulong b, ulong bSize) =>
        a < b + bSize && b < a + aSize;

    // ABI for the native installer. All data is copied to permanent storage
    // before GDTR/TR are changed. No managed pointer is retained.
    internal bool TryWrite(Span<ulong> words)
    {
        if (OldBytes == 0 || words.Length != 8)
        {
            return false;
        }
        words[0] = OldBytes;
        words[1] = UserData;
        words[2] = UserCode;
        words[3] = TssLow;
        words[4] = TssHigh;
        words[5] = TssSelector;
        words[6] = NewLimit;
        words[7] = StackTop;
        return true;
    }
}
