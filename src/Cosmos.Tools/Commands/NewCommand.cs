using System.ComponentModel;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Cosmos.Tools.Commands;

public class NewSettings : CommandSettings
{
    [CommandArgument(0, "<name>")]
    [Description("Name of the new kernel project")]
    public string Name { get; set; } = string.Empty;

    [CommandOption("-o|--output")]
    [Description("Output directory (defaults to current directory)")]
    public string? Output { get; set; }

    [CommandOption("-l|--language")]
    [Description("Language of the kernel project (csharp, vb)")]
    [DefaultValue("csharp")]
    public string Language { get; set; } = "csharp";

    [CommandOption("-f|--framework")]
    [Description("The .NET the kernel targets (net11.0, net10.0); when omitted, net11.0, or net10.0 with a .NET SDK older than 11")]
    public string? Framework { get; set; }

    [CommandOption("-t|--template")]
    [Description("What the kernel starts with (shell: a small command prompt, blank: empty methods)")]
    [DefaultValue("shell")]
    public string Template { get; set; } = "shell";

    public override ValidationResult Validate()
    {
        if (NewCommand.TemplateFor(Language) is null)
        {
            return ValidationResult.Error($"Unknown language '{Language}': use csharp or vb.");
        }

        if (Framework is not null && !NewCommand.s_frameworks.Contains(Framework))
        {
            return ValidationResult.Error($"Unknown framework '{Framework}': use {string.Join(" or ", NewCommand.s_frameworks)}.");
        }

        if (!NewCommand.s_templates.Contains(Template))
        {
            return ValidationResult.Error($"Unknown template '{Template}': use {string.Join(" or ", NewCommand.s_templates)}.");
        }

        return ValidationResult.Success();
    }

    /*
    [CommandOption("-a|--arch")]
    [Description("Target architecture (x64, arm64)")]
    [DefaultValue("x64")]
    public string Arch { get; set; } = "x64";

    [CommandOption("-g|--graphics")]
    [Description("Include graphics support")]
    [DefaultValue(true)]
    public bool Graphics { get; set; } = true;
    */
}

public class NewCommand : AsyncCommand<NewSettings>
{
    /// <summary>The target frameworks the kernel templates take, as their <c>--framework</c> names them.</summary>
    internal static readonly string[] s_frameworks = ["net11.0", "net10.0"];

    /// <summary>The starting points <c>-t</c> takes: the sample shell, or a kernel whose methods are empty.</summary>
    internal static readonly string[] s_templates = ["shell", "blank"];

    /// <summary>
    /// The <c>dotnet new</c> template that creates a kernel in
    /// <paramref name="language"/>, or null for a language Cosmos has no
    /// template for.
    /// </summary>
    /// <param name="language"><c>csharp</c> or <c>vb</c>, in any case.</param>
    internal static string? TemplateFor(string language)
    {
        return language.ToLowerInvariant() switch
        {
            "csharp" => "cosmos-kernel-csharp",
            "vb" => "cosmos-kernel-vb",
            _ => null,
        };
    }

    /// <summary>
    /// The <c>dotnet new</c> that creates the kernel <paramref name="name"/>
    /// from <paramref name="template"/> in <paramref name="outputDir"/>, for
    /// <paramref name="framework"/> when one is given, and with empty methods
    /// when <paramref name="blank"/> is set. The arguments reach the process as
    /// a list, not as one joined string, so a path that holds a space stays one
    /// argument.
    /// </summary>
    internal static ProcessStartInfo CreateStartInfo(string template, string name, string outputDir, string? framework = null, bool blank = false)
    {
        List<string> args =
        [
            "new", template,
            "-n", name,
            "-o", outputDir
            /*
            "--TargetArch", settings.Arch,
            "--EnableGraphics", settings.Graphics.ToString().ToLower()
            */
        ];
        if (framework is not null)
        {
            args.Add("--framework");
            args.Add(framework);
        }

        if (blank)
        {
            args.Add("--blank");
        }

        return new ProcessStartInfo("dotnet", args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
    }

    public override async Task<int> ExecuteAsync(CommandContext context, NewSettings settings)
    {
        string template = TemplateFor(settings.Language)
            ?? throw new InvalidOperationException($"No template for language '{settings.Language}'");

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("  [bold]Creating Cosmos Kernel Project[/]");
        AnsiConsole.WriteLine("  " + new string('-', 50));
        AnsiConsole.MarkupLine($"  Name: [blue]{settings.Name}[/]");
        AnsiConsole.MarkupLine($"  Language: [blue]{settings.Language.ToLowerInvariant()}[/]");
        if (settings.Framework is not null)
        {
            AnsiConsole.MarkupLine($"  Framework: [blue]{settings.Framework}[/]");
        }
        AnsiConsole.MarkupLine($"  Template: [blue]{settings.Template}[/]");
        // AnsiConsole.MarkupLine($"  Architecture: [blue]{settings.Arch}[/]");
        // AnsiConsole.MarkupLine($"  Graphics: [blue]{(settings.Graphics ? "Yes" : "No")}[/]");
        AnsiConsole.WriteLine("  " + new string('-', 50));
        AnsiConsole.WriteLine();

        string outputDir = settings.Output ?? Path.Combine(Directory.GetCurrentDirectory(), settings.Name);
        ProcessStartInfo psi = CreateStartInfo(template, settings.Name, outputDir, settings.Framework, settings.Template == "blank");

        AnsiConsole.MarkupLine($"  [dim]Running: dotnet {string.Join(" ", psi.ArgumentList)}[/]");
        AnsiConsole.WriteLine();

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
            {
                AnsiConsole.MarkupLine("  [red]Failed to start dotnet[/]");
                return 1;
            }

            string outputText = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (!string.IsNullOrWhiteSpace(outputText))
            {
                foreach (string line in outputText.Split('\n'))
                {
                    AnsiConsole.WriteLine($"  {line}");
                }
            }

            if (process.ExitCode != 0)
            {
                AnsiConsole.MarkupLine($"  [red]Failed to create project: {Markup.Escape(error)}[/]");
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("  If the template is not found, install it with:");
                AnsiConsole.MarkupLine("    [blue]dotnet new install Cosmos.Build.Templates[/]");
                return 1;
            }

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("  [green]Project created successfully![/]");
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine("  Next steps:");
            AnsiConsole.MarkupLine($"    [blue]cd {settings.Name}[/]");
            AnsiConsole.MarkupLine("    [blue]cosmos build[/]");
            AnsiConsole.WriteLine();

            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"  [red]Error: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }
    }
}
