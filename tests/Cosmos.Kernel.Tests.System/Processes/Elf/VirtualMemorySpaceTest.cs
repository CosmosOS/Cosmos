// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using Cosmos.Kernel.Core.Memory;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

// Host tests of the generic VM service and inactive-root contract.
// The supplied backend is deliberately a model; it executes no CPU instructions.
[TestFixture]
public class VirtualMemorySpaceTest
{
    private const ulong P = 4096;
    private const ulong Start = P;
    private const ulong End = 0x100000;
    private const UserPagePermissions RW = UserPagePermissions.Read | UserPagePermissions.Write;
    private const UserPagePermissions RX = UserPagePermissions.Read | UserPagePermissions.Execute;

    [Test]
    public void RegionsFindAlignedGapsWithoutAllocatingPages()
    {
        var regions = new VirtualRegionMap(Start, End);
        Assert.That(regions.TryReserve(0x4000, 2 * P, VirtualRegionKind.Guard), Is.True);
        Assert.That(regions.TryReserve(0x8000, P, VirtualRegionKind.Anonymous), Is.True);
        Assert.That(regions.TryReserveAnywhere(0x2000, 0x20000, 3 * P, 2 * P,
            VirtualRegionKind.Anonymous, out ulong address), Is.True);
        Assert.That(address, Is.EqualTo(0xa000UL));
        Assert.That(regions.Count, Is.EqualTo(3));
        Assert.That(regions.ReservedBytes, Is.EqualTo(6 * P));
        Assert.That(regions.TryFind(0x4fff, out VirtualRegion guard), Is.True);
        Assert.That(guard.Kind, Is.EqualTo(VirtualRegionKind.Guard));
        Assert.That(regions.TryFind(0x6000, out _), Is.False);
        Assert.That(regions.TryReserve(0x5000, P, VirtualRegionKind.Anonymous), Is.False);
        Assert.That(regions.TryRelease(0x4000, P), Is.False);
        Assert.That(regions.TryRelease(0x4000, 2 * P), Is.True);
        Assert.That(regions.TryReserveAnywhere(0x2000, 0x8000, 3 * P, 2 * P,
            VirtualRegionKind.Anonymous, out address), Is.True);
        Assert.That(address, Is.EqualTo(0x2000UL));
    }

    [TestCase(0UL, P)]
    [TestCase(0x2001UL, P)]
    [TestCase(0x2000UL, 0UL)]
    [TestCase(0x2000UL, P + 1)]
    [TestCase(End - P, P + P)]
    [TestCase(0x1000UL, ulong.MaxValue)]
    public void RangeRejectionDoesNotChangeReservations(ulong address, ulong size)
    {
        var regions = new VirtualRegionMap(Start, End);
        Assert.That(regions.TryReserve(address, size, VirtualRegionKind.Anonymous), Is.False);
        Assert.That(regions.Count, Is.Zero);
        Assert.That(regions.ReservedBytes, Is.Zero);
    }

    [TestCase(0UL)]
    [TestCase(2048UL)]
    [TestCase(12288UL)]
    [TestCase(ulong.MaxValue)]
    public void InvalidAlignmentsDoNotReserve(ulong alignment)
    {
        var regions = new VirtualRegionMap(Start, End);
        Assert.That(regions.TryReserveAnywhere(Start, End, P, alignment,
            VirtualRegionKind.Anonymous, out ulong address), Is.False);
        Assert.That(address, Is.Zero);
        Assert.That(regions.Count, Is.Zero);
    }

