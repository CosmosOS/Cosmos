// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Adapted from the Cosmospolitan CABI ELF loader (ProjectLithos).

namespace Cosmos.Kernel.System.Processes.Elf;

// The process/pager adapter will implement this contract when #3352/#3354 land.
// All operations target unpublished mappings, never dereference a user pointer.
// Map must create non-executable pages; Zero/Write use supervisor access.
// Rollback must undo every operation, including a partially failed Begin or Commit.
internal interface IElfImageTarget
{
    bool Begin();
    bool Map(ulong address, ulong bytes);
    bool Zero(ulong address, ulong bytes);
    bool Write(ulong address, ReadOnlySpan<byte> bytes);
    bool Protect(ulong address, ulong bytes, ElfSegmentFlags permissions);
    bool Commit(Elf64LoadPlan plan);
    void Rollback();
}

internal static class Elf64ImageLoader
{
    // Caller owns an immutable kernel-side snapshot of the executable for the
    // duration of the call. No operations are performed on invalid images.
    // Commit transfers ownership to the unpublished process, not to the scheduler.
    internal static ElfLoadStatus Load(ReadOnlySpan<byte> image, ElfLoadPolicy policy,
        IElfImageTarget target, out Elf64LoadPlan? plan)
    {
        plan = null;
        ElfLoadStatus status = Elf64Parser.Parse(image, policy, out Elf64LoadPlan? parsed);
        if (status != ElfLoadStatus.Success)
        {
            return status;
        }
        if (parsed is null)
        {
            return ElfLoadStatus.InvalidExecutable;
        }

        bool committed = false;
        try
        {
            if (!target.Begin())
            {
                return ElfLoadStatus.MappingFailed;
            }

            foreach (ElfLoadSegment segment in parsed.Segments)
            {
                // Clear all pages, including prefix/suffix padding and BSS.
                if (!target.Map(segment.PageStart, segment.PageBytes) ||
                    !target.Zero(segment.PageStart, segment.PageBytes) ||
                    (segment.FileSize != 0 && !target.Write(segment.VirtualAddress,
                        image.Slice((int)segment.FileOffset, (int)segment.FileSize))) ||
                    !target.Protect(segment.PageStart, segment.PageBytes, segment.Flags))
                {
                    return ElfLoadStatus.MappingFailed;
                }
            }

            if (!target.Commit(parsed))
            {
                return ElfLoadStatus.MappingFailed;
            }

            committed = true;
            plan = parsed;
            return ElfLoadStatus.Success;
        }
        finally
        {
            if (!committed)
            {
                target.Rollback();
            }
        }
    }
}
