// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class AddressSpaceLifetimeTest
{
    [Test]
    public void NeverActivatedRootCanBeReclaimedWithoutShootdown()
    {
        var lifetime = new AddressSpaceLifetime();
        Assert.That(lifetime.TryEnter(0, out _), Is.False);
        Assert.That(lifetime.RequestRetirement(), Is.Not.Zero);
        Assert.That(lifetime.TrySeal(), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.TryClaimReclamation(), Is.False);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
        Assert.That(lifetime.IsReclaimed, Is.True);
        Assert.That(lifetime.TryClaimReclamation(), Is.False);
    }

    [TestCase(1)]
    [TestCase(4)]
    [TestCase(8)]
    [TestCase(65)]
    public void AllParticipatingCpuIndicesMustExitAndAcknowledge(int cpuCount)
    {
        var lifetime = new AddressSpaceLifetime();
        Assert.That(lifetime.TryConfigureCpuTracking(cpuCount), Is.False);
        Assert.That(lifetime.TrySeal(), Is.True);
        Assert.That(lifetime.TryConfigureCpuTracking(cpuCount), Is.True);
        Assert.That(lifetime.TryConfigureCpuTracking(cpuCount), Is.False);
        var tickets = new ulong[cpuCount];
        for (int i = 0; i < cpuCount; i++)
        {
            Assert.That(lifetime.TryEnter(i, out tickets[i]), Is.True);
        }

        ulong generation = lifetime.RequestRetirement();
        Assert.That(lifetime.RequestRetirement(), Is.EqualTo(generation));
        Assert.That(lifetime.IsSealed, Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.False);

        for (int i = 0; i < cpuCount; i++)
        {
            Assert.That(lifetime.TryEnter(i, out _), Is.False);
            Assert.That(lifetime.NeedsInvalidation(i, generation), Is.False);
            Assert.That(lifetime.TryAcknowledgeInvalidation(i, generation), Is.False);
            Assert.That(lifetime.TryConfirmExit(i, tickets[i]), Is.True);
            Assert.That(lifetime.NeedsInvalidation(i, generation), Is.True);
            Assert.That(lifetime.TryClaimReclamation(), Is.False);
            Assert.That(lifetime.TryAcknowledgeInvalidation(i, generation), Is.True);
        }

        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
    }

    [Test]
    public void PriorCpuMembershipStillRequiresInvalidation()
    {
        var lifetime = new AddressSpaceLifetime();
        Assert.That(lifetime.TrySeal(), Is.True);
        Assert.That(lifetime.TryConfigureCpuTracking(8), Is.True);
        Assert.That(lifetime.TryEnter(7, out ulong ticket), Is.True);
        Assert.That(lifetime.TryConfirmExit(7, ticket), Is.True);
        ulong generation = lifetime.RequestRetirement();
        Assert.That(lifetime.NeedsInvalidation(0, generation), Is.False);
        Assert.That(lifetime.TryAcknowledgeInvalidation(0, generation), Is.False);
        Assert.That(lifetime.NeedsInvalidation(7, generation), Is.True);
        Assert.That(lifetime.TryClaimReclamation(), Is.False);
        Assert.That(lifetime.TryAcknowledgeInvalidation(7, generation), Is.True);
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
    }

    [Test]
    public void InvalidDuplicateAndStaleMessagesDoNotReleaseMembership()
    {
        var lifetime = new AddressSpaceLifetime();
        Assert.That(lifetime.TrySeal(), Is.True);
        Assert.That(lifetime.TryEnter(0, out _), Is.False);
        Assert.That(lifetime.TryConfigureCpuTracking(0), Is.False);
        Assert.That(lifetime.TryConfigureCpuTracking(2), Is.True);
        Assert.That(lifetime.TryEnter(-1, out _), Is.False);
        Assert.That(lifetime.TryEnter(2, out _), Is.False);
        Assert.That(lifetime.TryEnter(0, out ulong first), Is.True);
        Assert.That(lifetime.TryEnter(0, out _), Is.False);
        Assert.That(lifetime.TryConfirmExit(0, first), Is.True);
        Assert.That(lifetime.TryEnter(0, out ulong second), Is.True);
        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(lifetime.TryConfirmExit(0, first), Is.False);
        Assert.That(lifetime.TryConfirmExit(1, second), Is.False);
        Assert.That(lifetime.TryConfirmExit(0, 0), Is.False);
        ulong generation = lifetime.RequestRetirement();
        Assert.That(lifetime.TryAcknowledgeInvalidation(0, generation), Is.False);
        Assert.That(lifetime.TryConfirmExit(0, second), Is.True);
        Assert.That(lifetime.TryConfirmExit(0, second), Is.False);
        Assert.That(lifetime.TryAcknowledgeInvalidation(0, generation - 1), Is.False);
        Assert.That(lifetime.TryAcknowledgeInvalidation(0, generation + 1), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.False);
        Assert.That(lifetime.TryAcknowledgeInvalidation(0, generation), Is.True);
        Assert.That(lifetime.TryAcknowledgeInvalidation(0, generation), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
    }

    [Test]
    public void FailedReclamationCanBeRetriedButCannotReopen()
    {
        var lifetime = new AddressSpaceLifetime();
        Assert.That(lifetime.TrySeal(), Is.True);
        lifetime.RequestRetirement();
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(false), Is.True);
        Assert.That(lifetime.IsReclaimed, Is.False);
        Assert.That(lifetime.TrySeal(), Is.False);
        Assert.That(lifetime.TryConfigureCpuTracking(1), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
        Assert.That(lifetime.IsReclaimed, Is.True);
    }

    [Test]
    public void ConcurrentEnterAndRetireNeverReclaimsAnAdmittedCpu()
    {
        for (int round = 0; round < 32; round++)
        {
            var lifetime = new AddressSpaceLifetime();
            Assert.That(lifetime.TrySeal(), Is.True);
            Assert.That(lifetime.TryConfigureCpuTracking(1), Is.True);
            bool entered = false;
            ulong ticket = 0;
            ulong generation = 0;
            Parallel.Invoke(() => entered = lifetime.TryEnter(0, out ticket),
                () => generation = lifetime.RequestRetirement());

            if (entered)
            {
                Assert.That(lifetime.TryClaimReclamation(), Is.False);
                Assert.That(lifetime.TryConfirmExit(0, ticket), Is.True);
                Assert.That(lifetime.TryClaimReclamation(), Is.False);
                Assert.That(lifetime.TryAcknowledgeInvalidation(0, generation), Is.True);
            }
            Assert.That(lifetime.TryClaimReclamation(), Is.True);
            Assert.That(lifetime.FinishReclamation(true), Is.True);
        }
    }

    [Test]
    public void IrqMailboxRequiresIssuedRequestAndMatchingCpuBeforeDrain()
    {
        var lifetime = new AddressSpaceLifetime();
        Assert.That(lifetime.TrySeal(), Is.True);
        Assert.That(lifetime.TryConfigureCpuTracking(8), Is.True);
        Assert.That(lifetime.TryEnter(7, out ulong ticket), Is.True);
        ulong generation = lifetime.RequestRetirement();
        Assert.That(lifetime.TryGetInvalidationRequest(7, generation, out _), Is.False);
        Assert.That(lifetime.TryConfirmExit(7, ticket), Is.True);
        Assert.That(lifetime.TryGetInvalidationRequest(7, generation + 1, out _), Is.False);
        Assert.That(lifetime.TryGetInvalidationRequest(0, generation, out _), Is.False);
        Assert.That(lifetime.TryGetInvalidationRequest(7, generation, out var request), Is.True);
        Assert.That(request.TryCompleteAfterFlush(0), Is.False);
        Assert.That(lifetime.TryDrainInvalidation(7, generation), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.False);
        Assert.That(request.TryCompleteAfterFlush(7), Is.True);
        Assert.That(request.TryCompleteAfterFlush(7), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.False);
        Assert.That(lifetime.TryDrainInvalidation(7, generation + 1), Is.False);
        Assert.That(lifetime.TryDrainInvalidation(7, generation), Is.True);
        Assert.That(lifetime.TryDrainInvalidation(7, generation), Is.False);
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
    }

    [Test]
    public void ConcurrentIrqCompletionsRemainRootBound()
    {
        var lifetime = new AddressSpaceLifetime();
        var other = new AddressSpaceLifetime();
        foreach (var root in new[] { lifetime, other })
        {
            Assert.That(root.TrySeal(), Is.True);
            Assert.That(root.TryConfigureCpuTracking(65), Is.True);
            Assert.That(root.TryEnter(64, out ulong ticket), Is.True);
            Assert.That(root.TryConfirmExit(64, ticket), Is.True);
            root.RequestRetirement();
        }
        ulong generation = lifetime.RequestRetirement();
        Assert.That(lifetime.TryGetInvalidationRequest(64, generation, out var request), Is.True);
        Assert.That(other.TryGetInvalidationRequest(64, generation, out var otherRequest), Is.True);
        int completions = 0;
        Parallel.For(0, 32, _ =>
        {
            if (request.TryCompleteAfterFlush(64))
            {
                Interlocked.Increment(ref completions);
            }
        });
        Assert.That(completions, Is.EqualTo(1));
        Assert.That(lifetime.TryDrainInvalidation(64, generation), Is.True);
        Assert.That(other.TryDrainInvalidation(64, generation), Is.False);
        Assert.That(other.TryClaimReclamation(), Is.False);
        Assert.That(otherRequest.TryCompleteAfterFlush(64), Is.True);
        Assert.That(other.TryDrainInvalidation(64, generation), Is.True);
        Assert.That(lifetime.TryClaimReclamation(), Is.True);
        Assert.That(other.TryClaimReclamation(), Is.True);
        Assert.That(lifetime.FinishReclamation(true), Is.True);
        Assert.That(other.FinishReclamation(true), Is.True);
    }

    [Test]
    public void ConcurrentReclaimersCannotBothAcquireTheClaim()
    {
        var lifetime = new AddressSpaceLifetime();
        lifetime.RequestRetirement();
        int winners = 0;
        Parallel.For(0, 32, _ =>
        {
            if (lifetime.TryClaimReclamation())
            {
                Interlocked.Increment(ref winners);
            }
        });
        Assert.That(winners, Is.EqualTo(1));
        Assert.That(lifetime.FinishReclamation(true), Is.True);
    }
}