    [Test]
    public void RegionCapacityAndFullWindowFailWithoutMutation()
    {
        var regions = new VirtualRegionMap(Start, End, 1);
        Assert.That(regions.TryReserve(Start, P, VirtualRegionKind.Guard), Is.True);
        Assert.That(regions.TryReserveAnywhere(Start, End, P, P, VirtualRegionKind.Anonymous, out _), Is.False);
        Assert.That(regions.TryReserve(2 * P, P, VirtualRegionKind.Anonymous), Is.False);
        Assert.That(regions.TryRelease(Start, P), Is.True);
        Assert.That(regions.TryReserve(Start, End - Start, VirtualRegionKind.Anonymous), Is.True);
        Assert.That(regions.TryReserveAnywhere(Start, End, P, P, VirtualRegionKind.Guard, out _), Is.False);
    }

    [Test]
    public void SparseReservationCommitDecommitAndRecommit()
    {
        var allocator = new Allocator();
        var root = new Root(allocator);
        using var space = VirtualMemorySpace.Create(Start, End, P, 2 * P, allocator, () => root)!;
        Assert.That(space.TryReserveAnywhere(0x2000, End, 32 * P, 4 * P,
            VirtualRegionKind.Anonymous, out ulong address), Is.True);
        Assert.That(address, Is.EqualTo(0x4000UL));
        Assert.That(space.ReservedBytes, Is.EqualTo(32 * P));
        Assert.That(space.ResidentBytes, Is.Zero);
        Assert.That(allocator._frames, Is.Empty);
        Assert.That(space.TryQuery(address + 10, out VirtualPageInfo info), Is.True);
        Assert.That(info.IsCommitted, Is.False);
        Assert.That(space.TryCommit(address + P, 2 * P), Is.True);
        Assert.That(space.TryCommit(address, P), Is.False);
        Assert.That(space.TryReleaseReservation(address, 32 * P), Is.False);
        Assert.That(space.ResidentBytes, Is.EqualTo(2 * P));
        Assert.That(space.TryWrite(address + P, [42]), Is.True);
        Assert.That(space.TryProtect(address + P, P, RX), Is.True);
        Assert.That(space.TryQuery(address + P, out info), Is.True);
        Assert.That(info.IsFinalized, Is.True);
        Assert.That(info.Permissions, Is.EqualTo(RX));
        Assert.That(space.TryProtect(address + P, P, RW), Is.True);
        Assert.That(space.TryWrite(address + P, [9]), Is.False);
        Assert.That(space.TryDecommit(address + P, 2 * P), Is.True);
        Assert.That(root._pages, Is.Empty);
        Assert.That(allocator._frames.All(f => f._disposed), Is.True);
        Assert.That(space.ResidentBytes, Is.Zero);
        Assert.That(space.ReservedBytes, Is.EqualTo(32 * P));
        Assert.That(space.PeakResidentBytes, Is.EqualTo(2 * P));
        Assert.That(space.TryCommit(address + P, P), Is.True);
        Assert.That(allocator._frames[^1]._data, Is.All.EqualTo((byte)0));
        Assert.That(space.TryDecommit(address + P, P), Is.True);
        Assert.That(space.TryReleaseReservation(address, 32 * P), Is.True);
        Assert.That(space.TryQuery(address, out _), Is.False);
    }

