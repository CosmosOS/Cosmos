using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>Shows the access level assigned by the DevKernel's trusted shell bootstrap.</summary>
internal static class AccessCommands
{
    public static void Register(CommandShell shell)
    {
        shell.Register("Sessions", new ShellCommand
        {
            Name = "whoami",
            Usage = "whoami",
            Description = "Show this session's permission level",
            Execute = static (context, args) => Terminal.Info(
                context.IsAdministrator ? "Administrator (local development console)" : "User"),
        });
    }
}
