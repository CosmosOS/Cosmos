// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Processes;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

[TestFixture]
public class X64BootUserDescriptorsTest
{
    private const ulong Gdt = 0xFFFF800012340000;
    private const ulong Tss = Gdt + 4096;
    private const ulong Stack = Gdt + 8192;
    private const ulong Top = Stack + X64BootUserDescriptors.StackBytes;

    [Test]
    public void AppendsUserSegmentsAndTssToObservedBootTable()
    {
        Assert.That(X64BootUserDescriptors.TryCreate(0x47, 0x28, 0x30, 0x38,
            Gdt, Tss, Stack, Top, out var plan), Is.True);
        Assert.That(plan.OldBytes, Is.EqualTo(0x48UL));
        Assert.That(plan.DataSelector, Is.EqualTo(0x4BUL));
        Assert.That(plan.CodeSelector, Is.EqualTo(0x53UL));
        Assert.That(plan.TssSelector, Is.EqualTo(0x58UL));
        Assert.That(plan.NewLimit, Is.EqualTo(0x67UL));

        ulong[] words = new ulong[8];
        Assert.That(plan.TryWrite(words), Is.True);
        Assert.That(words, Is.EqualTo(new ulong[] { 0x48, X64BootUserDescriptors.UserData,
            X64BootUserDescriptors.UserCode, plan.TssLow, plan.TssHigh, 0x58, 0x67, Top }));
        ulong decodedBase = ((plan.TssLow >> 16) & 0xFFFFFF) |
            ((plan.TssLow >> 32) & 0xFF000000) | (plan.TssHigh << 32);
        Assert.That(decodedBase, Is.EqualTo(Tss));
        Assert.That(plan.TssLow & 0xFFFF, Is.EqualTo(103UL));
        Assert.That((plan.TssLow >> 40) & 0xFF, Is.EqualTo(0x89UL));
        Assert.That((plan.TssLow >> 48) & 0xFF, Is.Zero);
        Assert.That(plan.TssHigh >> 32, Is.Zero);
        Assert.That(X64UserDescriptors.IsUserCode(plan.CodeSelector,
            (X64BootUserDescriptors.UserCode >> 32) & 0xF0FF00), Is.True);
        Assert.That(X64UserDescriptors.IsUserStack(plan.DataSelector,
            (X64BootUserDescriptors.UserData >> 32) & 0xF0FF00), Is.True);
        Assert.That(plan.TryWrite(new ulong[7]), Is.False);
        Assert.That(default(X64BootUserDescriptors).TryWrite(words), Is.False);
    }

    [Test]
    public void AcceptsLargestGdtThatLeavesSpaceForAppend()
    {
        Assert.That(X64BootUserDescriptors.TryCreate(4063, 0x28, 0x30, 0x38,
            Gdt, Tss, Stack, Top, out var plan), Is.True);
        Assert.That(plan.NewLimit, Is.EqualTo(4095UL));
    }

    [TestCase(0x46UL, 0x28UL, 0x30UL, 0x38UL)]
    [TestCase(0x3fUL, 0x28UL, 0x30UL, 0x38UL)]
    [TestCase(4095UL, 0x28UL, 0x30UL, 0x38UL)]
    [TestCase(ulong.MaxValue, 0x28UL, 0x30UL, 0x38UL)]
    [TestCase(0x47UL, 0x2bUL, 0x30UL, 0x38UL)]
    [TestCase(0x47UL, 0x28UL, 0x34UL, 0x38UL)]
    [TestCase(0x47UL, 0x28UL, 0x30UL, 0x40UL)]
    [TestCase(0x47UL, 0x28UL, 0x28UL, 0x38UL)]
    [TestCase(0x47UL, 0x28UL, 0x38UL, 0x38UL)]
    [TestCase(0x47UL, 0x28UL, 0x40UL, 0x38UL)]
    public void RejectsInvalidOldLayout(ulong limit, ulong cs, ulong ss, ulong tr) =>
        Assert.That(X64BootUserDescriptors.TryCreate(limit, cs, ss, tr,
            Gdt, Tss, Stack, Top, out _), Is.False);

    [TestCase(0x1000UL, Tss, Stack, Top)]
    [TestCase(Gdt + 1, Tss, Stack, Top)]
    [TestCase(Gdt, Tss + 1, Stack, Top)]
    [TestCase(Gdt, Gdt, Stack, Top)]
    [TestCase(Gdt, Stack, Stack, Top)]
    [TestCase(Gdt, Tss, Gdt, Gdt + 16384)]
    [TestCase(Gdt, Tss, Stack + 1, Top + 1)]
    [TestCase(Gdt, Tss, Stack, Top - 16)]
    [TestCase(Gdt, Tss, 0xFFFFFFFFFFFFF000UL, 0x3000UL)]
    public void RejectsInvalidPermanentStorage(ulong gdt, ulong tss, ulong stack, ulong top) =>
        Assert.That(X64BootUserDescriptors.TryCreate(0x47, 0x28, 0x30, 0x38,
            gdt, tss, stack, top, out _), Is.False);
}