    [Test]
    public void GuardCannotCommitAndDoesNotConsumeResidentQuota()
    {
        var allocator = new Allocator();
        var root = new Root(allocator);
        using var space = VirtualMemorySpace.Create(Start, End, P, P, allocator, () => root)!;
        Assert.That(space.TryReserve(0x4000, 2 * P, VirtualRegionKind.Guard), Is.True);
        Assert.That(space.TryCommit(0x4000, P), Is.False);
        Assert.That(space.TryMap(0x5000, P), Is.False);
        Assert.That(space.TryMap(0x6000, P), Is.True);
        Assert.That(space.ReservedBytes, Is.EqualTo(3 * P));
        Assert.That(space.ResidentBytes, Is.EqualTo(P));
        Assert.That(space.TryQuery(0x5000, out VirtualPageInfo info), Is.True);
        Assert.That(info.Region.Kind, Is.EqualTo(VirtualRegionKind.Guard));
        Assert.That(info.IsCommitted, Is.False);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void PartialUnmapFailureRetainsAllFramesUntilDestroy(int failure)
    {
        var allocator = new Allocator();
        var root = new Root(allocator) { _failUnmapAt = failure };
        using var space = VirtualMemorySpace.Create(Start, End, P, 2 * P, allocator, () => root)!;
        Assert.That(space.TryMap(0x4000, 2 * P), Is.True);
        Assert.That(space.TryDecommit(0x4000, 2 * P), Is.False);
        Assert.That(space.IsPreparing, Is.False);
        Assert.That(space.TryQuery(0x4000, out _), Is.False);
        Assert.That(space.TryMap(0x8000, P), Is.False);
        Assert.That(allocator._frames.All(f => !f._disposed), Is.True);
        space.Dispose();
        Assert.That(root._pages, Is.Empty);
        Assert.That(allocator._frames.All(f => f._disposed), Is.True);
    }

    [Test]
    public void UncommittedReservationsAreNotResidentAndSealedSpaceCannotChange()
    {
        var allocator = new Allocator();
        var root = new Root(allocator);
        using var space = VirtualMemorySpace.Create(Start, End, P, P, allocator, () => root)!;
        Assert.That(space.TryReserve(0x4000, 64 * P, VirtualRegionKind.Anonymous), Is.True);
        Assert.That(space.TryCommit(0x4000, P), Is.True);
        Assert.That(space.TrySeal(), Is.False);
        Assert.That(space.TryProtect(0x4000, P, RX), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        Assert.That(space.TryDecommit(0x4000, P), Is.False);
        Assert.That(space.TryWrite(0x4000, [1]), Is.False);
        Assert.That(space.TryQuery(0x5000, out VirtualPageInfo info), Is.True);
        Assert.That(info.IsCommitted, Is.False);
    }

    [Test]
    public void AccountQuotaOwnershipAndLeasesSurviveRetirement()
    {
        var allocator = new Allocator();
        using var first = new ProcessPageAccount(allocator, 2);
        using var second = new ProcessPageAccount(allocator, 1);
        var a = first.Allocate()!;
        var b = first.Allocate()!;
        Assert.That(first.PeakPages, Is.EqualTo(2UL));
        Assert.That(first.TrySetLimit(1), Is.False);
        Assert.That(first.Allocate(), Is.Null);
        Assert.That(second.Release(a), Is.False);
        Assert.That(second.Borrow(a), Is.Null);
        using var lease = first.Borrow(a)!;
        Assert.That(lease, Is.Not.Null);
        Assert.That(first.Release(a), Is.False);
        Assert.That(first.Release(b), Is.True);
        Assert.That(first.Release(b), Is.False);
        Assert.That(first.TrySetLimit(1), Is.True);
        first.Dispose();
        Assert.That(first.IsClosed, Is.True);
        Assert.That(first.Pages, Is.EqualTo(1UL));
        Assert.That(first.Allocate(), Is.Null);
        Assert.That(first.Borrow(a), Is.Null);
        Assert.That(allocator._frames[0]._disposed, Is.False);
        lease.Dispose();
        lease.Dispose();
        Assert.That(first.Pages, Is.Zero);
        Assert.That(allocator._frames.All(f => f._disposed), Is.True);
    }

    [Test]
    public void AllocationFailureDoesNotChargeAccount()
    {
        var allocator = new Allocator { _fail = true };
        using var account = new ProcessPageAccount(allocator, 1);
        Assert.That(account.Allocate(), Is.Null);
        Assert.That(account.Pages, Is.Zero);
        allocator._fail = false;
        Assert.That(account.Allocate(), Is.Not.Null);
        Assert.That(account.Pages, Is.EqualTo(1UL));
        account.Dispose();
        Assert.That(account.Pages, Is.Zero);
    }

    [Test]
    public void PersistentRootCanBeReadmittedAfterHardwareAccessedBits()
    {
        const ulong bootRoot = 0x800000;
        const ulong hhdm = 0xffff800000000000;
        const ulong address = 0x400000;
        const ulong mask = 0x000FFFFFFFFFF000UL;
        const ulong accessed = 1UL << 5;
        var allocator = new Allocator();
        var upper = new ulong[256];
        for (int i = 0; i < upper.Length; i++)
        {
            upper[i] = (0x1000000UL + (ulong)i * P) | 3UL;
        }
        var template = X64KernelRootTemplate.Create(bootRoot, hhdm, 48, upper)!;
        X64InactiveProcessPageTable root = X64InactiveProcessPageTable.Create(allocator, 8, template)!;
        using var space = VirtualMemorySpace.Create(address, address + 2 * P, P, P, allocator, () => root)!;
        Assert.That(space.TryMap(address, P), Is.True);
        Assert.That(space.TryProtect(address, P, RX), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        Assert.That(space.Lifetime.TryConfigureCpuTracking(1), Is.True);
        Assert.That(space.Lifetime.TryEnter(0, out ulong first), Is.True);
        Assert.That(root.TryGetDiagnosticRoot(template, bootRoot, upper, out ulong physical), Is.True);
        var lower = new ulong[256];
        lower[1] = 0x900003;
        Assert.That(root.TryBorrowDiagnosticLower(lower, address, supervisorOnly: true), Is.True);

        // Model exactly the hardware mutation on the three owned non-leaf
        // entries and the RX leaf during the first real CPU page walk.
        ulong current = physical;
        for (int shift = 39; shift >= 12; shift -= 9)
        {
            int offset = (int)((address >> shift) & 511) * sizeof(ulong);
            Span<byte> entry = allocator.Find(current)._data.AsSpan(offset, sizeof(ulong));
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(entry);
            BinaryPrimitives.WriteUInt64LittleEndian(entry, value | accessed);
            current = value & mask;
        }
        root.DetachDiagnosticLower();
        Assert.That(space.Lifetime.TryConfirmExit(0, first), Is.True);

        Assert.That(space.Lifetime.TryEnter(0, out ulong second), Is.True);
        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(root.TryGetDiagnosticRoot(template, bootRoot, upper, out ulong resumed), Is.True);
        Assert.That(resumed, Is.EqualTo(physical));
        Assert.That(root.TryBorrowDiagnosticLower(lower, address, supervisorOnly: true), Is.True);
        root.DetachDiagnosticLower();
        Assert.That(space.Lifetime.TryConfirmExit(0, second), Is.True);
        Assert.That(root.TryGetLeafEntry(address, out ulong leaf), Is.True);
        Assert.That(leaf & accessed, Is.EqualTo(accessed));

        // Accessed is not a blanket permission to ignore other branch bits.
        Span<byte> branch = allocator.Find(physical)._data.AsSpan(0, sizeof(ulong));
        ulong original = BinaryPrimitives.ReadUInt64LittleEndian(branch);
        foreach (ulong changed in new ulong[] { 1, 2, 4, 1UL << 6, 1UL << 7, 1UL << 63 })
        {
            BinaryPrimitives.WriteUInt64LittleEndian(branch, original ^ changed);
            Assert.That(root.TryGetLeafEntry(address, out _), Is.False);
        }
        BinaryPrimitives.WriteUInt64LittleEndian(branch, original);
        Assert.That(root.TryGetLeafEntry(address, out _), Is.True);

        ulong generation = space.Lifetime.RequestRetirement();
        Assert.That(space.Lifetime.TryGetInvalidationRequest(0, generation, out var request), Is.True);
        Assert.That(request.TryCompleteAfterFlush(0), Is.True);
        Assert.That(space.Lifetime.TryDrainInvalidation(0, generation), Is.True);
        Assert.That(space.TryRetire(), Is.True);
        Assert.That(allocator._frames.All(frame => frame._disposed), Is.True);
    }

    [Test]
    public void RetirementRetainsRealDataAndPageTableFramesUntilCpuAcknowledgement()
    {
        var allocator = new Allocator();
        X64InactiveProcessPageTable root = X64InactiveProcessPageTable.Create(allocator, 8)!;
        using var space = VirtualMemorySpace.Create(Start, End, P, 2 * P, allocator, () => root)!;
        Assert.That(space.TryMap(0x4000, P), Is.True);
        Assert.That(space.TryProtect(0x4000, P, RX), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        Assert.That(space.Lifetime.TryConfigureCpuTracking(8), Is.True);
        Assert.That(space.Lifetime.TryEnter(7, out ulong ticket), Is.True);
        Assert.That(space.TryRetire(), Is.False);
        Assert.That(space.IsSealed, Is.False);
        Assert.That(root.TryGetLeafEntry(0x4000, out _), Is.True);
        Assert.That(allocator._frames.All(f => !f._disposed), Is.True);
        Assert.Throws<InvalidOperationException>(() => space.Dispose());
        Assert.That(space.Lifetime.TryConfirmExit(7, ticket), Is.True);
        Assert.That(space.TryRetire(), Is.False);
        Assert.That(allocator._frames.All(f => !f._disposed), Is.True);
        ulong generation = space.Lifetime.RequestRetirement();
        Assert.That(space.Lifetime.TryGetInvalidationRequest(7, generation, out var request), Is.True);
        Assert.That(request.TryCompleteAfterFlush(7), Is.True);
        Assert.That(space.TryRetire(), Is.False);
        Assert.That(allocator._frames.All(f => !f._disposed), Is.True);
        Assert.That(space.Lifetime.TryDrainInvalidation(7, generation), Is.True);
        Assert.That(space.TryRetire(), Is.True);
        Assert.That(root.TryGetLeafEntry(0x4000, out _), Is.False);
        Assert.That(allocator._frames.All(f => f._disposed), Is.True);
        Assert.That(space.ResidentBytes, Is.Zero);
        Assert.That(space.TryRetire(), Is.True);
    }

    [Test]
    public void FailedTableDestructionKeepsDataFramesForRetry()
    {
        var allocator = new Allocator();
        var root = new Root(allocator) { _failDestroy = true };
        using var space = VirtualMemorySpace.Create(Start, End, P, P, allocator, () => root)!;
        Assert.That(space.TryMap(0x4000, P), Is.True);
        Assert.That(space.TryProtect(0x4000, P, RX), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        Assert.Throws<InvalidOperationException>(() => space.TryRetire());
        Assert.That(space.IsSealed, Is.False);
        Assert.That(space.Lifetime.IsReclaimed, Is.False);
        Assert.That(allocator._frames.All(f => !f._disposed), Is.True);
        root._failDestroy = false;
        Assert.That(space.TryRetire(), Is.True);
        Assert.That(allocator._frames.All(f => f._disposed), Is.True);
    }

    [Test]
    public void InactiveUserCopyCrossesNonContiguousPhysicalFrames()
    {
        var allocator = new Allocator();
        var root = new Root(allocator);
        using var space = VirtualMemorySpace.Create(Start, End, P, 3 * P, allocator, () => root)!;
        Assert.That(space.TryMap(0x4000, P), Is.True);
        Assert.That(space.TryMap(0x8000, P), Is.True);
        Assert.That(space.TryMap(0x5000, P), Is.True);
        Assert.That(space.TryProtect(0x4000, 2 * P, RW), Is.True);
        Assert.That(space.TryProtect(0x8000, P, RX), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        Assert.That(space.TryCopyToInactiveUser(0x4ffe, [1, 2, 3, 4]), Is.True);
        byte[] output = new byte[4];
        Assert.That(space.TryCopyFromInactiveUser(0x4ffe, output), Is.True);
        Assert.That(output, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
        Assert.That(allocator._frames[0]._data[^2..], Is.EqualTo(new byte[] { 1, 2 }));
        Assert.That(allocator._frames[2]._data[..2], Is.EqualTo(new byte[] { 3, 4 }));
        Assert.That(allocator._frames[1]._data, Is.All.EqualTo((byte)0));
    }

    [TestCase(0x5000UL, false)]
    [TestCase(0x5000UL, true)]
    [TestCase(0x6000UL, false)]
    [TestCase(0UL, false)]
    [TestCase(ulong.MaxValue, false)]
    [TestCase(End - 1, false)]
    public void InvalidUserCopyLeavesDestinationAndFramesUnchanged(ulong address, bool guard)
    {
        var allocator = new Allocator();
        var root = new Root(allocator);
        using var space = VirtualMemorySpace.Create(Start, End, P, P, allocator, () => root)!;
        Assert.That(space.TryMap(0x4000, P), Is.True);
        if (guard)
        {
            Assert.That(space.TryReserve(0x5000, P, VirtualRegionKind.Guard), Is.True);
        }
        Assert.That(space.TryProtect(0x4000, P, RW), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        byte[] output = [9, 9, 9, 9];
        ulong start = address == 0x5000 ? address - 2 : address;
        Assert.That(space.TryCopyFromInactiveUser(start, output), Is.False);
        Assert.That(output, Is.All.EqualTo((byte)9));
        Assert.That(space.TryCopyToInactiveUser(start, output), Is.False);
        Assert.That(allocator._frames[0]._data, Is.All.EqualTo((byte)0));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReadableNonWritablePagesRejectWholeCrossPageWrite(bool executable)
    {
        var allocator = new Allocator();
        var root = new Root(allocator);
        using var space = VirtualMemorySpace.Create(Start, End, P, 2 * P, allocator, () => root)!;
        Assert.That(space.TryMap(0x4000, 2 * P), Is.True);
        Assert.That(space.TryWrite(0x4ffe, [1, 2, 3, 4]), Is.True);
        Assert.That(space.TryProtect(0x4000, P, RW), Is.True);
        Assert.That(space.TryProtect(0x5000, P, executable ? RX : UserPagePermissions.Read), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        Assert.That(space.TryCopyToInactiveUser(0x4ffe, [9, 9, 9, 9]), Is.False);
        byte[] output = new byte[4];
        Assert.That(space.TryCopyFromInactiveUser(0x4ffe, output), Is.True);
        Assert.That(output, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    }

    [Test]
    public void UserCopyRequiresSealedInactiveRootAndHonoursSizeBound()
    {
        var allocator = new Allocator();
        var root = new Root(allocator);
        using var space = VirtualMemorySpace.Create(Start, End, P, 17 * P, allocator, () => root)!;
        Assert.That(space.TryMap(0x4000, 17 * P), Is.True);
        Assert.That(space.TryCopyToInactiveUser(0x4000, [1]), Is.False);
        Assert.That(space.TryProtect(0x4000, 17 * P, RW), Is.True);
        Assert.That(space.TrySeal(), Is.True);
        byte[] max = new byte[VirtualMemorySpace.MaximumUserCopyBytes];
        Array.Fill(max, (byte)7);
        Assert.That(space.TryCopyToInactiveUser(0x4000, max), Is.True);
        Assert.That(space.TryCopyFromInactiveUser(0x4000, max), Is.True);
        byte[] tooBig = new byte[max.Length + 1];
        Assert.That(space.TryCopyFromInactiveUser(0x4000, tooBig), Is.False);
        Assert.That(tooBig, Is.All.EqualTo((byte)0));
        Assert.That(space.TryCopyToInactiveUser(0x4000, tooBig), Is.False);
        Assert.That(space.TryCopyToInactiveUser(ulong.MaxValue, []), Is.True);
        Assert.That(space.Lifetime.TryConfigureCpuTracking(2), Is.True);
        Assert.That(space.Lifetime.TryEnter(1, out ulong ticket), Is.True);
        Assert.That(space.TryCopyFromInactiveUser(0x4000, max), Is.False);
        Assert.That(space.TryCopyToInactiveUser(0x4000, max), Is.False);
        Assert.That(space.Lifetime.TryConfirmExit(1, ticket), Is.True);
        Assert.That(space.TryCopyFromInactiveUser(0x4000, max), Is.True);
        Assert.That(space.TryRetire(), Is.False);
        Assert.That(space.TryCopyFromInactiveUser(0x4000, max), Is.False);
        ulong generation = space.Lifetime.RequestRetirement();
        Assert.That(space.Lifetime.TryAcknowledgeInvalidation(1, generation), Is.True);
        Assert.That(space.TryRetire(), Is.True);
        Assert.That(space.TryCopyFromInactiveUser(0x4000, max), Is.False);
    }

    [Test]
    public void InactiveAccessBlocksCpuAdmissionAndRetirementUntilReleased()
    {
        var lifetime = new AddressSpaceLifetime();
        Assert.That(lifetime.TryBeginInactiveAccess(), Is.False);
        Assert.That(lifetime.TrySeal(), Is.True);
        Assert.That(lifetime.TryConfigureCpuTracking(2), Is.True);
        Assert.That(lifetime.TryBeginInactiveAccess(), Is.True);
        Assert.That(lifetime.TryBeginInactiveAccess(), Is.False);
        Assert.That(lifetime.TryEnter(1, out _), Is.False);
        lifetime.RequestRetirement();
        Assert.That(lifetime.TryClaimReclamation(), Is.False);
        lifetime.EndInactiveAccess();
        Assert.That(lifetime.TryBeginInactiveAccess(), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
    }

    private sealed class Frame(ulong physical) : ProcessFrame
    {
        internal readonly byte[] _data = Enumerable.Repeat((byte)0xab, (int)P).ToArray();
        internal bool _disposed;
        internal override ulong PhysicalAddress => physical;
        internal override Span<byte> Bytes => _data;
        public override void Dispose()
        {
            Assert.That(_disposed, Is.False);
            _data.AsSpan().Clear();
            _disposed = true;
        }
    }

    private sealed class Allocator : IProcessFrameAllocator
    {
        internal readonly List<Frame> _frames = new();
        internal bool _fail;
        public ProcessFrame? Allocate()
        {
            if (_fail)
            {
                return null;
            }
            var frame = new Frame((ulong)(_frames.Count + 1) * P);
            _frames.Add(frame);
            return frame;
        }
        internal Frame Find(ulong physical) => _frames.Single(f => f.PhysicalAddress == physical);
    }

    private sealed class Root(Allocator allocator) : IUnpublishedProcessPageTable
    {
        internal readonly Dictionary<ulong, ulong> _pages = new();
        internal int _failUnmapAt;
        internal bool _failDestroy;
        private int _unmaps;
        public bool TryMapPage(ulong address, ulong physical, UserPagePermissions permissions)
        {
            Assert.That(permissions, Is.EqualTo(RW));
            Assert.That(allocator.Find(physical)._data, Is.All.EqualTo((byte)0));
            _pages.Add(address, physical);
            return true;
        }
        public bool TryProtectPage(ulong address, UserPagePermissions permissions) => _pages.ContainsKey(address);
        public bool TryUnmapPage(ulong address)
        {
            Assert.That(allocator.Find(_pages[address])._disposed, Is.False);
            _pages.Remove(address);
            return ++_unmaps != _failUnmapAt;
        }
        public void Destroy()
        {
            if (_failDestroy)
            {
                throw new InvalidOperationException("Injected destroy failure.");
            }
            foreach (ulong physical in _pages.Values)
            {
                Assert.That(allocator.Find(physical)._disposed, Is.False);
            }
            _pages.Clear();
        }
    }
}
