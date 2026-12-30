// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.Sessions;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Sessions;

[TestFixture]
public class CommandHistoryTest
{
    [Test]
    public void RecallRestoresDraftAndDoesNotChangeStoredCommands()
    {
        CommandHistory history = new();
        history.Record("help");
        history.Record("mounts");
        history.Begin();

        Assert.That(history.Previous("ls"), Is.EqualTo("mounts"));
        Assert.That(history.Previous("edited"), Is.EqualTo("help"));
        Assert.That(history.Previous(""), Is.Null);
        Assert.That(history.Next(), Is.EqualTo("mounts"));
        Assert.That(history.Next(), Is.EqualTo("ls"));
        Assert.That(history.Next(), Is.Null);
    }

    [Test]
    public void HistoryIsBoundedAndIgnoresBlankAndAdjacentDuplicateEntries()
    {
        CommandHistory history = new();
        for (int i = 0; i < CommandHistory.Capacity + 1; i++)
        {
            history.Record($"command{i}");
        }

        history.Record($"command{CommandHistory.Capacity}");
        history.Record("   ");
        history.Begin();
        for (int i = CommandHistory.Capacity; i > 0; i--)
        {
            Assert.That(history.Previous(""), Is.EqualTo($"command{i}"));
        }

        Assert.That(history.Previous(""), Is.Null);
        CommandHistory otherSession = new();
        otherSession.Begin();
        Assert.That(otherSession.Previous(""), Is.Null);
    }
}
