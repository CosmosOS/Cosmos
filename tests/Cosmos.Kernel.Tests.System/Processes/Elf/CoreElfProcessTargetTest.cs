// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using Cosmos.Kernel.Core.Processes;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.HAL.Processes;
using Cosmos.Kernel.System.Processes.Elf;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class CoreElfProcessTargetTest
{
    private const ulong ImageBase = 0x400000;
    private const ulong StackTop = 0x70000000;
    private const int StackBytes = 8192;
    private static readonly byte[] s_randomBytes = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    private static ElfLoadPolicy Policy(ElfMachine machine = ElfMachine.X64) =>
        new(machine, 0x1000, 0x80000000, 4096, 0x100000);

    private static byte[] Executable(ElfMachine machine = ElfMachine.X64)
    {
        byte[] image = new byte[0x200];
        image[0] = 0x7f; image[1] = (byte)'E'; image[2] = (byte)'L'; image[3] = (byte)'F';
        image[4] = 2; image[5] = 1; image[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(18), (ushort)machine);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(24), ImageBase + 0x100);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(52), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(54), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(64), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(68), 5);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(80), ImageBase);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(96), (ulong)image.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(104), 0x800);
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(112), 4096);
        image[0x100] = 0x90;
        return image;
    }

    [TestCase((ushort)62)]
    [TestCase((ushort)183)]
    public void CompleteImageOwnsFramesUntilProcessDisposal(ushort machine)
    {
        var architecture = (ElfMachine)machine;
        var frames = new Frames();
        var root = new Root(frames);
        using var target = new CoreElfProcessTarget(Policy(architecture), 0x3000, policy => PreparedUserProcess.Create(policy, () => root, frames));
        byte[] image = Executable(architecture);
        Assert.That(Elf64ProcessLoader.LoadSnapshot(image, Policy(architecture), StackTop, StackBytes,
            ["program", "argument"], ["LANG=C"], s_randomBytes, target, out var metadata),
            Is.EqualTo(ElfLoadStatus.Success));
        Assert.That(metadata.HasValue, Is.True);
        var layout = metadata!.Value;
        using PreparedUserProcess process = target.TakePreparedProcess()!;
        Assert.That(process, Is.Not.Null);
        Assert.That(process.IsSealed, Is.True);
        Assert.That(process.ResidentBytes, Is.EqualTo(0x3000UL));
        Assert.That(process.ReservedBytes, Is.EqualTo(0x4000UL));
        Assert.That(process.GuardAddress, Is.EqualTo(layout.GuardStart));
        Assert.That(root._pages.ContainsKey(layout.GuardStart), Is.False);
        Assert.That(process.Context!.Value.EntryPoint, Is.EqualTo(layout.EntryPoint));
        Assert.That(process.Context!.Value.StackPointer, Is.EqualTo(layout.StackPointer));
        Assert.That(process.Context!.Value.Architecture, Is.EqualTo(
            machine == 62 ? ProcessMachine.X64 : ProcessMachine.Arm64));
        Assert.That(root._pages[ImageBase].Permissions, Is.EqualTo(UserPagePermissions.Read | UserPagePermissions.Execute));
        Assert.That(root._pages[layout.StackStart].Permissions, Is.EqualTo(UserPagePermissions.Read | UserPagePermissions.Write));
        byte[] data = frames.ByPhysical(root._pages[ImageBase].Physical)._data;
        Assert.That(data[..image.Length], Is.EqualTo(image));
        Assert.That(data[image.Length..], Is.All.EqualTo((byte)0));
        ulong stackPage = layout.StackPointer & ~4095UL;
        byte[] stack = frames.ByPhysical(root._pages[stackPage].Physical)._data;
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(stack.AsSpan((int)(layout.StackPointer - stackPage), 8)),
            Is.EqualTo(2UL));
        Assert.That(process.TryWrite(ImageBase, [1]), Is.False);
        Assert.That(process.TryMap(0x900000, 4096), Is.False);
        Assert.That(target.TakePreparedProcess(), Is.Null);
        target.Dispose();
        Assert.That(frames._items.All(f => !f._disposed), Is.True);
        process.Dispose();
        Assert.That(root._destroyCount, Is.EqualTo(1));
        Assert.That(root._pages, Is.Empty);
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
        Assert.That(process.ResidentBytes, Is.Zero);
    }

    [TestCase(1, 0, 0)]
    [TestCase(2, 0, 0)]
    [TestCase(3, 0, 0)]
    [TestCase(0, 1, 0)]
    [TestCase(0, 2, 0)]
    [TestCase(0, 3, 0)]
    [TestCase(0, 0, 1)]
    [TestCase(0, 0, 2)]
    [TestCase(0, 0, 3)]
    public void FailureReleasesEveryAcquiredFrame(int allocate, int map, int protect)
    {
        var frames = new Frames { _failAt = allocate };
        var root = new Root(frames) { _mapFailAt = map, _protectFailAt = protect };
        using var target = new CoreElfProcessTarget(Policy(), 0x3000, policy => PreparedUserProcess.Create(policy, () => root, frames));
        Assert.That(Elf64ProcessLoader.LoadSnapshot(Executable(), Policy(), StackTop, StackBytes,
            [], [], s_randomBytes, target, out var metadata), Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(metadata, Is.Null);
        Assert.That(target.TakePreparedProcess(), Is.Null);
        Assert.That(root._destroyCount, Is.EqualTo(1));
        Assert.That(root._pages, Is.Empty);
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
        Assert.That(target.Begin(), Is.False);
    }

    [Test]
    public void QuotaIncludesStackNotJustExecutable()
    {
        var frames = new Frames();
        var root = new Root(frames);
        using var target = new CoreElfProcessTarget(Policy(), 8192, policy => PreparedUserProcess.Create(policy, () => root, frames));
        Assert.That(Elf64ProcessLoader.LoadSnapshot(Executable(), Policy(), StackTop, StackBytes,
            [], [], s_randomBytes, target, out _), Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(frames._items.Count, Is.EqualTo(1));
        Assert.That(frames._items[0]._disposed, Is.True);
        Assert.That(root._destroyCount, Is.EqualTo(1));
    }

    [Test]
    public void MissingPrivateRootDoesNotAllocate()
    {
        var frames = new Frames();
        using var target = new CoreElfProcessTarget(Policy(), 0x3000, policy => PreparedUserProcess.Create(policy, () => null, frames));
        Assert.That(Elf64ProcessLoader.LoadSnapshot(Executable(), Policy(), StackTop, StackBytes,
            [], [], s_randomBytes, target, out _), Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(frames._items, Is.Empty);
    }

    [Test]
    public void HalRejectsUnknownArchitectureBeforeAcquiringRoot()
    {
        var frames = new Frames();
        bool acquired = false;
        var policy = new ProcessPreparationPolicy((ProcessMachine)99, 4096, 0x10000, 4096, 4096);
        using var process = PreparedUserProcess.Create(policy, () =>
        {
            acquired = true;
            return new Root(frames);
        }, frames);
        Assert.That(process, Is.Null);
        Assert.That(acquired, Is.False);
        Assert.That(frames._items, Is.Empty);
    }

    [Test]
    public void HalRejectsUnknownAndWritableExecutablePermissions()
    {
        var frames = new Frames();
        var root = new Root(frames);
        var policy = new ProcessPreparationPolicy(ProcessMachine.X64, 4096, 0x10000, 4096, 4096);
        using var process = PreparedUserProcess.Create(policy, () => root, frames)!;
        Assert.That(process.TryMap(0x2000, 4096), Is.True);
        Assert.That(process.TryProtect(0x2000, 4096, (ProcessMemoryPermissions)8), Is.False);
        Assert.That(process.TryProtect(0x2000, 4096, ProcessMemoryPermissions.Read |
            ProcessMemoryPermissions.Write | ProcessMemoryPermissions.Execute), Is.False);
        Assert.That(root._pages[0x2000].Permissions, Is.EqualTo(UserPagePermissions.Read | UserPagePermissions.Write));
        Assert.That(process.TryProtect(0x2000, 4096, ProcessMemoryPermissions.Read | ProcessMemoryPermissions.Execute), Is.True);
        Assert.That(root._pages[0x2000].Permissions, Is.EqualTo(UserPagePermissions.Read | UserPagePermissions.Execute));
    }

    [Test]
    public void CrossPagePopulationAndProtectionAreCheckedBeforeMutation()
    {
        var frames = new Frames();
        var root = new Root(frames);
        using var owner = UnpublishedUserProcess.Create(UserProcessArchitecture.X64, 4096, 0x10000,
            4096, 0x3000, frames, () => root)!;
        Assert.That(owner.TryMap(0x2000, 8192), Is.True);
        Assert.That(owner.TryReserveGuard(0x4000, 4096), Is.True);
        Assert.That(owner.TryMap(0x4000, 4096), Is.False);
        Assert.That(owner.TryMap(0x2000, 4096), Is.False);
        Assert.That(owner.TryMap(0x5001, 4096), Is.False);
        Assert.That(owner.TryMap(ulong.MaxValue - 4095, 4096), Is.False);
        Assert.That(owner.TryWrite(0x2ffe, [1, 2, 3, 4]), Is.True);
        Assert.That(frames._items[0]._data[^2..], Is.EqualTo(new byte[] { 1, 2 }));
        Assert.That(frames._items[1]._data[..2], Is.EqualTo(new byte[] { 3, 4 }));
        Assert.That(owner.TryZero(0x2fff, 2), Is.True);
        Assert.That(frames._items[0]._data[^2..], Is.EqualTo(new byte[] { 1, 0 }));
        Assert.That(frames._items[1]._data[..2], Is.EqualTo(new byte[] { 0, 4 }));
        Assert.That(owner.TryProtect(0x2000, 4096, UserPagePermissions.Read | UserPagePermissions.Write |
            UserPagePermissions.Execute), Is.False);
        Assert.That(owner.TryProtect(0x3000, 4096, UserPagePermissions.Read), Is.True);
        Assert.That(owner.TryWrite(0x2ffe, [9, 9, 9, 9]), Is.False);
        Assert.That(frames._items[0]._data[^2..], Is.EqualTo(new byte[] { 1, 0 }));
        Assert.That(owner.TrySeal(0x2000), Is.False);
    }

    [Test]
    public void DestroyFailureRetainsFramesForRetry()
    {
        var frames = new Frames();
        var root = new Root(frames) { _throwDestroy = true };
        var owner = UnpublishedUserProcess.Create(UserProcessArchitecture.X64, 4096, 0x10000,
            4096, 4096, frames, () => root)!;
        Assert.That(owner.TryMap(0x2000, 4096), Is.True);
        Assert.Throws<InvalidOperationException>(() => owner.Dispose());
        Assert.That(frames._items[0]._disposed, Is.False);
        Assert.That(owner.TryWrite(0x2000, [1]), Is.False);
        root._throwDestroy = false;
        owner.Dispose();
        Assert.That(frames._items[0]._disposed, Is.True);
    }

    [TestCase(0UL, 0x10000UL, 4096UL)]
    [TestCase(4096UL, 0x10001UL, 4096UL)]
    [TestCase(4096UL, 0x10000UL, 8192UL)]
    [TestCase(4096UL, 0x0000800000001000UL, 4096UL)]
    public void InvalidPolicyNeverCreatesRoot(ulong start, ulong end, ulong pageSize)
    {
        Assert.That(UnpublishedUserProcess.Create(UserProcessArchitecture.X64, start, end, pageSize,
            4096, new Frames(), () => throw new InvalidOperationException()), Is.Null);
    }

    private const ulong PtePhysicalMask = 0x000FFFFFFFFFF000UL;
    private const ulong PteNx = 1UL << 63;

    // Decode actual allocated table bytes independently of the backend's query.
    private static ulong HardwareLeaf(Frames frames, Frame root, ulong address)
    {
        Frame table = root;
        for (int shift = 39; shift >= 21; shift -= 9)
        {
            int index = (int)((address >> shift) & 511);
            ulong entry = BinaryPrimitives.ReadUInt64LittleEndian(table._data.AsSpan(index * 8, 8));
            if (entry == 0)
            {
                return 0;
            }
            Assert.That(entry & ~PtePhysicalMask, Is.EqualTo(7UL), "User parent PTE flags");
            table = frames.ByPhysical(entry & PtePhysicalMask);
        }
        return BinaryPrimitives.ReadUInt64LittleEndian(table._data.AsSpan((int)((address >> 12) & 511) * 8, 8));
    }

    [Test]
    public void X64TableEncodesProtectsAndUnmapsRealEntries()
    {
        var frames = new Frames();
        var root = X64InactiveProcessPageTable.Create(frames, 4)!;
        try
        {
            const ulong address = 0x400000, physical = 0x12345000;
            Assert.That(root.TryMapPage(address, physical, UserPagePermissions.Read | UserPagePermissions.Write), Is.True);
            Assert.That(root.TablePages, Is.EqualTo(4UL));
            Assert.That(HardwareLeaf(frames, frames._items[0], address), Is.EqualTo(physical | PteNx | 7));
            Assert.That(root.TryMapPage(address, physical, UserPagePermissions.Read), Is.False);
            Assert.That(root.TryProtectPage(address, UserPagePermissions.Read), Is.True);
            Assert.That(HardwareLeaf(frames, frames._items[0], address), Is.EqualTo(physical | PteNx | 5));
            Assert.That(root.TryProtectPage(address, UserPagePermissions.Read | UserPagePermissions.Execute), Is.True);
            Assert.That(root.TryGetLeafEntry(address, out ulong entry), Is.True);
            Assert.That(entry, Is.EqualTo(physical | 5));
            Assert.That(HardwareLeaf(frames, frames._items[0], address), Is.EqualTo(physical | 5));
            Assert.That(root.TryProtectPage(address, UserPagePermissions.Read | UserPagePermissions.Write |
                UserPagePermissions.Execute), Is.False);
            Assert.That(root.TryUnmapPage(address), Is.True);
            Assert.That(HardwareLeaf(frames, frames._items[0], address), Is.Zero);
            Assert.That(root.TryUnmapPage(address), Is.False);
            Assert.That(root.TryMapPage(address, physical, UserPagePermissions.Read), Is.True);
            Assert.That(root.TablePages, Is.EqualTo(4UL));
            Assert.That(frames._items[0]._data[2048..], Is.All.EqualTo((byte)0));
        }
        finally
        {
            root.Destroy();
            root.Destroy();
        }
        Assert.That(root.TablePages, Is.Zero);
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
        Assert.That(root.TryMapPage(0x400000, 0x100000, UserPagePermissions.Read), Is.False);
    }

    [TestCase(0UL, 0x100000UL)]
    [TestCase(0x400001UL, 0x100000UL)]
    [TestCase(0x0000800000000000UL, 0x100000UL)]
    [TestCase(0xffff800000000000UL, 0x100000UL)]
    [TestCase(0x400000UL, 0UL)]
    [TestCase(0x400000UL, 0x100001UL)]
    [TestCase(0x400000UL, 0x0010000000000000UL)]
    public void X64InvalidAddressDoesNotAllocateBranches(ulong address, ulong physical)
    {
        var frames = new Frames();
        var root = X64InactiveProcessPageTable.Create(frames, 8)!;
        try
        {
            Assert.That(root.TryMapPage(address, physical, UserPagePermissions.Read), Is.False);
            Assert.That(root.TablePages, Is.EqualTo(1UL));
            Assert.That(frames._items[0]._data, Is.All.EqualTo((byte)0));
        }
        finally
        {
            root.Destroy();
        }
    }

    [Test]
    public void X64CompleteElfUsesHardwarePageTableFrames()
    {
        var frames = new Frames();
        byte[] image = Executable();
        Assert.That(Elf64ProcessLoader.PrepareSnapshot(image, Policy(), 0x3000, StackTop, StackBytes,
            ["program", "argument"], [], s_randomBytes,
            policy => PreparedUserProcess.CreateX64Inactive(policy, 6, frames),
            out var prepared, out var metadata), Is.EqualTo(ElfLoadStatus.Success));
        using var process = prepared!;
        Assert.That(process.IsSealed, Is.True);
        Assert.That(frames._items.Count, Is.EqualTo(9));
        Assert.That(process.ResidentBytes, Is.EqualTo(0x3000UL));
        Frame root = frames._items[0];
        var layout = metadata!.Value;
        ulong code = HardwareLeaf(frames, root, ImageBase);
        ulong stack = HardwareLeaf(frames, root, layout.StackPointer);
        Assert.That(code & ~PtePhysicalMask, Is.EqualTo(5UL));
        Assert.That(stack & ~PtePhysicalMask, Is.EqualTo(PteNx | 7));
        Assert.That(HardwareLeaf(frames, root, layout.GuardStart), Is.Zero);
        Assert.That(root._data[2048..], Is.All.EqualTo((byte)0));
        byte[] codeBytes = frames.ByPhysical(code & PtePhysicalMask)._data;
        Assert.That(codeBytes[..image.Length], Is.EqualTo(image));
        Assert.That(codeBytes[image.Length..], Is.All.EqualTo((byte)0));
        byte[] stackBytes = frames.ByPhysical(stack & PtePhysicalMask)._data;
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(stackBytes.AsSpan((int)(layout.StackPointer & 4095), 8)),
            Is.EqualTo(2UL));
        process.Dispose();
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(9)]
    public void X64ElfRollbackReleasesAllFramesAtEveryAllocationFailure(int failure)
    {
        var frames = new Frames { _failAt = failure };
        Assert.That(Elf64ProcessLoader.PrepareSnapshot(Executable(), Policy(), 0x3000, StackTop, StackBytes,
            [], [], s_randomBytes, policy => PreparedUserProcess.CreateX64Inactive(policy, 6, frames),
            out var process, out var metadata), Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(process, Is.Null);
        Assert.That(metadata, Is.Null);
        Assert.That(frames._items.Count, Is.EqualTo(failure - 1));
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
    }

    [Test]
    public void X64TableQuotaIsSeparateFromResidentDataQuota()
    {
        var frames = new Frames();
        Assert.That(Elf64ProcessLoader.PrepareSnapshot(Executable(), Policy(), 0x3000, StackTop, StackBytes,
            [], [], s_randomBytes, policy => PreparedUserProcess.CreateX64Inactive(policy, 5, frames),
            out var process, out var metadata), Is.EqualTo(ElfLoadStatus.MappingFailed));
        Assert.That(process, Is.Null);
        Assert.That(metadata, Is.Null);
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
    }

    [Test]
    public void X64BackendRejectsArm64WithoutAllocating()
    {
        var frames = new Frames();
        var policy = new ProcessPreparationPolicy(ProcessMachine.Arm64, 4096, 0x10000, 4096, 4096);
        using var process = PreparedUserProcess.CreateX64Inactive(policy, 4, frames);
        Assert.That(process, Is.Null);
        Assert.That(frames._items, Is.Empty);
    }

    [Test]
    public void X64TwoPreparedProcessesDoNotShareTableOrDataFrames()
    {
        var frames = new Frames();
        Assert.That(Elf64ProcessLoader.PrepareSnapshot(Executable(), Policy(), 0x3000, StackTop, StackBytes,
            [], [], s_randomBytes, policy => PreparedUserProcess.CreateX64Inactive(policy, 6, frames),
            out var a, out _), Is.EqualTo(ElfLoadStatus.Success));
        using var first = a!;
        Assert.That(Elf64ProcessLoader.PrepareSnapshot(Executable(), Policy(), 0x3000, StackTop, StackBytes,
            [], [], s_randomBytes, policy => PreparedUserProcess.CreateX64Inactive(policy, 6, frames),
            out var b, out _), Is.EqualTo(ElfLoadStatus.Success));
        using var second = b!;
        Frame firstRoot = frames._items[0];
        Frame secondRoot = frames._items[9];
        ulong firstEntry = HardwareLeaf(frames, firstRoot, ImageBase);
        ulong secondEntry = HardwareLeaf(frames, secondRoot, ImageBase);
        Assert.That(firstEntry & PtePhysicalMask, Is.Not.EqualTo(secondEntry & PtePhysicalMask));
        first.Dispose();
        Assert.That(frames._items.Take(9).All(f => f._disposed), Is.True);
        Assert.That(frames._items.Skip(9).All(f => !f._disposed), Is.True);
        Assert.That(HardwareLeaf(frames, secondRoot, ImageBase), Is.EqualTo(secondEntry));
    }

    private const ulong KernelDirectMap = 0xffff800000000000UL;
    private const ulong KernelRoot = 0x800000UL;
    private const ulong KernelDirectTable = 0x801000UL;
    private const ulong KernelImageTable = 0x802000UL;

    private static ulong[] KernelEntries()
    {
        var entries = new ulong[256];
        entries[0] = KernelDirectTable | PteNx | 7UL;
        entries[255] = KernelImageTable | 7UL;
        return entries;
    }

    [Test]
    public void KernelTemplateCopiesOnlySupervisorEntriesAndNeverOwnsKernelFrames()
    {
        ulong[] entries = KernelEntries();
        entries[1] = 0x123000UL; // not present: must become zero
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries)!;
        Assert.That(template, Is.Not.Null);
        entries[0] = 0;
        var frames = new Frames();
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        try
        {
            Frame root = frames._items[0];
            Assert.That(root._data[..2048], Is.All.EqualTo((byte)0));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(2048, 8)),
                Is.EqualTo(KernelDirectTable | PteNx | 3UL));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(2056, 8)), Is.Zero);
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(4088, 8)),
                Is.EqualTo(KernelImageTable | 3UL));
            Assert.That(table.TryMapPage(0x400000, 0x12345000, UserPagePermissions.Read), Is.True);
            Assert.That(table.TryUnmapPage(KernelDirectMap), Is.False);
            Assert.That(table.TryProtectPage(KernelDirectMap, UserPagePermissions.Read), Is.False);
            Assert.That(table.TryMapPage(KernelDirectMap, 0x12345000, UserPagePermissions.Read), Is.False);
            Assert.That(table.TablePages, Is.EqualTo(4UL));
            Assert.That(frames._items.All(f => f.PhysicalAddress != KernelDirectTable &&
                f.PhysicalAddress != KernelImageTable), Is.True);
        }
        finally
        {
            table.Destroy();
        }
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
        Assert.That(template.Entry(0), Is.EqualTo(KernelDirectTable | PteNx | 3UL));
    }

    [TestCase(0UL)]
    [TestCase(KernelRoot | 3UL)]
    [TestCase(0x1000000000000UL | 3UL)]
    [TestCase(KernelDirectTable | 0x83UL)]
    [TestCase(3UL)]
    public void KernelTemplateRejectsMalformedRequiredSlot(ulong entry)
    {
        ulong[] entries = KernelEntries();
        entries[0] = entry;
        Assert.That(X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries), Is.Null);
    }

    [TestCase(31)]
    [TestCase(53)]
    public void KernelTemplateRejectsUnsupportedPhysicalWidth(int bits)
    {
        Assert.That(X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, bits, KernelEntries()), Is.Null);
    }

    [Test]
    public void KernelTemplateRejectsMissingImageSlotAndInvalidRoot()
    {
        ulong[] entries = KernelEntries();
        entries[255] = 0;
        Assert.That(X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries), Is.Null);
        Assert.That(X64KernelRootTemplate.Create(0, KernelDirectMap, 48, KernelEntries()), Is.Null);
        Assert.That(X64KernelRootTemplate.Create(KernelRoot + 1, KernelDirectMap, 48, KernelEntries()), Is.Null);
        Assert.That(X64KernelRootTemplate.Create(KernelRoot, 0x1000, 48, KernelEntries()), Is.Null);
        Assert.That(X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, new ulong[255]), Is.Null);
    }

    [Test]
    public void KernelTemplateDetectsTopLevelChangesButIgnoresAccessedBit()
    {
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        ulong[] entries = KernelEntries();
        entries[0] |= 1UL << 5;
        var current = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries)!;
        var frames = new Frames();
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        try
        {
            Assert.That(table.MatchesKernelMappings(current), Is.True);
            entries[1] = 0x803003UL;
            var changed = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries)!;
            Assert.That(table.MatchesKernelMappings(changed), Is.False);
            var otherRoot = X64KernelRootTemplate.Create(0x900000, KernelDirectMap, 48, KernelEntries())!;
            Assert.That(table.MatchesKernelMappings(otherRoot), Is.False);
        }
        finally
        {
            table.Destroy();
        }
        Assert.That(table.MatchesKernelMappings(current), Is.False);
    }

    [Test]
    public void CompletedKernelBranchesSurviveBothPrivateRootDestructions()
    {
        var frames = new Frames();
        ulong[] entries = KernelEntries();
        Assert.That(X64SharedKernelMappings.TryComplete(entries, KernelRoot, KernelDirectMap, 48, _ =>
        {
            ProcessFrame frame = frames.Allocate()!;
            frame.Bytes.Clear();
            return frame.PhysicalAddress;
        }), Is.True);
        Frame[] kernelBranches = frames._items.ToArray();
        Assert.That(kernelBranches.Length, Is.EqualTo(254));
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries)!;
        var first = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        Frame firstRoot = frames._items[^1];
        var second = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        Frame secondRoot = frames._items[^1];
        try
        {
            Assert.That(firstRoot._data[2048..], Is.EqualTo(secondRoot._data[2048..]));
            Assert.That(first.TryMapPage(0x400000, 0x12345000, UserPagePermissions.Read), Is.True);
            Assert.That(second.TryGetLeafEntry(0x400000, out _), Is.False);
            Assert.That(first.MatchesKernelMappings(template), Is.True);
            Assert.That(second.MatchesKernelMappings(template), Is.True);
        }
        finally
        {
            first.Destroy();
            second.Destroy();
        }
        Assert.That(kernelBranches.All(frame => !frame._disposed), Is.True);
        Assert.That(frames._items.Skip(kernelBranches.Length).All(frame => frame._disposed), Is.True);
    }

    [Test]
    public void KernelMappingCheckReadsActualPrivateRootEntries()
    {
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        var frames = new Frames();
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        try
        {
            Span<byte> slot = frames._items[0]._data.AsSpan(2048, 8);
            Assert.That(table.MatchesKernelMappings(template), Is.True);
            BinaryPrimitives.WriteUInt64LittleEndian(slot, template.Entry(0) | (1UL << 5));
            Assert.That(table.MatchesKernelMappings(template), Is.True);
            BinaryPrimitives.WriteUInt64LittleEndian(slot, template.Entry(0) | 4UL);
            Assert.That(table.MatchesKernelMappings(template), Is.False);
            BinaryPrimitives.WriteUInt64LittleEndian(slot, 0);
            Assert.That(table.MatchesKernelMappings(template), Is.False);
        }
        finally
        {
            table.Destroy();
        }
    }

    [Test]
    public void DiagnosticRootRequiresValidatedCompletePrivatePml4()
    {
        var frames = new Frames();
        ulong[] entries = KernelEntries();
        var sparse = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries)!;
        var sparseTable = X64InactiveProcessPageTable.Create(frames, 4, sparse)!;
        Assert.That(sparseTable.TryGetDiagnosticRoot(sparse, KernelRoot, entries, out ulong physical), Is.False);
        Assert.That(physical, Is.Zero);
        sparseTable.Destroy();

        int count = 0;
        Assert.That(X64SharedKernelMappings.TryComplete(entries, KernelRoot, KernelDirectMap, 48,
            _ => 0x1000000UL + (ulong)count++ * 4096), Is.True);
        var complete = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, entries)!;
        var table = X64InactiveProcessPageTable.Create(frames, 4, complete)!;
        Frame root = frames._items[^1];
        try
        {
            Assert.That(table.TryGetDiagnosticRoot(complete, KernelRoot, entries, out physical), Is.True);
            Assert.That(physical, Is.EqualTo(root.PhysicalAddress));
            Assert.That(table.TryGetDiagnosticRoot(complete, KernelRoot + 4096, entries, out physical), Is.False);
            Assert.That(physical, Is.Zero);
            BinaryPrimitives.WriteUInt64LittleEndian(root._data.AsSpan(2048, 8), complete.Entry(0) | 4UL);
            Assert.That(table.TryGetDiagnosticRoot(complete, KernelRoot, entries, out physical), Is.False);
            Assert.That(physical, Is.Zero);
        }
        finally
        {
            table.Destroy();
        }
        Assert.That(table.TryGetDiagnosticRoot(complete, KernelRoot, entries, out physical), Is.False);
    }

    [Test]
    public void DiagnosticBorrowPreservesBootBranchesWithoutOwningThem()
    {
        var frames = new Frames();
        Frame borrowed = (Frame)frames.Allocate()!;
        ulong[] upper = KernelEntries();
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, upper)!;
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        Frame root = frames._items[^1];
        var lower = new ulong[256];
        lower[0] = borrowed.PhysicalAddress | 3UL;
        lower[2] = 0x987000; // boot software metadata
        ulong probe = (1UL << 39) + 0x400000;
        try
        {
            Assert.That(table.TryMapPage(probe, 0x12345000, UserPagePermissions.Read), Is.True);
            ulong ownedEntry = BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(8, 8));
            Assert.That(table.TryBorrowDiagnosticLower(lower, probe), Is.True);
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(0, 8)), Is.EqualTo(lower[0]));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(8, 8)), Is.EqualTo(ownedEntry));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(16, 8)), Is.EqualTo(lower[2]));
            Assert.That(table.TryMapPage(0x400000, 0x12345000, UserPagePermissions.Read), Is.False);
            Assert.That(table.TryUnmapPage(probe), Is.False);
            Assert.That(table.TryBorrowDiagnosticLower(lower, probe), Is.False);
            table.DetachDiagnosticLower();
            table.DetachDiagnosticLower();
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(0, 8)), Is.Zero);
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(16, 8)), Is.Zero);
            Assert.That(table.TryGetLeafEntry(probe, out _), Is.True);
            Assert.That(table.TablePages, Is.EqualTo(4UL));
        }
        finally
        {
            table.Destroy();
        }
        Assert.That(borrowed._disposed, Is.False);
        Assert.That(frames._items.Skip(1).All(frame => frame._disposed), Is.True);
    }

    [Test]
    public void UserDiagnosticBorrowMasksUserAccessWithoutOwningBootBranches()
    {
        var frames = new Frames();
        Frame borrowed = (Frame)frames.Allocate()!;
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        Frame root = frames._items[^1];
        var lower = new ulong[256];
        lower[0] = borrowed.PhysicalAddress | 7UL;
        ulong probe = (1UL << 39) + 0x400000;
        try
        {
            Assert.That(table.TryMapPage(probe, 0x12345000, UserPagePermissions.Read | UserPagePermissions.Execute), Is.True);
            ulong ownedEntry = BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(8, 8));
            Assert.That(table.TryBorrowDiagnosticLower(lower, probe, supervisorOnly: true), Is.True);
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(0, 8)), Is.EqualTo(lower[0] & ~4UL));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(8, 8)), Is.EqualTo(ownedEntry));
            Assert.That(ownedEntry & 4UL, Is.EqualTo(4UL));
            Assert.That(lower[0] & 4UL, Is.EqualTo(4UL));
            table.DetachDiagnosticLower();
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(0, 8)), Is.Zero);
        }
        finally
        {
            table.Destroy();
        }
        Assert.That(borrowed._disposed, Is.False);
    }

    [TestCase(0x123003UL)]
    [TestCase(0x123000UL)]
    public void DiagnosticBorrowRejectsOccupiedProbeSlotWithoutMutation(ulong entry)
    {
        var frames = new Frames();
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        Frame root = frames._items[^1];
        try
        {
            Assert.That(table.TryMapPage(0x400000, 0x12345000, UserPagePermissions.Read), Is.True);
            byte[] before = root._data.ToArray();
            var lower = new ulong[256];
            lower[0] = entry;
            lower[1] = 0x903003;
            Assert.That(table.TryBorrowDiagnosticLower(lower, 0x400000), Is.False);
            Assert.That(root._data, Is.EqualTo(before));
        }
        finally
        {
            table.Destroy();
        }
    }

    [TestCase(KernelRoot | 3UL)]
    [TestCase(0x903083UL)]
    [TestCase(3UL)]
    public void DiagnosticBorrowRejectsMalformedBootBranchWithoutMutation(ulong entry)
    {
        var frames = new Frames();
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        Frame root = frames._items[^1];
        try
        {
            Assert.That(table.TryMapPage(0x400000, 0x12345000, UserPagePermissions.Read), Is.True);
            byte[] before = root._data.ToArray();
            var lower = new ulong[256];
            lower[1] = 0x903003;
            lower[2] = entry;
            Assert.That(table.TryBorrowDiagnosticLower(lower, 0x400000), Is.False);
            Assert.That(root._data, Is.EqualTo(before));
        }
        finally
        {
            table.Destroy();
        }
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(127)]
    [TestCase(255)]
    public void ElfDiagnosticUsesRealLoaderAndOwnedEntryAndStack(int slot)
    {
        ulong address = ((ulong)slot << 39) + 0x400000;
        var frames = new Frames();
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        Assert.That(Elf64DiagnosticImage.Prepare(address,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit, frames, template),
            out var prepared, out var metadata), Is.EqualTo(ElfLoadStatus.Success));
        using var process = prepared!;
        Assert.That(metadata.HasValue, Is.True);
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out var table, out var context), Is.True);
        Assert.That(context.EntryPoint, Is.EqualTo(address + 0x100));
        Assert.That(context.StackPointer >> 39, Is.EqualTo((ulong)slot));
        Assert.That(table, Is.Not.Null);
        Assert.That(process.ResidentBytes, Is.EqualTo(Elf64DiagnosticImage.ResidentLimit));
        Frame root = frames._items[0];
        ulong codeEntry = HardwareLeaf(frames, root, context.EntryPoint);
        ulong stackEntry = HardwareLeaf(frames, root, context.StackPointer);
        Frame code = frames.ByPhysical(codeEntry & PtePhysicalMask);
        Frame stack = frames.ByPhysical(stackEntry & PtePhysicalMask);
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(code._data.AsSpan((int)(context.EntryPoint & 4095), 8)),
            Is.EqualTo(Elf64DiagnosticImage.CodeWord));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(stack._data.AsSpan((int)(context.StackPointer & 4095), 8)),
            Is.EqualTo(Elf64DiagnosticImage.ArgumentCount));
        // A leaf pointing at the wrong owned physical frame must fail before
        // the architecture is allowed to dereference either virtual word.
        Frame leafTable = root;
        for (int shift = 39; shift >= 21; shift -= 9)
        {
            int index = (int)((context.EntryPoint >> shift) & 511);
            ulong branch = BinaryPrimitives.ReadUInt64LittleEndian(leafTable._data.AsSpan(index * 8, 8));
            leafTable = frames.ByPhysical(branch & PtePhysicalMask);
        }
        int leafIndex = (int)((context.EntryPoint >> 12) & 511);
        BinaryPrimitives.WriteUInt64LittleEndian(leafTable._data.AsSpan(leafIndex * 8, 8),
            (stackEntry & PtePhysicalMask) | 5UL);
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out _), Is.False);
        BinaryPrimitives.WriteUInt64LittleEndian(leafTable._data.AsSpan(leafIndex * 8, 8), codeEntry);
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out _), Is.True);
        process.Dispose();
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out _), Is.False);
        Assert.That(frames._items.All(f => f._disposed), Is.True);
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(255)]
    public void UserExecutionElfContainsFixedProgramAndRealInitialStack(int slot)
    {
        ulong address = ((ulong)slot << 39) + 0x400000;
        var frames = new Frames();
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        Assert.That(Elf64DiagnosticImage.Prepare(address,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit, frames, template),
            out var prepared, out var metadata, execute: true), Is.EqualTo(ElfLoadStatus.Success));
        using var process = prepared!;
        Assert.That(metadata.HasValue, Is.True);
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out var context), Is.True);
        Frame root = frames._items[0];
        ulong codeEntry = HardwareLeaf(frames, root, context.EntryPoint);
        ulong stackEntry = HardwareLeaf(frames, root, context.StackPointer);
        Assert.That(codeEntry & ~PtePhysicalMask, Is.EqualTo(5UL));
        Assert.That(stackEntry & ~PtePhysicalMask, Is.EqualTo((1UL << 63) | 7UL));
        Frame code = frames.ByPhysical(codeEntry & PtePhysicalMask);
        Frame stack = frames.ByPhysical(stackEntry & PtePhysicalMask);
        int offset = (int)(context.EntryPoint & 4095);
        Assert.That(code._data.AsSpan(offset, 10).ToArray(), Is.EqualTo(
            new byte[] { 0x8b, 0x04, 0x24, 0x83, 0xc0, 0x28, 0xcd, 0xf2, 0x0f, 0x0b }));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(stack._data.AsSpan((int)(context.StackPointer & 4095), 8)),
            Is.EqualTo(2UL));
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(255)]
    public void SyscallElfLoadsFullProgramAndMessageInSealedExecutablePage(int slot)
    {
        ulong address = ((ulong)slot << 39) + 0x400000;
        var frames = new Frames();
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        Assert.That(Elf64DiagnosticImage.Prepare(address,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit, frames, template),
            out var prepared, out var metadata, execute: true, syscall: true), Is.EqualTo(ElfLoadStatus.Success));
        using var process = prepared!;
        Assert.That(metadata.HasValue, Is.True);
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out var context, requireTwoStackPages: true), Is.True);
        Frame root = frames._items[0];
        ulong codeEntry = HardwareLeaf(frames, root, context.EntryPoint);
        ulong stackEntry = HardwareLeaf(frames, root, context.StackPointer);
        Assert.That(codeEntry & ~PtePhysicalMask, Is.EqualTo(5UL));
        Assert.That(stackEntry & ~PtePhysicalMask, Is.EqualTo((1UL << 63) | 7UL));
        Frame code = frames.ByPhysical(codeEntry & PtePhysicalMask);
        int offset = (int)(context.EntryPoint & 4095);
        Assert.That(Elf64DiagnosticImage.SyscallProgram.Length, Is.EqualTo(528));
        Assert.That(code._data.AsSpan(offset, 528).ToArray(), Is.EqualTo(Elf64DiagnosticImage.SyscallProgram.ToArray()));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(code._data.AsSpan(offset, 8)), Is.EqualTo(Elf64DiagnosticImage.SyscallCodeWord));
        Assert.That(code._data.AsSpan(offset + 0x201, 15).ToArray(),
            Is.EqualTo(new byte[] { 72, 101, 108, 108, 111, 44, 32, 67, 111, 115, 109, 111, 115, 33, 10 }));
        foreach (int instructionOffset in new[] { 0x16, 0x31, 0x49, 0x5c, 0x78, 0xa0, 0xbe, 0xda, 0xf5, 0x110, 0x120, 0x130, 0x14c, 0x16d, 0x181, 0x195, 0x1ba, 0x1d3, 0x1e0, 0x1ef, 0x1fd })
        {
            Assert.That(code._data[offset + instructionOffset], Is.EqualTo(0x0f));
            Assert.That(code._data[offset + instructionOffset + 1], Is.EqualTo(0x05));
        }
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void SyscallStackAdmissionRefusesCorruptedLowerStackLeaf(int corruption)
    {
        var frames = new Frames();
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        Assert.That(Elf64DiagnosticImage.Prepare(0x400000,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit, frames, template),
            out var prepared, out var metadata, execute: true, syscall: true), Is.EqualTo(ElfLoadStatus.Success));
        using var process = prepared!;
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out var context, requireTwoStackPages: true), Is.True);
        ulong lower = (context.StackPointer & ~4095UL) - 4096;
        Frame leaf = frames._items[0];
        for (int shift = 39; shift >= 21; shift -= 9)
        {
            int index = (int)((lower >> shift) & 511);
            ulong branch = BinaryPrimitives.ReadUInt64LittleEndian(leaf._data.AsSpan(index * 8, 8));
            leaf = frames.ByPhysical(branch & PtePhysicalMask);
        }
        int offset = (int)((lower >> 12) & 511) * 8;
        ulong original = BinaryPrimitives.ReadUInt64LittleEndian(leaf._data.AsSpan(offset, 8));
        ulong replacement = corruption switch
        {
            0 => 0UL,
            1 => original & ~4UL,
            _ => HardwareLeaf(frames, frames._items[0], context.StackPointer)
        };
        try
        {
            BinaryPrimitives.WriteUInt64LittleEndian(leaf._data.AsSpan(offset, 8), replacement);
            Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out _, requireTwoStackPages: true), Is.False);
        }
        finally
        {
            BinaryPrimitives.WriteUInt64LittleEndian(leaf._data.AsSpan(offset, 8), original);
        }
        Assert.That(process.CoreOwner.TryGetX64DiagnosticContext(out _, out _, requireTwoStackPages: true), Is.True);
    }

    [Test]
    public void ApprovedDiskSnapshotUsesActualFramesAndRetires()
    {
        const ulong address = 0x400000;
        Assert.That(Elf64DiagnosticImage.TryCreate(address, out byte[] snapshot, out _, out _,
            execute: true, syscall: true), Is.True);
        var frames = new Frames();
        Assert.That(Elf64DiagnosticImage.PrepareApprovedSyscallSnapshot(address, snapshot,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit, frames),
            out var process, out var metadata), Is.EqualTo(ElfLoadStatus.Success));
        using var prepared = process!;
        Assert.That(metadata.HasValue, Is.True);
        var layout = metadata!.Value;
        Assert.That(prepared.IsSealed, Is.True);
        Assert.That(prepared.ResidentBytes, Is.EqualTo(Elf64DiagnosticImage.ResidentLimit));
        byte[] bytes = new byte[Elf64DiagnosticImage.SyscallProgram.Length];
        Assert.That(prepared.TryCopyFromInactiveUser(layout.EntryPoint, bytes), Is.True);
        Assert.That(bytes, Is.EqualTo(Elf64DiagnosticImage.SyscallProgram.ToArray()));
        Assert.That(prepared.CoreOwner.TryGetX64DiagnosticContext(out _, out _, requireTwoStackPages: true), Is.True);
        prepared.Dispose();
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
    }

    [TestCase(0)]
    [TestCase(24)]
    [TestCase(80)]
    [TestCase(0x100)]
    [TestCase(0x100 + 527)]
    [TestCase(0x3ff)]
    [TestCase(-1)]
    [TestCase(-2)]
    public void ChangedDiskSnapshotNeverAllocatesProcessFrames(int offset)
    {
        const ulong address = 0x400000;
        Assert.That(Elf64DiagnosticImage.TryCreate(address, out byte[] snapshot, out _, out _,
            execute: true, syscall: true), Is.True);
        if (offset == -1)
        {
            snapshot = snapshot[..^1];
        }
        else if (offset == -2)
        {
            Array.Resize(ref snapshot, snapshot.Length + 1);
        }
        else
        {
            snapshot[offset] ^= 1;
        }
        var frames = new Frames();
        int factoryCalls = 0;
        Assert.That(Elf64DiagnosticImage.PrepareApprovedSyscallSnapshot(address, snapshot, policy =>
        {
            factoryCalls++;
            return PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit, frames);
        }, out var process, out var metadata), Is.EqualTo(ElfLoadStatus.InvalidExecutable));
        Assert.That(factoryCalls, Is.Zero);
        Assert.That(process, Is.Null);
        Assert.That(metadata, Is.Null);
        Assert.That(frames._items, Is.Empty);
    }

    [Test]
    public void ApprovedDiskSnapshotForDifferentAddressIsRejected()
    {
        Assert.That(Elf64DiagnosticImage.TryCreate(0x400000, out byte[] snapshot, out _, out _,
            execute: true, syscall: true), Is.True);
        Assert.That(Elf64DiagnosticImage.PrepareApprovedSyscallSnapshot(0x800000, snapshot,
            _ => throw new InvalidOperationException("Must not allocate"), out var process, out var metadata),
            Is.EqualTo(ElfLoadStatus.InvalidExecutable));
        Assert.That(process, Is.Null);
        Assert.That(metadata, Is.Null);
    }

    [Test]
    public void SyscallFixtureRequiresExplicitExecutionMode()
    {
        Assert.That(Elf64DiagnosticImage.TryCreate(0x400000, out byte[] image, out _, out _, syscall: true), Is.False);
        Assert.That(image, Is.Empty);
    }

    [TestCase(0UL)]
    [TestCase(0x400001UL)]
    [TestCase(0x7ffffff000UL)]
    [TestCase(0x800000000000UL)]
    public void ElfDiagnosticRejectsInvalidOrCrossSlotLayout(ulong address)
    {
        Assert.That(Elf64DiagnosticImage.TryCreate(address, out byte[] image, out _, out _), Is.False);
        Assert.That(image, Is.Empty);
    }

    [Test]
    public void UnsealedContextIsNotHardwareProbeEligible()
    {
        var frames = new Frames();
        using var owner = PreparedUserProcess.CreateX64Inactive(
            new ProcessPreparationPolicy(ProcessMachine.X64, 4096, 0x80000000, 4096, 0x3000),
            4, frames)!;
        Assert.That(owner.CoreOwner.TryGetX64DiagnosticContext(out _, out _), Is.False);
    }

    [Test]
    public void UnregisteredDiagnosticNeverInvokesNativeCode()
    {
        Assert.That(Cosmos.Kernel.System.Diagnostics.ProcessAddressSpaceDiagnostics.RunX64RootProbe(),
            Does.StartWith("FAIL vmroot: no root diagnostic"));
        Assert.That(Cosmos.Kernel.System.Diagnostics.ProcessAddressSpaceDiagnostics.RunX64ElfProbe(),
            Does.StartWith("FAIL vmelf: no available diagnostic address"));
        Assert.That(Cosmos.Kernel.System.Diagnostics.ProcessAddressSpaceDiagnostics.RunX64UserEntryCheck(),
            Does.StartWith("FAIL vmring3check: no available diagnostic address"));
        Assert.That(Cosmos.Kernel.System.Diagnostics.ProcessAddressSpaceDiagnostics.SetupX64UserEntry(),
            Does.StartWith("FAIL vmring3setup: no x64 setup provider"));
        Assert.That(Cosmos.Kernel.System.Diagnostics.ProcessAddressSpaceDiagnostics.RunX64UserElfProbe(),
            Does.StartWith("FAIL vmring3: no available diagnostic address"));
        Assert.That(Cosmos.Kernel.System.Diagnostics.ProcessAddressSpaceDiagnostics.RunX64SyscallProbe(),
            Does.StartWith("FAIL vmsyscall: no available diagnostic address"));
    }

    [Test]
    public void KernelTemplateLimitsPrivatePhysicalAddressWidth()
    {
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 36, KernelEntries())!;
        var frames = new Frames();
        var table = X64InactiveProcessPageTable.Create(frames, 4, template)!;
        try
        {
            Assert.That(table.TryMapPage(0x400000, 1UL << 36, UserPagePermissions.Read), Is.False);
            Assert.That(table.TablePages, Is.EqualTo(1UL));
            Assert.That(table.TryMapPage(0x400000, (1UL << 36) - 4096, UserPagePermissions.Read), Is.True);
        }
        finally
        {
            table.Destroy();
        }
    }

    [Test]
    public void PreparedElfCombinesPrivateAndKernelMappings()
    {
        var template = X64KernelRootTemplate.Create(KernelRoot, KernelDirectMap, 48, KernelEntries())!;
        var frames = new Frames();
        Assert.That(Elf64ProcessLoader.PrepareSnapshot(Executable(), Policy(), 0x3000, StackTop, StackBytes,
            [], [], s_randomBytes, policy => PreparedUserProcess.CreateX64Inactive(policy, 6, frames, template),
            out var process, out var metadata), Is.EqualTo(ElfLoadStatus.Success));
        using var prepared = process!;
        Assert.That(prepared.IsSealed, Is.True);
        Assert.That(metadata.HasValue, Is.True);
        Assert.That(frames._items.Count, Is.EqualTo(9));
        Frame root = frames._items[0];
        Assert.That(HardwareLeaf(frames, root, ImageBase) & ~PtePhysicalMask, Is.EqualTo(5UL));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(2048, 8)),
            Is.EqualTo(KernelDirectTable | PteNx | 3UL));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(root._data.AsSpan(4088, 8)),
            Is.EqualTo(KernelImageTable | 3UL));
        prepared.Dispose();
        Assert.That(frames._items.All(f => f._disposed && f._data.All(b => b == 0)), Is.True);
    }

    private sealed class Frame : ProcessFrame
    {
        internal readonly byte[] _data = new byte[4096];
        internal bool _disposed;
        internal override ulong PhysicalAddress { get; }
        internal override Span<byte> Bytes => _data;

        internal Frame(ulong address)
        {
            PhysicalAddress = address;
            Array.Fill(_data, (byte)0xab);
        }

        public override void Dispose()
        {
            Assert.That(_disposed, Is.False, "Frame released twice");
            _data.AsSpan().Clear();
            _disposed = true;
        }
    }

    private sealed class Frames : IProcessFrameAllocator
    {
        internal readonly List<Frame> _items = new();
        internal int _failAt;
        private int _calls;
        public ProcessFrame? Allocate()
        {
            if (++_calls == _failAt)
            {
                return null;
            }
            var frame = new Frame((ulong)_calls * 4096);
            _items.Add(frame);
            return frame;
        }
        internal Frame ByPhysical(ulong physical) => _items.Single(f => f.PhysicalAddress == physical);
    }

    private sealed class Root(Frames frames) : IUnpublishedProcessPageTable
    {
        internal readonly Dictionary<ulong, (ulong Physical, UserPagePermissions Permissions)> _pages = new();
        internal int _mapFailAt, _protectFailAt, _destroyCount;
        internal bool _throwDestroy;
        private int _maps, _protects;

        public bool TryMapPage(ulong address, ulong physical, UserPagePermissions permissions)
        {
            Assert.That(permissions, Is.EqualTo(UserPagePermissions.Read | UserPagePermissions.Write));
            Assert.That(frames.ByPhysical(physical)._data, Is.All.EqualTo((byte)0));
            _pages.Add(address, (physical, permissions));
            // Model a backend that may install a mapping before reporting failure.
            return ++_maps != _mapFailAt;
        }

        public bool TryProtectPage(ulong address, UserPagePermissions permissions)
        {
            _pages[address] = (_pages[address].Physical, permissions);
            return ++_protects != _protectFailAt;
        }

        public bool TryUnmapPage(ulong address) => _pages.Remove(address);

        public void Destroy()
        {
            if (_throwDestroy)
            {
                throw new InvalidOperationException("Root still owns mappings.");
            }
            Assert.That(frames._items.All(f => !f._disposed), Is.True, "Frames freed before root");
            _pages.Clear();
            _destroyCount++;
        }
    }
}
