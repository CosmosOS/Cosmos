// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers.Binary;
using System.Text;
using Cosmos.Kernel.Core.Firmware;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Firmware;

/// <summary>
/// The GICv3 and the timer's line as the device tree names them. The trees
/// are written byte by byte here, never by the reader under test.
/// </summary>
[TestFixture]
public unsafe class DeviceTreeInterruptsTest
{
    private const uint GicPhandle = 1;

    [Test]
    public void VirtMachine_GicAndTimerFound()
    {
        // The values of QEMU's virt machine, whose cells count two for an address and two for a size.
        byte[] blob = Tree(
            Gic("arm,gic-v3", 0, 0x0800_0000, 0, 0x1_0000, 0, 0x080A_0000, 0, 0x00F6_0000),
            Timer(1, 13, 0x104, 1, 14, 0x104, 1, 11, 0x104, 1, 10, 0x104));

        AssertGic(blob, 0x0800_0000, 0x080A_0000, 0x00F6_0000);
        AssertTimer(blob, 30);
    }

    [Test]
    public void PixelWatch3_GicAndTimerFound()
    {
        // A machine whose controller and timer line are not the virt machine's.
        byte[] blob = Tree(
            Gic("arm,gic-v3", 0, 0x0F20_0000, 0, 0x1_0000, 0, 0x0F30_0000, 0, 0x10_0000),
            Timer(1, 1, 0xFF08, 1, 2, 0xFF08, 1, 3, 0xFF08, 1, 0, 0xFF08));

        AssertGic(blob, 0x0F20_0000, 0x0F30_0000, 0x10_0000);
        AssertTimer(blob, 18);
    }

    [Test]
    public void AddressAbove4GiB_HighCellFolded()
    {
        byte[] blob = Tree(Gic("arm,gic-v3", 1, 0x0800_0000, 0, 0x1_0000, 2, 0x080A_0000, 0, 0x2_0000));

        AssertGic(blob, 0x1_0800_0000, 0x2_080A_0000, 0x2_0000);
    }

    [Test]
    public void NoSuchNodes_NothingFound()
    {
        byte[] blob = Tree(new Node("chosen"));

        AssertNoGic(blob);
        AssertNoTimer(blob);
    }

    [Test]
    public void GicV2_NotTakenForAGicV3()
    {
        // The same reg shape, but the second window is the processor's interface.
        AssertNoGic(Tree(Gic("arm,cortex-a15-gic", 0, 0x0800_0000, 0, 0x1_0000, 0, 0x0801_0000, 0, 0x1_0000)));
    }

    [Test]
    public void GicWithoutRedistributors_NotFound()
    {
        AssertNoGic(Tree(Gic("arm,gic-v3", 0, 0x0800_0000, 0, 0x1_0000)));
    }

    [Test]
    public void DisabledNodes_Skipped()
    {
        Node gic = Gic("arm,gic-v3", 0, 0x1000_0000, 0, 0x1_0000, 0, 0x1010_0000, 0, 0x2_0000);
        gic.Properties.Add(("status", Text("disabled")));
        Node timer = Timer(1, 1, 8, 1, 2, 8);
        timer.Properties.Add(("status", Text("disabled")));
        AssertNoGic(Tree(gic));
        AssertNoTimer(Tree(gic, timer));

        // The next node of the kind is taken.
        Node second = Gic("arm,gic-v3", 0, 0x2000_0000, 0, 0x1_0000, 0, 0x2010_0000, 0, 0x4_0000);
        AssertGic(Tree(gic, second), 0x2000_0000, 0x2010_0000, 0x4_0000);
    }

    [TestCase(0u, 14u, TestName = "Timer_SharedLine_NotFound")]
    [TestCase(1u, 16u, TestName = "Timer_NumberPastThePrivateLines_NotFound")]
    [TestCase(1u, uint.MaxValue, TestName = "Timer_NumberThatWouldWrap_NotFound")]
    public void Timer_NotAPrivateLine_NotFound(uint type, uint number)
    {
        AssertNoTimer(Tree(Gic("arm,gic-v3"), Timer(1, 13, 8, type, number, 8)));
    }

    [Test]
    public void Timer_OneInterrupt_NotFound()
    {
        AssertNoTimer(Tree(Gic("arm,gic-v3"), Timer(1, 13, 8)));
    }

    [Test]
    public void Timer_NamedInterrupts_NotReadByPlace()
    {
        Node timer = Timer(1, 14, 8, 1, 11, 8);
        timer.Properties.Add(("interrupt-names", Text("phys", "virt")));
        AssertNoTimer(Tree(Gic("arm,gic-v3"), timer));
    }

