// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Kernel.Core.CPU;

namespace Cosmos.Kernel.HAL.DriverKit.Buses.Pci;

/// <summary>
/// One input of the interrupt controller and the functions connected to it. A
/// board wires several functions to the same input, and nothing in a delivery
/// says which one raised it, so each delivery runs every member's handler.
/// Members join and leave in thread context, on the kit worker, by replacing
/// the array the handler reads; the handler takes no lock.
/// </summary>
/// <remarks>
/// A level-triggered line is delivered again for as long as a function asserts
/// it. When nobody makes that function stop, because it has no driver or its
/// handler does not acknowledge it, the deliveries follow one another and the
/// kernel gets nothing else done. The line looks for that on one delivery in
/// <see cref="SampleInterval"/>: a member should assert it on entry and none
/// once the handlers ran. After <see cref="StrikeLimit"/> samples in a row that
/// say otherwise it silences the member still asserting, or reports that the
/// line itself has to be masked.
/// </remarks>
internal sealed class PciSharedLine
{
    /// <summary>One delivery in this many is looked at: reading the functions' status takes longer than most handlers.</summary>
    internal const uint SampleInterval = 1024;

    /// <summary>Bad samples in a row before the line acts.</summary>
    internal const int StrikeLimit = 8;

    /// <summary>Samples further apart than this many seconds are not a line that keeps firing.</summary>
    private const int SampleWindowSeconds = 1;

    private readonly Action<PciSharedLine> _onStuck;
    private IPciLineMember[] _members;
    private uint _deliveries;
    private long _lastSample;
    private int _strikes;

    /// <summary>Where the line arrives.</summary>
    internal PciLineRoute Route { get; }

    /// <summary>True once the last member left.</summary>
    internal bool IsEmpty => _members.Length == 0;

    /// <summary>The member silenced because its handler did not make it stop, or null when the line had to be masked. Meaningful once the line reported itself stuck.</summary>
    internal IPciLineMember? StuckMember { get; private set; }

    /// <summary>Set when the line reports itself stuck, cleared by whoever logs it.</summary>
    internal bool IsReportPending { get; set; }

    /// <param name="route">Where the line arrives.</param>
    /// <param name="first">The first function on it.</param>
    /// <param name="onStuck">Called in interrupt context when the line acted on a function that keeps asserting it; masks the line when <see cref="StuckMember"/> is null.</param>
    internal PciSharedLine(PciLineRoute route, IPciLineMember first, Action<PciSharedLine> onStuck)
    {
        Route = route;
        _members = [first];
        _onStuck = onStuck;
    }

    /// <summary>
    /// Adds a function. Refused on an edge-triggered line, where one
    /// function's pulse hides another's, and when a member or the newcomer
    /// cannot be told apart from the others. Thread context.
    /// </summary>
    /// <param name="member">The function.</param>
    /// <returns>False when the line cannot be shared.</returns>
    internal bool TryAdd(IPciLineMember member)
    {
        if (!Route.IsLevelTriggered || !member.ReportsAssertion)
        {
            return false;
        }

        IPciLineMember[] members = _members;
        for (int i = 0; i < members.Length; i++)
        {
            if (!members[i].ReportsAssertion)
            {
                return false;
            }
        }

        Volatile.Write(ref _members, [.. members, member]);
        return true;
    }

    /// <summary>Takes a function off the line; nothing when it is not on it. Thread context.</summary>
    /// <param name="member">The function.</param>
    internal void Remove(IPciLineMember member)
    {
        IPciLineMember[] members = _members;
        int index = -1;
        for (int i = 0; i < members.Length; i++)
        {
            if (ReferenceEquals(members[i], member))
            {
                index = i;
            }
        }

        if (index < 0)
        {
            return;
        }

        IPciLineMember[] remaining = new IPciLineMember[members.Length - 1];
        for (int i = 0; i < remaining.Length; i++)
        {
            remaining[i] = members[i < index ? i : i + 1];
        }

        Volatile.Write(ref _members, remaining);
    }

    /// <summary>The controller's handler for the line. Interrupt context; allocation-free.</summary>
    internal void HandleIrq(ref IRQContext context)
    {
        Deliver(Stopwatch.GetTimestamp());
    }

    /// <summary>Runs every member's handler, and on a sampled delivery checks that it was for something. Interrupt context; allocation-free.</summary>
    /// <param name="timestamp">The time of the delivery, in <see cref="Stopwatch"/> ticks.</param>
    internal void Deliver(long timestamp)
    {
        IPciLineMember[] members = Volatile.Read(ref _members);
        bool isSample = ++_deliveries % SampleInterval == 0 && CanSample(members);
        bool isClaimed = isSample && FindAsserting(members) is not null;

        for (int i = 0; i < members.Length; i++)
        {
            members[i].Deliver();
        }

        if (isSample)
        {
            Judge(members, isClaimed, timestamp);
        }
    }

    /// <summary>Counts a sample for or against the line, and acts at the limit. Interrupt context.</summary>
    private void Judge(IPciLineMember[] members, bool isClaimed, long timestamp)
    {
        bool isFast = timestamp - _lastSample < SampleWindowSeconds * Stopwatch.Frequency;
        _lastSample = timestamp;

        IPciLineMember? asserting = FindAsserting(members);
        if (!isFast || (isClaimed && asserting is null))
        {
            _strikes = 0;
            return;
        }

        if (++_strikes < StrikeLimit)
        {
            return;
        }

        _strikes = 0;
        asserting?.Silence();
        StuckMember = asserting;
        IsReportPending = true;
        _onStuck(this);
    }

    /// <summary>The first member asserting the line, or null.</summary>
    private static IPciLineMember? FindAsserting(IPciLineMember[] members)
    {
        for (int i = 0; i < members.Length; i++)
        {
            if (members[i].IsAsserting)
            {
                return members[i];
            }
        }

        return null;
    }

    /// <summary>False when the line's one member cannot say whether it asserts it.</summary>
    private static bool CanSample(IPciLineMember[] members)
    {
        return members.Length != 0 && members[0].ReportsAssertion;
    }
}
