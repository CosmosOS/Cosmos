// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class X64SharedKernelMappingsTest
{
    private const ulong Root = 0x800000;
    private const ulong Hhdm = 0xffff800000000000;
    private const ulong FirstNew = 0x1000000;

    private static ulong[] BootEntries()
    {
        var entries = new ulong[256];
        entries[0] = 0x801003;
        entries[255] = 0x802003;
        return entries;
    }

    [Test]
    public void AllUpperSlotsArePermanentSupervisorBranches()
    {
        ulong[] entries = BootEntries();
        int count = 0;
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => FirstNew + (ulong)count++ * 4096), Is.True);
        Assert.That(count, Is.EqualTo(254));
        Assert.That(entries[0], Is.EqualTo(0x801003UL));
        Assert.That(entries[255], Is.EqualTo(0x802003UL));
        Assert.That(entries.All(entry => (entry & 7UL) == 3UL), Is.True);
        Assert.That(entries.Distinct().Count(), Is.EqualTo(256));

        ulong[] saved = entries.ToArray();
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => throw new InvalidOperationException("Unexpected allocation")), Is.True);
        Assert.That(entries, Is.EqualTo(saved));
        Assert.That(X64SharedKernelMappings.Matches(saved, entries), Is.True);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(97)]
    [TestCase(253)]
    public void AllocationFailureRetainsPublishedBranchesAndRetryFillsOnlyHoles(int failAfter)
    {
        ulong[] entries = BootEntries();
        int count = 0;
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => count == failAfter ? 0 : FirstNew + (ulong)count++ * 4096), Is.False);
        Assert.That(entries.Count(entry => entry != 0), Is.EqualTo(2 + failAfter));
        ulong[] partial = entries.ToArray();

        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => FirstNew + (ulong)count++ * 4096), Is.True);
        Assert.That(count, Is.EqualTo(254));
        for (int i = 0; i < partial.Length; i++)
        {
            if (partial[i] != 0)
            {
                Assert.That(entries[i], Is.EqualTo(partial[i]));
            }
        }
        Assert.That(entries.Distinct().Count(), Is.EqualTo(256));
    }

    [TestCase(0x123000UL)]
    [TestCase(Root | 3UL)]
    [TestCase(0x900083UL)]
    [TestCase(3UL)]
    [TestCase(0x1000000000003UL)]
    public void InvalidExistingSlotFailsBeforeAnyAllocation(ulong bad)
    {
        ulong[] entries = BootEntries();
        entries[100] = bad;
        ulong[] before = entries.ToArray();
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => throw new InvalidOperationException("Unexpected allocation")), Is.False);
        Assert.That(entries, Is.EqualTo(before));
    }

    [TestCase(0UL)]
    [TestCase(Root)]
    [TestCase(0x801000UL)]
    [TestCase(FirstNew + 1)]
    [TestCase(0x1000000000000UL)]
    public void InvalidOrAliasedNewBranchIsNeverPublished(ulong physical)
    {
        ulong[] entries = BootEntries();
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48, _ => physical), Is.False);
        Assert.That(entries, Is.EqualTo(BootEntries()));
    }

    [Test]
    public void AbsentBootMappingsCannotBeInvented()
    {
        ulong[] entries = BootEntries();
        entries[0] = 0;
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => throw new InvalidOperationException("Unexpected allocation")), Is.False);
        entries = BootEntries();
        entries[255] = 0;
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => throw new InvalidOperationException("Unexpected allocation")), Is.False);
    }

    [TestCase(0)]
    [TestCase(255)]
    [TestCase(257)]
    public void DiagnosticRejectsWrongLowerHalfLength(int length)
    {
        Assert.That(X64SharedKernelMappings.HasNoPresentLowerEntries(new ulong[length]), Is.False);
    }

    [TestCase(0)]
    [TestCase(127)]
    [TestCase(255)]
    public void DiagnosticRejectsAnyPresentBootLowerEntry(int index)
    {
        var lower = new ulong[256];
        Assert.That(X64SharedKernelMappings.HasNoPresentLowerEntries(lower), Is.True);
        lower[index] = 0x123003;
        Assert.That(X64SharedKernelMappings.HasNoPresentLowerEntries(lower), Is.False);
        lower[index] = 0x123000;
        Assert.That(X64SharedKernelMappings.HasNoPresentLowerEntries(lower), Is.True);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(127)]
    [TestCase(255)]
    public void SelectsOnlyUnusedLowerPml4Slot(int freeSlot)
    {
        var lower = new ulong[256];
        Array.Fill(lower, 0x801003UL);
        lower[freeSlot] = 0;
        Assert.That(X64SharedKernelMappings.TryFindDiagnosticAddress(lower, out ulong address), Is.True);
        Assert.That(address, Is.EqualTo(((ulong)freeSlot << 39) + 0x400000));
        lower[freeSlot] = 0x801000; // metadata, not available
        Assert.That(X64SharedKernelMappings.TryFindDiagnosticAddress(lower, out address), Is.False);
        Assert.That(address, Is.Zero);
    }

    [TestCase(255)]
    [TestCase(257)]
    public void ProbeAddressRejectsMalformedLowerLength(int length)
    {
        Assert.That(X64SharedKernelMappings.TryFindDiagnosticAddress(new ulong[length], out ulong address), Is.False);
        Assert.That(address, Is.Zero);
    }

    [Test]
    public void DiagnosticTemplateRequiresCompleteMatchingBootTopology()
    {
        ulong[] entries = BootEntries();
        var sparse = X64KernelRootTemplate.Create(Root, Hhdm, 48, entries)!;
        Assert.That(sparse.MatchesCompleteBootRoot(Root, entries), Is.False);
        int count = 0;
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => FirstNew + (ulong)count++ * 4096), Is.True);
        entries[0] |= 4;
        var full = X64KernelRootTemplate.Create(Root, Hhdm, 48, entries)!;
        Assert.That(full.MatchesCompleteBootRoot(Root, entries), Is.True);
        Assert.That(full.MatchesCompleteBootRoot(Root + 4096, entries), Is.False);
        Assert.That(full.MatchesCompleteBootRoot(Root, entries.AsSpan(1)), Is.False);
        entries[0] |= 1UL << 5;
        Assert.That(full.MatchesCompleteBootRoot(Root, entries), Is.True);
        entries[1] ^= 2;
        Assert.That(full.MatchesCompleteBootRoot(Root, entries), Is.False);
    }

    [Test]
    public void FrozenTopologyAcceptsAccessedChangesOnly()
    {
        ulong[] entries = BootEntries();
        int count = 0;
        Assert.That(X64SharedKernelMappings.TryComplete(entries, Root, Hhdm, 48,
            _ => FirstNew + (ulong)count++ * 4096), Is.True);
        ulong[] current = entries.ToArray();
        current[100] |= 1UL << 5;
        Assert.That(X64SharedKernelMappings.Matches(entries, current), Is.True);
        current[100] ^= 4;
        Assert.That(X64SharedKernelMappings.Matches(entries, current), Is.False);
        current[100] = 0;
        Assert.That(X64SharedKernelMappings.Matches(entries, current), Is.False);
        Assert.That(X64SharedKernelMappings.Matches(BootEntries(), BootEntries()), Is.False);
    }
}
