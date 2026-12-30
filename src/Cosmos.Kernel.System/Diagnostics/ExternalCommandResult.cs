// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>The outcome of a synchronous, bounded external command launch.</summary>
public enum ExternalCommandTermination
{
    /// <summary>Launch, verification or cleanup failed; no process result was published.</summary>
    Failed = 0,
    /// <summary>The process exited normally, including a nonzero exit status.</summary>
    Exited = 1,
    /// <summary>A verified processor exception terminated the process.</summary>
    Faulted = 2,
    /// <summary>The verified instruction limit was reached without a normal exit.</summary>
    InstructionBudgetExhausted = 3,
    /// <summary>The foreground workload stopped at a verified cancellation checkpoint.</summary>
    Cancelled = 4
}

/// <summary>
/// A verified external command result. An exit status, processor exception or
/// exhausted budget is published only after kernel state restoration and
/// successful address-space retirement. Failure exposes no user output.
/// </summary>
public sealed class ExternalCommandResult
{
    private ExternalCommandResult(ExternalCommandTermination termination, int? exitCode,
        int? faultVector, int? instructionSteps, string output, string diagnostic)
    {
        Termination = termination;
        ExitCode = exitCode;
        FaultVector = faultVector;
        InstructionSteps = instructionSteps;
        Output = output;
        Diagnostic = diagnostic;
    }

    /// <summary>The mutually exclusive termination category of this launch.</summary>
    public ExternalCommandTermination Termination { get; }
    /// <summary>The normal process exit status, or null for any other termination.</summary>
    public int? ExitCode { get; }
    /// <summary>The verified processor exception vector, or null if no fault was reported.</summary>
    public int? FaultVector { get; }
    /// <summary>The verified instruction count on budget exhaustion, or null otherwise.</summary>
    public int? InstructionSteps { get; }
    /// <summary>Verified user output, without diagnostic headers or exit status.</summary>
    public string Output { get; }
    /// <summary>Original diagnostic response, retained for compatibility and troubleshooting.</summary>
    public string Diagnostic { get; }

    internal static ExternalCommandResult Failed(string diagnostic) =>
        new(ExternalCommandTermination.Failed, null, null, null, string.Empty, diagnostic);

    internal static ExternalCommandResult Exited(int code, string output, string diagnostic) =>
        new(ExternalCommandTermination.Exited, code, null, null, output, diagnostic);

    internal static ExternalCommandResult Faulted(int vector, string diagnostic) =>
        new(ExternalCommandTermination.Faulted, null, vector, null, string.Empty, diagnostic);

    internal static ExternalCommandResult Cancelled(string diagnostic) =>
        new(ExternalCommandTermination.Cancelled, null, null, null, string.Empty, diagnostic);

    internal static ExternalCommandResult BudgetExhausted(int steps, string diagnostic) =>
        new(ExternalCommandTermination.InstructionBudgetExhausted, null, null, steps, string.Empty, diagnostic);
}
