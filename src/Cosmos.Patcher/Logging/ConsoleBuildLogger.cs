using System.Runtime.CompilerServices;

namespace Cosmos.Patcher.Logging;

public sealed class ConsoleBuildLogger : IBuildLogger
{
    public void Info(string message, [CallerMemberName] string caller = "") => Console.WriteLine($"[{caller}] {message}");
    public void Warn(string message, [CallerMemberName] string caller = "") => Console.WriteLine($"[WARN] [{caller}] {message}");
    public void Error(string message, [CallerMemberName] string caller = "") => Console.WriteLine($"[ERROR] [{caller}] {message}");
    public void Error(Exception exception, [CallerMemberName] string caller = "") => Console.WriteLine($"[ERROR] [{caller}] {exception}");
    // Build-time IL dumps can span hundreds of thousands of lines. They are
    // useful for a diagnostic review, but should never flood the build console.
    // Each patcher process writes its own file to avoid interleaved writes from
    // parallel MSBuild tasks. BuildCosmos-Windows.ps1 merges those files at the
    // end of a build into Logs/BuildDebugOutput.txt.
    private static readonly object DebugSync = new();
    private static StreamWriter? DebugWriter;

    public void Debug(string message, [CallerMemberName] string caller = "")
    {
        lock (DebugSync)
        {
            DebugWriter ??= OpenDebugWriter();
            DebugWriter.WriteLine($"[DEBUG] [{caller}] {message}");
        }
    }

    private static StreamWriter OpenDebugWriter()
    {
        string? logDirectory = Environment.GetEnvironmentVariable("COSMOS_PATCHER_DEBUG_DIR");
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            logDirectory = Path.Combine(Environment.CurrentDirectory, "Logs", "PatcherDebug");
        }

        Directory.CreateDirectory(logDirectory);
        string logFile = Path.Combine(logDirectory, $"Patcher-{Environment.ProcessId}.log");
        // AutoFlush preserves the trace if patching fails before normal exit.
        return new StreamWriter(
            new FileStream(logFile, FileMode.Append, FileAccess.Write, FileShare.Read,
                bufferSize: 64 * 1024))
        {
            AutoFlush = true
        };
    }
}

