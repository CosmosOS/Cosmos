// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.HAL.DriverKit.Buses.Pci;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.DriverKit;

[TestFixture]
[TestOf(typeof(PciLineRouting))]
public class PciLineRoutingTest
{
    /// <summary>A board whose firmware describes the pins it is given, and a controller that opens any line not taken.</summary>
    private sealed class Board : PciLineRouting
    {
        public Dictionary<(byte Bus, byte Device, byte Pin), PciLineRoute> Wiring { get; } = [];
        public HashSet<uint> Taken { get; } = [];
        public List<string> Calls { get; } = [];

        public void Wire(byte bus, byte device, params uint[] lines)
        {
            for (int pin = 0; pin < lines.Length; pin++)
            {
                Wiring[(bus, device, (byte)pin)] = new PciLineRoute(lines[pin], isLevelTriggered: true, isActiveLow: true);
            }
        }

        protected override bool TryFindRoute(byte bus, byte device, byte pin, out PciLineRoute route)
        {
            return Wiring.TryGetValue((bus, device, pin), out route);
        }

        protected override bool TryOpenLine(PciLineRoute route, InterruptManager.IrqDelegate handler)
        {
            if (Taken.Contains(route.Line))
            {
                return false;
            }

            Calls.Add($"open {route.Line}");
            return true;
        }

        protected override void CloseLine(uint line)
        {
            Calls.Add($"close {line}");
        }

        internal override void MaskLine(uint line)
        {
            Calls.Add($"mask {line}");
        }

        internal override void UnmaskLine(uint line)
        {
            Calls.Add($"unmask {line}");
        }
    }

    private sealed class Member : IPciLineMember
    {
        public string Name => "function";
        public bool ReportsAssertion => true;
        public bool IsAsserting => false;
        public void Deliver() { }
        public void Silence() { }
    }

    private static PciLineRoute Level(uint line)
    {
        return new PciLineRoute(line, isLevelTriggered: true, isActiveLow: true);
    }

    // The wiring of a ThinkCentre M93p: its two EHCIs at 1a.0 and 1d.0.
    [TestCase((byte)0x1A, 17u)]
    [TestCase((byte)0x1D, 23u)]
    public void TryResolve_RootBus_IsWhatTheFirmwareSays(byte device, uint line)
    {
        Board board = new();
        board.Wire(0, 0x1A, 17);
        board.Wire(0, 0x1D, 23);

        Assert.That(board.TryResolve(0, device, 0, out PciLineRoute route), Is.True);
        Assert.That(route.Line, Is.EqualTo(line));
    }

    [Test]
    public void TryResolve_UnknownPin_IsRefused()
    {
        Board board = new();
        board.Wire(0, 2, 16);

        Assert.That(board.TryResolve(0, 2, 1, out _), Is.False);
        Assert.That(board.TryResolve(3, 0, 0, out _), Is.False);
    }

    // A bridge at 00:1e.0 to bus 5: device d's pin p leaves it on pin (p + d) mod 4.
    [TestCase((byte)0, (byte)0, 20u)]
    [TestCase((byte)1, (byte)0, 21u)]
    [TestCase((byte)2, (byte)3, 21u)]
    [TestCase((byte)7, (byte)2, 21u)]
    public void TryResolve_BehindABridge_RotatesThePin(byte device, byte pin, uint line)
    {
        Board board = new();
        board.Wire(0, 0x1E, 20, 21, 22, 23);
        board.NoteBridge(5, 0, 0x1E);

        Assert.That(board.TryResolve(5, device, pin, out PciLineRoute route), Is.True);
        Assert.That(route.Line, Is.EqualTo(line));
    }

    [Test]
    public void TryResolve_BehindTwoBridges_RotatesTwice()
    {
        Board board = new();
        board.Wire(0, 1, 16, 17, 18, 19);
        board.NoteBridge(1, 0, 1);
        board.NoteBridge(2, 1, 3);

        // Device 2, INTB#: pin 3 out of the inner bridge, which is device 3 of bus 1: pin 2 out of the outer one.
        Assert.That(board.TryResolve(2, 2, 1, out PciLineRoute route), Is.True);
        Assert.That(route.Line, Is.EqualTo(18));
    }

    [Test]
    public void TryResolve_DescribedBus_WinsOverTheBridge()
    {
        Board board = new();
        board.Wire(0, 1, 16, 17, 18, 19);
        board.Wire(1, 0, 24, 25, 26, 27);
        board.NoteBridge(1, 0, 1);

        // This laptop's graphics card, 01:00.1 INTB#, which Linux has on input 25.
        Assert.That(board.TryResolve(1, 0, 1, out PciLineRoute route), Is.True);
        Assert.That(route.Line, Is.EqualTo(25));
    }

    // A bridge firmware gave no bus, or one that leads back up, is not followed.
    [TestCase((byte)0)]
    [TestCase((byte)2)]
    public void NoteBridge_IgnoresABusNotBelowIt(byte secondaryBus)
    {
        Board board = new();
        board.NoteBridge(secondaryBus, 2, 1);

        Assert.That(board.TryResolve(secondaryBus, 0, 0, out _), Is.False);
    }

    [Test]
    public void TryConnect_OpensALineOnceAndClosesItBehindTheLast()
    {
        Board board = new();
        Member first = new();
        Member second = new();

        Assert.That(board.TryConnect(Level(16), first), Is.True);
        Assert.That(board.TryConnect(Level(16), second), Is.True);
        board.Disconnect(Level(16), first);
        Assert.That(board.Calls, Is.EqualTo(new[] { "open 16" }));
        board.Disconnect(Level(16), second);
        Assert.That(board.Calls, Is.EqualTo(new[] { "open 16", "close 16" }));

        Assert.That(board.TryConnect(Level(16), first), Is.True);
        Assert.That(board.Calls, Has.Count.EqualTo(3));
    }

    [Test]
    public void TryConnect_RefusedWhenTheLineHasAnotherOwner()
    {
        Board board = new();
        board.Taken.Add(12);

        Assert.That(board.TryConnect(Level(12), new Member()), Is.False);
        board.Taken.Clear();
        Assert.That(board.TryConnect(Level(12), new Member()), Is.True);
    }

    [Test]
    public void TryConnect_RefusedWithAnotherSignalling()
    {
        Board board = new();
        board.TryConnect(Level(10), new Member());

        Assert.That(board.TryConnect(new PciLineRoute(10, isLevelTriggered: true, isActiveLow: false), new Member()), Is.False);
    }
}
