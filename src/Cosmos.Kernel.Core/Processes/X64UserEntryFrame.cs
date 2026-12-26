// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Processes;

// LAR returns access/flag bits in their architectural positions. Mask
// accessed, granularity and undefined result bits; never accept a conforming
// code segment or an expand-down/readonly stack segment.
internal static class X64UserDescriptors
{
    internal static bool IsUserCode(ulong selector, ulong rights) =>
        IsGdtSelector(selector, 3) && (rights & 0x60FE00) == 0x20FA00;

    internal static bool IsUserStack(ulong selector, ulong rights) =>
        IsGdtSelector(selector, 3) && (rights & 0x20FE00) == 0xF200;

    internal static bool IsBusyTss(ulong selector, ulong rights, ulong limit) =>
        IsGdtSelector(selector, 0) && (rights & 0xFF00) == 0x8B00 && limit >= 103;

    private static bool IsGdtSelector(ulong selector, ulong rpl) =>
        selector <= ushort.MaxValue && (selector & 7) == rpl && (selector & 0xFFF8) != 0;
}

// Exact IRETQ pop order. For a controlled future execution test IF stays
// clear and IOPL=0; arbitrary saved/kernel flags must never enter this frame.
// Construction alone does not authorize IRET: the CPU-local TSS stack,
// exception paths, isolation and return trampoline must also be installed.
internal readonly struct X64UserEntryFrame
{
    internal ulong Rip { get; }
    internal ulong Cs { get; }
    internal ulong Rflags { get; }
    internal ulong Rsp { get; }
    internal ulong Ss { get; }

    private X64UserEntryFrame(ulong rip, ulong cs, ulong rsp, ulong ss)
    {
        Rip = rip;
        Cs = cs;
        Rflags = 2;
        Rsp = rsp;
        Ss = ss;
    }

    internal static bool TryCreate(UserProcessContext context, ulong cs, ulong codeRights,
        ulong ss, ulong stackRights, out X64UserEntryFrame frame)
    {
        frame = default;
        const ulong userLimit = 0x0000800000000000;
        if (context.Architecture != UserProcessArchitecture.X64 ||
            context.EntryPoint < 4096 || context.EntryPoint >= userLimit ||
            context.StackPointer < 4096 || context.StackPointer >= userLimit ||
            (context.StackPointer & 15) != 0 ||
            !X64UserDescriptors.IsUserCode(cs, codeRights) ||
            !X64UserDescriptors.IsUserStack(ss, stackRights) || cs == ss)
        {
            return false;
        }

        frame = new X64UserEntryFrame(context.EntryPoint, cs, context.StackPointer, ss);
        return true;
    }

    internal bool TryWrite(Span<ulong> words)
    {
        if (words.Length != 5 || Rflags != 2)
        {
            return false;
        }
        words[0] = Rip;
        words[1] = Cs;
        words[2] = Rflags;
        words[3] = Rsp;
        words[4] = Ss;
        return true;
    }
}
