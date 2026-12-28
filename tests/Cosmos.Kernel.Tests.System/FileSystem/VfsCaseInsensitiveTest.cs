// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.FileSystem;

/// <summary>Pure VFS namespace checks use slash paths even on a Windows test host.</summary>
[TestFixture]
public class VfsCaseInsensitiveTest
{
    // These tests exercise only mount metadata, no driver or device operations.
    private static VfsMount Mount(string path, MountFlags flags = MountFlags.None) =>
        new("fat", "0", path, null!, null!, null, flags);

    [TestCase("/System", "/system", true)]
    [TestCase("/System", "/SYSTEM/Command/HELLO.ELF", true)]
    [TestCase("/System", "/systematic", false)]
    [TestCase("/System", "/systems/Command", false)]
    [TestCase("/System/Command", "/system/COMMAND/hello.elf", true)]
    [TestCase("/System/Command", "/system/Commands/hello.elf", false)]
    [TestCase("/", "/System", true)]
    public void MountCoverageIgnoresCaseOnlyOnSegmentBoundaries(string mount, string path, bool expected)
    {
        Assert.That(VfsManager.MountCovers(mount, path), Is.EqualTo(expected));
    }

    [TestCase("/System", "/sYsTeM", "")]
    [TestCase("/System", "/SYSTEM/Command/Hello.elf", "Command/Hello.elf")]
    [TestCase("/SYSTEM/Command", "/system/command/HELLO.ELF", "HELLO.ELF")]
    [TestCase("/System", "/systematic/Hello.elf", "systematic/Hello.elf")]
    [TestCase("/", "/System/Command", "System/Command")]
    public void PrefixRemovalRetainsRemainingSpelling(string mount, string path, string expected)
    {
        Assert.That(VfsManager.TrimMountPrefix(mount, path), Is.EqualTo(expected));
    }

    [Test]
    public void ExactMountIdentityRejectsCaseAliasesAndKeepsOriginalName()
    {
        VfsMount system = Mount("/System");
        VfsMount[] mounts = [system, Mount("/systematic")];
        Assert.That(VfsManager.FindExactMount(mounts, VfsManager.NormalizeMountPoint("/SYSTEM/")),
            Is.SameAs(system));
        Assert.That(VfsManager.FindExactMount(mounts, "/system/Command"), Is.Null);
        Assert.That(system.MountPoint, Is.EqualTo("/System"));
        Assert.That(VfsManager.NormalizeMountPoint("sYsTeM///"), Is.EqualTo("/sYsTeM"));
        Assert.That(VfsManager.NormalizeMountPoint("///"), Is.EqualTo("/"));
    }

    [Test]
    public void LongestMountWinsRegardlessOfCaseAndRetainsReadOnlyFlags()
    {
        VfsMount root = Mount("/");
        VfsMount system = Mount("/System");
        VfsMount command = Mount("/SYSTEM/Command", MountFlags.ReadOnly);
        VfsMount[] mounts = [command, root, system];
        Assert.That(VfsManager.FindMount(mounts, "/sYsTeM/cOmMaNd/hello.elf"), Is.SameAs(command));
        Assert.That(VfsManager.FindMount(mounts, "/system/command/hello.elf")!.IsReadOnly, Is.True);
        Assert.That(VfsManager.FindMount(mounts, "/SYSTEM/Commands/hello.elf"), Is.SameAs(system));
        Assert.That(VfsManager.FindMount(mounts, "/systematic"), Is.SameAs(root));
        Assert.That(VfsManager.FindMount(Array.Empty<VfsMount>(), "/system"), Is.Null);
    }

    [Test]
    public void VirtualRootDoesNotListCaseAliasesTwice()
    {
        VfsMount[] mounts = [Mount("/"), Mount("/System/Command"), Mount("/SYSTEM/Tools"), Mount("/Other")];
        Assert.That(VfsManager.GetVirtualRootEntries(mounts), Is.EqualTo(new[] { "System", "Other", "tmp" }));
    }

    [Test]
    public void TemporaryStorageIsCaseInsensitiveAtMountBoundary()
    {
        VfsMount[] mounts = [];
        VfsMount? temporary = VfsManager.FindMount(mounts, "/TMP/file");
        Assert.That(temporary, Is.Not.Null);
        Assert.That(temporary!.MountPoint, Is.EqualTo("/tmp"));
        Assert.That(VfsManager.FindMount(mounts, "/tmp"), Is.SameAs(temporary));
        Assert.That(VfsManager.FindMount(mounts, "/tmpfile"), Is.Null);
        Assert.That(VfsManager.IsMountPoint(mounts, "/TMP"), Is.True);
        Assert.That(VfsManager.IsMountPoint(mounts, "/tmp/file"), Is.False);
        Assert.That(VfsManager.GetVirtualRootEntries(mounts), Is.EqualTo(new[] { "tmp" }));
    }

    [Test]
    public void RealMountsHideTemporaryStorageAndRootListingDoesNotDuplicateIt()
    {
        VfsMount temporary = Mount("/TMP");
        VfsMount root = Mount("/");
        Assert.That(VfsManager.FindMount(new[] { temporary }, "/tmp/file"), Is.SameAs(temporary));
        Assert.That(VfsManager.FindMount(new[] { root }, "/tmp/file"), Is.SameAs(root));
        Assert.That(VfsManager.IsMountPoint(new[] { root }, "/tmp"), Is.False);
        Assert.That(VfsManager.IsMountPoint(new[] { temporary }, "/tmp"), Is.True);
        Assert.That(VfsManager.GetVirtualRootEntries(new[] { temporary }), Is.EqualTo(new[] { "TMP" }));
    }

    [TestCase("HELLO.ELF", "hello.elf", true)]
    [TestCase("Command", "cOmMaNd", true)]
    [TestCase("München", "MÜNCHEN", true)]
    [TestCase("Command", "Commands", false)]
    [TestCase("Hello.elf", "Hello.exe", false)]
    public void FatNameComparisonIsOrdinalIgnoreCase(string stored, string requested, bool expected)
    {
        Assert.That(FatDirectory.NameEqualsIgnoreCase(stored, requested), Is.EqualTo(expected));
    }
}
