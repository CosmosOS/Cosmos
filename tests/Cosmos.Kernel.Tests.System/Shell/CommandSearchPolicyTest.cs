// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Text;
using DevKernel.Shell;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Shell;

[TestFixture]
public class CommandSearchPolicyTest
{
    [Test]
    public void SeededPathAndOrderedDirectories()
    {
        Assert.That(CommandSearchPolicy.TryParse("/System/Command\r\n"u8, out string[] seeded), Is.True);
        Assert.That(seeded, Is.EqualTo(new[] { "/System/Command" }));
        Assert.That(CommandSearchPolicy.TryParse(
            "# command locations\r\n /System/Tools \r\n/System/Command\n/System/tools\n"u8,
            out string[] ordered), Is.True);
        Assert.That(ordered, Is.EqualTo(new[] { "/System/Tools", "/System/Command" }));
    }

    [Test]
    public void MixedCaseSystemPrefixIsAcceptedAndRetainsSpelling()
    {
        Assert.That(CommandSearchPolicy.TryParse("/sYsTeM/CoMmAnD\r\n/System/COMMAND"u8,
            out string[] directories), Is.True);
        Assert.That(directories, Is.EqualTo(new[] { "/sYsTeM/CoMmAnD" }));
    }

    [TestCase("")]
    [TestCase("# comment only")]
    [TestCase("Command")]
    [TestCase("/mnt/Command")]
    [TestCase("/System")]
    [TestCase("/System/")]
    [TestCase("/System/../Command")]
    [TestCase("/System/Command/..")]
    [TestCase("/System//Command")]
    [TestCase("/System/Command/")]
    [TestCase("/System/Command\n/mnt/Tools")]
    [TestCase("/System/Bad Name")]
    [TestCase("/System/Bad\0Name")]
    [TestCase("/System/é")]
    [TestCase("/System/A\r/System/B")]
    public void InvalidConfigFailsClosed(string input)
    {
        Assert.That(CommandSearchPolicy.TryParse(Encoding.UTF8.GetBytes(input), out string[] paths), Is.False);
        Assert.That(paths, Is.Empty);
    }

    [Test]
    public void BoundsAreEnforced()
    {
        string eight = string.Join("\n", Enumerable.Range(0, 8).Select(i => $"/System/D{i}"));
        Assert.That(CommandSearchPolicy.TryParse(Encoding.ASCII.GetBytes(eight), out string[] paths), Is.True);
        Assert.That(paths, Has.Length.EqualTo(8));
        Assert.That(CommandSearchPolicy.TryParse(Encoding.ASCII.GetBytes(eight + "\n/System/D8"), out _), Is.False);
        Assert.That(CommandSearchPolicy.TryParse(new byte[4097], out _), Is.False);
    }

    [TestCase("hello", "hello.elf")]
    [TestCase("HELLO.ELF", "HELLO.elf")]
    [TestCase("cmd-1", "cmd-1.elf")]
    [TestCase("abc_def", "abc_def.elf")]
    public void BareNamesAndElfExtension(string token, string expected)
    {
        Assert.That(CommandSearchPolicy.TryGetFileName(token, out string name), Is.True);
        Assert.That(name, Is.EqualTo(expected));
    }

    [TestCase("")]
    [TestCase(".elf")]
    [TestCase("hello.exe")]
    [TestCase("hello.elf.elf")]
    [TestCase("../hello")]
    [TestCase("/System/Command/hello")]
    [TestCase("hello/other")]
    [TestCase("hello\\other")]
    [TestCase("hello world")]
    [TestCase("hello\0")]
    public void RejectNonCommandNames(string token)
    {
        Assert.That(CommandSearchPolicy.TryGetFileName(token, out string name), Is.False);
        Assert.That(name, Is.Empty);
    }
}
