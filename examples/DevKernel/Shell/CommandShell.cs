using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using DevKernel.Commands;

namespace DevKernel.Shell;

/// <summary>
/// The command registry and dispatcher. Commands are matched by a linear scan
/// rather than a hash map: with a few dozen entries the scan is free, and it
/// keeps the shell off Dictionary string hashing in a deliberately minimal runtime.
/// </summary>
internal sealed class CommandShell
{
    private const int MinUsageColumnWidth = Terminal.LabelColumnWidth;
    private const int MaxUsageColumnWidth = 38;
    private const int HelpColumnGap = 2;
    private const string HelpIndent = "  ";
    private readonly List<ShellCommand> _commands = new();
    private int _usageColumnWidth = MinUsageColumnWidth;

    public IReadOnlyList<ShellCommand> Commands => _commands;

    public void Register(string category, params ShellCommand[] commands)
    {
        for (int i = 0; i < commands.Length; i++)
        {
            ShellCommand command = commands[i];
            command.Category = category;
            _commands.Add(command);
            int width = command.Usage.Length + HelpColumnGap;
            if (width > _usageColumnWidth && width <= MaxUsageColumnWidth)
            {
                _usageColumnWidth = width;
            }
        }
    }

    public bool TryResolve(string token, [NotNullWhen(true)] out ShellCommand? command)
    {
        for (int i = 0; i < _commands.Count; i++)
        {
            if (_commands[i].Matches(token))
            {
                command = _commands[i];
                return true;
            }
        }

        command = null;
        return false;
    }

    public void Execute(ShellContext context, string line)
    {
        string trimmed = line.Trim();
        string[] tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return;
        }

        string token = tokens[0].ToLowerInvariant();

        // The ordinary 'help' handler takes no arguments. Recognise this
        // deliberately separate help topic before ordinary arity validation.
        if (string.Equals(token, "help", StringComparison.Ordinal)
            && tokens.Length == 2
            && string.Equals(tokens[1], "tests", StringComparison.OrdinalIgnoreCase))
        {
            TestCommands.PrintHelp();
            return;
        }

        if (!TryResolve(token, out ShellCommand? command))
        {
            Terminal.Error($"\"{token}\" is not a command");
            Terminal.Info("Type 'help' for available commands.");
            return;
        }

        CommandArgs args = new(command, trimmed, tokens);
        if (args.Count < command.MinArgs || args.Count > command.MaxArgs)
        {
            PrintUsage(command);
            return;
        }

        command.Execute(context, args);
    }

    public static void PrintUsage(ShellCommand command)
    {
        Terminal.Error("Usage: " + command.Usage);
    }

    /// <summary>General help displays one Tests entry; the catalogue is 'help tests'.</summary>
    public void PrintHelp()
    {
        string category = string.Empty;
        for (int i = 0; i < _commands.Count; i++)
        {
            ShellCommand command = _commands[i];
            if (command.Category != category)
            {
                category = command.Category;
                if (i > 0)
                {
                    Console.WriteLine();
                }

                Terminal.Header(category + ":");
                if (string.Equals(category, "Tests", StringComparison.Ordinal))
                {
                    Console.WriteLine(HelpIndent + "help tests".PadRight(_usageColumnWidth)
                        + "List the kernel self-tests and how to run them");
                }
            }

            if (string.Equals(category, "Tests", StringComparison.Ordinal))
            {
                continue;
            }

            Console.Write(HelpIndent);
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(command.Usage.PadRight(_usageColumnWidth));
            Console.ResetColor();
            Console.WriteLine(command.Description);
        }
    }
}
