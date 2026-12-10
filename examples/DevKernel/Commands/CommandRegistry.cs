using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>Assembles the DevKernel shell command set.</summary>
internal static class CommandRegistry
{
    public static CommandShell CreateDefault()
    {
        CommandShell shell = new();
        SystemCommands.Register(shell);
        SessionCommands.Register(shell);
        AccessCommands.Register(shell);
        KeyboardCommands.Register(shell);
        MemoryCommands.Register(shell);
        SchedulerCommands.Register(shell);
        SmpCommands.Register(shell);
        DriverCommands.Register(shell);
        GraphicsCommands.Register(shell);
        NetworkCommands.Register(shell);
        FtpCommands.Register(shell);
        AudioCommands.Register(shell);
        DiskCommands.Register(shell);
        PartitionCommands.Register(shell);
        MountCommands.Register(shell);
        FsInfoCommands.Register(shell);
        UsersCommands.Register(shell);
        FileCommands.Register(shell);
        LuaCommands.Register(shell);
        TestCommands.Register(shell);
        return shell;
    }
}
