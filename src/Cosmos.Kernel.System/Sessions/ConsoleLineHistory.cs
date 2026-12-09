// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Sessions;

/// <summary>
/// Enables Up/Down command recall for the current console's line editor.
/// Disabled by default: consumers that read passwords or arbitrary data do
/// not retain input in the console's history unless they opt in.
/// </summary>
public static class ConsoleLineHistory
{
    /// <summary>Enables shell history only for the calling thread's console session.</summary>
    public static void EnableForCurrentSession()
    {
        if (SessionManager.Current is { } session)
        {
            session.IsCommandHistoryEnabled = true;
        }
    }

    /// <summary>Stops recording further input in the calling session.</summary>
    public static void DisableForCurrentSession()
    {
        if (SessionManager.Current is { } session)
        {
            session.IsCommandHistoryEnabled = false;
        }
    }
}
