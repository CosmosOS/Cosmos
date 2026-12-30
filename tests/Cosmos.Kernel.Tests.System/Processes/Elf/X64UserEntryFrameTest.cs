// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Processes;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class X64UserEntryFrameTest
{
    private const ulong CodeRights = 0xA0FA00;
    private const ulong StackRights = 0xC0F200;
    private static UserProcessContext Context => new(UserProcessArchitecture.X64, 0x400100, 0x70001000);

    [Test]
    public void FrameMatchesIretPopOrderAndStartsWithoutInterruptsOrIopl()
    {
        Assert.That(X64UserEntryFrame.TryCreate(Context, 0x23, CodeRights, 0x1b, StackRights, out var frame), Is.True);
        ulong[] words = new ulong[5];
        Assert.That(frame.TryWrite(words), Is.True);
        Assert.That(words, Is.EqualTo(new ulong[] { 0x400100, 0x23, 2, 0x70001000, 0x1b }));
        Assert.That(frame.TryWrite(new ulong[4]), Is.False);
        Assert.That(frame.TryWrite(new ulong[6]), Is.False);
        Assert.That(default(X64UserEntryFrame).TryWrite(words), Is.False);
    }

    [TestCase(0x20UL, CodeRights)]
    [TestCase(0x27UL, CodeRights)]
    [TestCase(3UL, CodeRights)]
    [TestCase(0x23UL, 0xA09A00UL)]
    [TestCase(0x23UL, 0xC0FA00UL)]
    [TestCase(0x23UL, 0xA0FE00UL)]
    [TestCase(0x23UL, 0xA07A00UL)]
    [TestCase(0x10023UL, CodeRights)]
    public void RejectsInvalidCode(ulong selector, ulong rights) =>
        Assert.That(X64UserEntryFrame.TryCreate(Context, selector, rights, 0x1b, StackRights, out _), Is.False);

    [TestCase(0x18UL, StackRights)]
    [TestCase(0x1fUL, StackRights)]
    [TestCase(0x1bUL, 0xC0F000UL)]
    [TestCase(0x1bUL, 0xC0F600UL)]
    [TestCase(0x1bUL, 0xA0F200UL)]
    [TestCase(0x23UL, StackRights)]
    public void RejectsInvalidStack(ulong selector, ulong rights) =>
        Assert.That(X64UserEntryFrame.TryCreate(Context, 0x23, CodeRights, selector, rights, out _), Is.False);

    [TestCase(0UL, 0x70001000UL)]
    [TestCase(0x800000000000UL, 0x70001000UL)]
    [TestCase(0x400100UL, 0x800000000000UL)]
    [TestCase(0x400100UL, 0x70001008UL)]
    [TestCase(0x400100UL, 0UL)]
    public void RejectsInvalidAddresses(ulong rip, ulong rsp) =>
        Assert.That(X64UserEntryFrame.TryCreate(new UserProcessContext(UserProcessArchitecture.X64, rip, rsp),
            0x23, CodeRights, 0x1b, StackRights, out _), Is.False);

    [Test]
    public void RejectsArmContextAndAcceptsAccessedDescriptors()
    {
        Assert.That(X64UserEntryFrame.TryCreate(Context with { Architecture = UserProcessArchitecture.Arm64 },
            0x23, CodeRights, 0x1b, StackRights, out _), Is.False);
        Assert.That(X64UserEntryFrame.TryCreate(Context, 0x23, CodeRights | 0x100,
            0x1b, StackRights | 0x100, out _), Is.True);
    }

    [TestCase(0x28UL, 0x8B00UL, 103UL, true)]
    [TestCase(0x28UL, 0x8900UL, 103UL, false)]
    [TestCase(0x28UL, 0x8B00UL, 102UL, false)]
    [TestCase(0x2bUL, 0x8B00UL, 103UL, false)]
    [TestCase(0x2cUL, 0x8B00UL, 103UL, false)]
    [TestCase(0UL, 0x8B00UL, 103UL, false)]
    public void ChecksLoadedTssDescriptor(ulong selector, ulong rights, ulong limit, bool accepted) =>
        Assert.That(X64UserDescriptors.IsBusyTss(selector, rights, limit), Is.EqualTo(accepted));
}
