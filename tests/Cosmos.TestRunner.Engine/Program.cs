using System;
using System.IO;
using System.Threading.Tasks;
using Cosmos.TestRunner.Engine;

namespace Cosmos.TestRunner.Engine;

class Program
{
    static async Task<int> Main(string[] args)
    {
        Console.WriteLine("Cosmos Test Runner Engine");
        Console.WriteLine("=========================\n");

        if (args.Length < 1)
        {
            Console.WriteLine("Usage: Cosmos.TestRunner.Engine <kernel-project-path> [architecture] [timeout] [xml-output] [mode] [--coverage] [--framework=<tfm>]");
            Console.WriteLine("  kernel-project-path: Path to test kernel project directory");
            Console.WriteLine("  architecture: x64 or arm64 (default: x64)");
            Console.WriteLine("  timeout: Timeout in seconds (default: 30)");
            Console.WriteLine("  xml-output: Optional path for JUnit XML output (use '-' to skip)");
            Console.WriteLine("  mode: ci or dev (default: ci)");
            Console.WriteLine("        ci  = headless, automated, fast");
            Console.WriteLine("        dev = visual display, interactive, debugging");
            Console.WriteLine("  --coverage: Enable code coverage instrumentation");
            Console.WriteLine("  --framework=<tfm>: Build the kernel for net10.0 or net11.0 (default: the project's own)");
            Console.WriteLine("\nExamples:");
            Console.WriteLine("  Cosmos.TestRunner.Engine tests/Kernels/Cosmos.Kernel.Tests.HelloWorld x64 30");
            Console.WriteLine("  Cosmos.TestRunner.Engine tests/Kernels/Cosmos.Kernel.Tests.HelloWorld x64 30 results.xml ci --coverage");
            return 1;
        }

        // Check for --coverage flag anywhere in args
        bool coverageEnabled = args.Any(a => a == "--coverage");
        const string FrameworkOption = "--framework=";
        string? targetFramework = args.LastOrDefault(a => a.StartsWith(FrameworkOption))?[FrameworkOption.Length..];
        var positionalArgs = args.Where(a => !a.StartsWith("--")).ToArray();

        string kernelPath = positionalArgs[0];
        string architecture = positionalArgs.Length > 1 ? positionalArgs[1] : "x64";
        int timeout = positionalArgs.Length > 2 ? int.Parse(positionalArgs[2]) : 30;
        string xmlOutput = positionalArgs.Length > 3 && positionalArgs[3] != "-" ? positionalArgs[3] : string.Empty;
        string modeStr = positionalArgs.Length > 4 ? positionalArgs[4] : "ci";

        TestRunnerMode mode = modeStr.ToLowerInvariant() switch
        {
            "dev" => TestRunnerMode.Dev,
            "ci" => TestRunnerMode.CI,
            _ => TestRunnerMode.CI
        };

        // Resolve to absolute path
        if (!Path.IsPathRooted(kernelPath))
        {
            kernelPath = Path.GetFullPath(kernelPath);
        }

        var config = new TestConfiguration
        {
            KernelProjectPath = kernelPath,
            Architecture = architecture,
            TimeoutSeconds = timeout,
            KeepBuildArtifacts = true, // Keep artifacts for debugging
            XmlOutputPath = xmlOutput,
            Mode = mode,
            CoverageEnabled = coverageEnabled,
            TargetFramework = string.IsNullOrEmpty(targetFramework) ? null : targetFramework
        };

        if (coverageEnabled)
        {
            Console.WriteLine("📊 Code coverage instrumentation enabled");
        }

        Console.WriteLine($"Mode: {mode}");
        if (config.TargetFramework is not null)
        {
            Console.WriteLine($"Target framework: {config.TargetFramework}");
        }
        if (mode == TestRunnerMode.Dev)
        {
            Console.WriteLine("⚠️  Dev mode: QEMU display window will open");
        }

        var engine = new Engine(config);

        try
        {
            var results = await engine.ExecuteAsync();

            // Output handlers have already displayed results
            // Just save UART log and return exit code

            // Save UART log
            if (!string.IsNullOrEmpty(results.UartLog))
            {
                string uartLogFile = "uart-output.log";
                await File.WriteAllTextAsync(uartLogFile, results.UartLog);
                Console.WriteLine($"\nUART log saved to: {uartLogFile}");
            }

            return results.AllTestsPassed ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\n❌ FATAL ERROR: {ex.Message}");
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
    }
}
