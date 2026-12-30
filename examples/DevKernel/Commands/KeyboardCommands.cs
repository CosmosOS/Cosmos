using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Input.Layouts;
using Cosmos.Kernel.System.Sessions;
using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>
/// Keyboard commands: showing and switching the layout the shell reads
/// keys through.
/// </summary>
internal static class KeyboardCommands
{
    /// <summary>Help section these commands are listed under.</summary>
    private const string Category = "Keyboard";

    /// <summary>Names accepted by <c>layout</c>, in the order <c>help</c> shows them.</summary>
    private const string LayoutNames = "us|fr|de|es|gb|tr|dvorak";

    /// <summary>Name of the layout the shell currently reads through; the manager boots with US.</summary>
    private static string s_current = "us";

    public static void Register(CommandShell shell)
    {
        shell.Register(
            Category,
            new ShellCommand
            {
                Name = "layout",
                Usage = $"layout [{LayoutNames}]",
                Description = "Show or switch the keyboard layout",
                MaxArgs = 1,
                Execute = static (context, args) =>
                {
                    if (args.Count == 0)
                    {
                        Terminal.InfoLine("Layout", s_current);
                        return;
                    }

                    SwitchLayout(args.GetLower(0));
                },
            },
            new ShellCommand
            {
                Name = "keydiag",
                Usage = "keydiag",
                Description = "Show decoded key names, characters and Num Lock (Esc exits)",
                Execute = static (context, args) => ShowKeyDiagnostics(),
            });
    }

    private static void ShowKeyDiagnostics()
    {
        if (!KeyboardManager.IsEnabled || SessionManager.Current is not { IsRemote: false })
        {
            Terminal.Error("Key diagnostics require a local keyboard session.");
            return;
        }

        Terminal.Info("Press navigation keys and toggle Num Lock. Esc returns to the shell.");
        while (true)
        {
            KeyEvent key = KeyboardManager.ReadKey();
            if (key.Key == Key.Escape)
            {
                return;
            }

            Terminal.Info($"{key.Key} char=U+{(int)key.KeyChar:X4} modifiers={key.Modifiers} NumLock={KeyboardManager.NumLock}");
        }
    }

    private static void SwitchLayout(string name)
    {
        KeyboardLayout? layout = name switch
        {
            "us" => new USStandardLayout(),
            "fr" => new FRStandardLayout(),
            "de" => new DEStandardLayout(),
            "es" => new ESStandardLayout(),
            "gb" => new GBStandardLayout(),
            "tr" => new TRStandardLayout(),
            "dvorak" => new USDvorakLayout(),
            _ => null,
        };

        if (layout is null)
        {
            Terminal.Error($"Unknown layout '{name}'. Expected one of: {LayoutNames}");
            return;
        }

        KeyboardManager.SetLayout(layout);
        s_current = name;
        Terminal.Success($"Keyboard layout set to {name}");
    }
}
