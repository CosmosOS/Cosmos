// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Input;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes.Elf;

/// <summary>Tests the independently represented external process outcomes.</summary>
[TestFixture]
public sealed class ExternalCommandResultTest
{
    /// <summary>Normal exit preserves output and status without a fault or budget count.</summary>
    [TestCase(0)]
    [TestCase(42)]
    [TestCase(255)]
    public void NormalExitHasIndependentOutputAndStatus(int code)
    {
        const string output = "PASS vmfault: text from the program\n";
        const string diagnostic = "legacy response";
        ExternalCommandResult result = ExternalCommandResult.Exited(code, output, diagnostic);
        Assert.That(result.Termination, Is.EqualTo(ExternalCommandTermination.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(code));
        Assert.That(result.Output, Is.EqualTo(output));
        Assert.That(result.Diagnostic, Is.EqualTo(diagnostic));
        Assert.That(result.FaultVector, Is.Null);
        Assert.That(result.InstructionSteps, Is.Null);
    }

    /// <summary>A verified exception has a vector but does not report a normal exit.</summary>
    [TestCase(6)]
    [TestCase(13)]
    [TestCase(14)]
    public void FaultIsNotNormalExit(int vector)
    {
        ExternalCommandResult result = ExternalCommandResult.Faulted(vector, "verified fault");
        Assert.That(result.Termination, Is.EqualTo(ExternalCommandTermination.Faulted));
        Assert.That(result.FaultVector, Is.EqualTo(vector));
        Assert.That(result.ExitCode, Is.Null);
        Assert.That(result.InstructionSteps, Is.Null);
        Assert.That(result.Output, Is.Empty);
    }

    /// <summary>Budget exhaustion reports only the verified instruction count.</summary>
    [TestCase(1)]
    [TestCase(16)]
    [TestCase(255)]
    public void BudgetIsNotNormalExit(int steps)
    {
        ExternalCommandResult result = ExternalCommandResult.BudgetExhausted(steps, "verified budget");
        Assert.That(result.Termination, Is.EqualTo(ExternalCommandTermination.InstructionBudgetExhausted));
        Assert.That(result.InstructionSteps, Is.EqualTo(steps));
        Assert.That(result.ExitCode, Is.Null);
        Assert.That(result.FaultVector, Is.Null);
        Assert.That(result.Output, Is.Empty);
    }

    /// <summary>Cancellation does not publish an exit code or fault.</summary>
    [Test]
    public void CancelledIsDistinctFromOtherOutcomes()
    {
        ExternalCommandResult result = ExternalCommandResult.Cancelled("cancelled");
        Assert.That(result.Termination, Is.EqualTo(ExternalCommandTermination.Cancelled));
        Assert.That(result.ExitCode, Is.Null);
        Assert.That(result.FaultVector, Is.Null);
        Assert.That(result.InstructionSteps, Is.Null);
        Assert.That(result.Output, Is.Empty);
        Assert.That(result.Diagnostic, Is.EqualTo("cancelled"));
    }

    /// <summary>Only Ctrl-C make events without Alt request cancellation.</summary>
    [TestCase(Key.C, ConsoleModifiers.Control, KeyEvent.KeyEventType.Make, true)]
    [TestCase(Key.C, ConsoleModifiers.Control | ConsoleModifiers.Shift, KeyEvent.KeyEventType.Make, true)]
    [TestCase(Key.C, ConsoleModifiers.Control | ConsoleModifiers.Alt, KeyEvent.KeyEventType.Make, false)]
    [TestCase(Key.C, (ConsoleModifiers)0, KeyEvent.KeyEventType.Make, false)]
    [TestCase(Key.C, ConsoleModifiers.Control, KeyEvent.KeyEventType.Break, false)]
    [TestCase(Key.A, ConsoleModifiers.Control, KeyEvent.KeyEventType.Make, false)]
    public void CancellationKeyRequiresCtrlC(Key key, ConsoleModifiers modifiers, KeyEvent.KeyEventType type, bool expected)
    {
        var input = new KeyEvent { Key = key, Modifiers = modifiers, Type = type };
        Assert.That(ForegroundCommandCancellation.IsCancelKey(input), Is.EqualTo(expected));
    }

    /// <summary>A failed launch or cleanup does not publish a process result.</summary>
    [Test]
    public void FailureHasNoPublishedProcessResult()
    {
        ExternalCommandResult result = ExternalCommandResult.Failed("FAIL external: cannot reclaim frames.");
        Assert.That(result.Termination, Is.EqualTo(ExternalCommandTermination.Failed));
        Assert.That(result.ExitCode, Is.Null);
        Assert.That(result.FaultVector, Is.Null);
        Assert.That(result.InstructionSteps, Is.Null);
        Assert.That(result.Output, Is.Empty);
        Assert.That(result.Diagnostic, Is.EqualTo("FAIL external: cannot reclaim frames."));
    }
}