    [Test]
    public void Timer_NoInterruptParent_NotFound()
    {
        // Without the parent's #interrupt-cells the entries have no known width.
        AssertNoTimer(Tree(Timer(1, 13, 8, 1, 14, 8)));
    }

    private static void AssertGic(byte[] blob, ulong distributor, ulong redistributors, ulong length)
    {
        fixed (byte* address = blob)
        {
            bool found = DeviceTreeInterrupts.TryFindGicV3(Open(address), out ulong foundDistributor, out ulong foundRedistributors, out ulong foundLength);
            Assert.Multiple(() =>
            {
                Assert.That(found, Is.True);
                Assert.That(foundDistributor, Is.EqualTo(distributor));
                Assert.That(foundRedistributors, Is.EqualTo(redistributors));
                Assert.That(foundLength, Is.EqualTo(length));
            });
        }
    }

    private static void AssertNoGic(byte[] blob)
    {
        fixed (byte* address = blob)
        {
            Assert.That(DeviceTreeInterrupts.TryFindGicV3(Open(address), out _, out _, out _), Is.False);
        }
    }

    private static void AssertTimer(byte[] blob, uint line)
    {
        fixed (byte* address = blob)
        {
            bool found = DeviceTreeInterrupts.TryFindTimerLine(Open(address), out uint foundLine);
            Assert.Multiple(() =>
            {
                Assert.That(found, Is.True);
                Assert.That(foundLine, Is.EqualTo(line));
            });
        }
    }

    private static void AssertNoTimer(byte[] blob)
    {
        fixed (byte* address = blob)
        {
            Assert.That(DeviceTreeInterrupts.TryFindTimerLine(Open(address), out _), Is.False);
        }
    }

    private static DeviceTree Open(byte* address)
    {
        Assert.That(DeviceTree.TryOpen(address, out DeviceTree? tree, out string? reason), Is.True, reason);
        return tree!;
    }

    private static Node Gic(string compatible, params uint[] reg)
    {
        return new Node("intc",
            ("compatible", Text(compatible)),
            ("#interrupt-cells", Cells(3)),
            ("interrupt-controller", []),
            ("reg", Cells(reg)),
            ("phandle", Cells(GicPhandle)));
    }

    private static Node Timer(params uint[] interrupts)
    {
        return new Node("timer", ("compatible", Text("arm,armv8-timer", "arm,armv7-timer")), ("interrupts", Cells(interrupts)));
    }

    /// <summary>A flattened tree of version 17 whose root has these children.</summary>
    private static byte[] Tree(params Node[] children)
    {
        const int HeaderBytes = 40;
        const int ReservationBytes = 16;
        List<byte> structure = [];
        List<byte> strings = [];

        Begin("");
        Property("#address-cells", Cells(2));
        Property("#size-cells", Cells(2));
        Property("interrupt-parent", Cells(GicPhandle));
        foreach (Node child in children)
        {
            Begin(child.Name);
            foreach ((string name, byte[] value) in child.Properties)
            {
                Property(name, value);
            }

            structure.AddRange(Cells(2));
        }

        structure.AddRange(Cells(2, 9));

        uint structureAt = HeaderBytes + ReservationBytes;
        uint stringsAt = structureAt + (uint)structure.Count;
        uint total = stringsAt + (uint)strings.Count;
        List<byte> blob = [.. Cells(0xD00D_FEED, total, structureAt, stringsAt, HeaderBytes, 17, 16, 0, (uint)strings.Count, (uint)structure.Count)];
        blob.AddRange(new byte[ReservationBytes]);
        blob.AddRange(structure);
        blob.AddRange(strings);
        return [.. blob];

        void Begin(string name)
        {
            structure.AddRange(Cells(1));
            Padded(Text(name));
        }

        void Property(string name, byte[] value)
        {
            structure.AddRange(Cells(3, (uint)value.Length, (uint)strings.Count));
            strings.AddRange(Text(name));
            Padded(value);
        }

        void Padded(byte[] value)
        {
            structure.AddRange(value);
            structure.AddRange(new byte[-value.Length & 3]);
        }
    }

    private static byte[] Cells(params uint[] values)
    {
        byte[] bytes = new byte[values.Length * sizeof(uint)];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * sizeof(uint)), values[i]);
        }

        return bytes;
    }

    private static byte[] Text(params string[] values)
    {
        return Encoding.ASCII.GetBytes(string.Concat(values.Select(value => value + "\0")));
    }

    private sealed class Node(string name, params (string Name, byte[] Value)[] properties)
    {
        public string Name { get; } = name;

        public List<(string Name, byte[] Value)> Properties { get; } = [.. properties];
    }
}
