using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// Shared fixture for build cache tests.
/// Resolves paths and provides build/marker helpers.
/// </summary>
public class BuildFixture
{
    private const string Arch = "x64";
    private const string Rid = "linux-x64";
    private const string Define = "ARCH_X64";

    // Sourced from $(VersionPrefix) at build time via [AssemblyMetadata("CosmosVersion", ...)]
    // injected by Cosmos.Tests.BuildCache.csproj. Single source of truth = Directory.Build.props.
    private static readonly string CosmosVersion = typeof(BuildFixture).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .First(a => a.Key == "CosmosVersion").Value!;

    // The name the kernel templates carry, which `dotnet new` replaces with the project's.
    private const string TemplateKernelName = "KernelName";

    // Where `dotnet tool install -g` puts cosmos and cosmos.patcher.
    private static readonly string s_toolsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools");

    // How long a build and its output may take before its test fails.
    private static readonly TimeSpan s_buildTimeout = TimeSpan.FromMinutes(5);

    // What `dotnet test` hands down to the processes a test starts: the MSBuild
    // paths of its own SDK, and a switch that makes the processes MSBuild
    // starts share the build's output. A build that carries them keeps its
    // output open as long as one of those processes lives, and mixes two SDKs
    // when it selects another one than the test run's. A build from a terminal
    // has none of them.
    private static readonly string[] s_testRunVariables =
    [
        "MSBuildSDKsPath",
        "MSBuildExtensionsPath",
        "MSBUILDENSURESTDOUTFORTASKPROCESSES"
    ];

    public string RootDir { get; }

    /// <summary>The folder NuGet installs the packages of a build into.</summary>
    public string PackagesDir { get; }

    public string ObjDir { get; }
    public string OutputDir { get; }
    public string ElfFile { get; }
    public string IsoFile { get; }
    public string PatcherHashFile { get; }
    public string IlcHashFile { get; }
    public string LinkHashFile { get; }
    public string IsoHashFile { get; }
    public string IlcOutput { get; }
    public string AsmObjDir { get; }
    public string CObjDir { get; }

    /// <summary>The folder the patched references are written to, under the intermediate directory.</summary>
    public string PatchedRefDir { get; }

    /// <summary>The patched System.Private.CoreLib.</summary>
    public string PatchedCoreLib { get; }

    /// <summary>The patched System.Console.</summary>
    public string PatchedConsole { get; }

    /// <summary>The PDB the patcher writes beside the patched kernel.</summary>
    public string PatchedKernelPdb { get; }

    /// <summary>The tree the ISO is made from, under the intermediate directory.</summary>
    public string IsoRootDir { get; }

    // Source files for change tests
    public string DevKernelDir { get; }
    public string DevKernelCs { get; }
    public string AsmFile { get; }
    public string CFile { get; }
    public string DevKernelCDir { get; }

    private string DevKernelCsproj { get; }

    public BuildFixture()
    {
        // Walk up from test bin dir to repo root
        RootDir = FindRepoRoot();

        string objBase = Path.Combine(RootDir, "artifacts", "obj", "DevKernel", $"debug_{Rid}");
        string binBase = Path.Combine(RootDir, "artifacts", "bin", "DevKernel", $"debug_{Rid}");

        ObjDir = objBase;
        OutputDir = Path.Combine(RootDir, $"output-{Arch}");
        ElfFile = Path.Combine(binBase, "DevKernel.elf");
        IsoFile = Path.Combine(binBase, "cosmos", "DevKernel.iso");
        PatcherHashFile = Path.Combine(objBase, "cosmos", ".patcher-hash");
        IlcHashFile = Path.Combine(objBase, "cosmos", "native", ".ilc-hash");
        LinkHashFile = Path.Combine(objBase, "cosmos", ".link-hash");
        IsoHashFile = Path.Combine(objBase, "cosmos", ".iso-hash");
        IlcOutput = Path.Combine(objBase, "cosmos", "native", "DevKernel.o");
        AsmObjDir = Path.Combine(objBase, "cosmos", "asm");
        CObjDir = Path.Combine(objBase, "cosmos", "cobj");
        IsoRootDir = Path.Combine(objBase, "cosmos", "iso_root");
        PatchedRefDir = Path.Combine(objBase, "cosmos", "ref");
        PatchedCoreLib = Path.Combine(PatchedRefDir, "System.Private.CoreLib.dll");
        PatchedConsole = Path.Combine(PatchedRefDir, "System.Console.dll");
        PatchedKernelPdb = Path.Combine(objBase, "cosmos", "DevKernel_patched.pdb");

        DevKernelDir = Path.Combine(RootDir, "examples", "DevKernel");
        DevKernelCsproj = Path.Combine(DevKernelDir, "DevKernel.csproj");
        DevKernelCs = Path.Combine(DevKernelDir, "Kernel.cs");

        // ASM source: DevKernel uses NuGet packages, so the ASM file the build actually
        // reads lives inside the user's NuGet cache, not the repo source tree.
        PackagesDir = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                      ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        AsmFile = Path.Combine(PackagesDir, "cosmos.kernel.native.x64", CosmosVersion, "build", "Runtime", "Runtime.s");

        CFile = Path.Combine(RootDir, "examples", "DevKernel", "src", "C", "test.c");
        DevKernelCDir = Path.Combine(RootDir, "examples", "DevKernel", "src", "C");
    }

    /// <summary>
    /// Run dotnet publish on the DevKernel project.
    /// </summary>
    /// <param name="extraArguments">
    /// Further command line arguments, such as a <c>-p:</c> property override,
    /// appended after the standard ones.
    /// </param>
    public BuildResult Build(params string[] extraArguments)
    {
        string extra = extraArguments.Length == 0 ? string.Empty : " " + string.Join(" ", extraArguments);
        ProcessStartInfo psi = new()
        {
            FileName = "dotnet",
            Arguments = $"publish -c Debug -r {Rid} " +
                        $"-p:DefineConstants=\"{Define}\" -p:CosmosArch={Arch} " +
                        $"\"{DevKernelCsproj}\" -o \"{OutputDir}\"{extra}",
            WorkingDirectory = RootDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        return Run(psi);
    }

    /// <summary>
    /// The packages of this build: the files of the local feed that carry the
    /// build's version.
    /// </summary>
    public IReadOnlyList<string> PackageFiles()
    {
        string feedDir = Path.Combine(RootDir, "artifacts", "package", "release");
        return [.. Directory.EnumerateFiles(feedDir, $"*.{CosmosVersion}.nupkg").Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Write a kernel named <paramref name="name"/> into <paramref name="projectDir"/>
    /// from the files of the <c>cosmos-kernel-csharp</c> template, the way
    /// <c>dotnet new</c> does: the template's name replaced and the package
    /// version filled in. No template has to be installed for it.
    /// </summary>
    public void CreateTemplateKernel(string projectDir, string name)
    {
        string templatesDir = Path.Combine(RootDir, "src", "Cosmos.Build.Templates", "templates");
        string[] folders = ["common", "cosmos-kernel-csharp"];
        foreach (string folder in folders)
        {
            string sourceDir = Path.Combine(templatesDir, folder);
            foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string relativePath = Path.GetRelativePath(sourceDir, file);
                if (relativePath.StartsWith(".template.config", StringComparison.Ordinal))
                {
                    continue;
                }

                string target = Path.Combine(projectDir, relativePath.Replace(TemplateKernelName, name));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, File.ReadAllText(file)
                    .Replace(TemplateKernelName, name)
                    .Replace("@CosmosPackageVersion@", CosmosVersion));
            }
        }
    }

    /// <summary>
    /// Write a <c>global.json</c> into <paramref name="directory"/> that selects
    /// the SDK the repository builds with, for a kernel created outside of it.
    /// Without one such a kernel is built by the newest SDK of the machine,
    /// which the repository's own pin keeps away from every other build.
    /// </summary>
    public void PinRepositorySdk(string directory)
    {
        JsonNode sdk = JsonNode.Parse(File.ReadAllText(Path.Combine(RootDir, "global.json")))!["sdk"]!;
        JsonObject pin = new() { ["sdk"] = sdk.DeepClone() };

        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "global.json"), pin.ToJsonString());
    }

    /// <summary>
    /// Run <c>cosmos build</c> from inside <paramref name="projectDir"/>, as a
    /// user does from a terminal, with <paramref name="packagesDir"/> as the
    /// NuGet package folder (<c>NUGET_PACKAGES</c>): the folder the SDK, the
    /// assembly sources, the C headers and the linker script are read from,
    /// which sits under the user profile by default.
    /// </summary>
    public BuildResult CosmosBuild(string projectDir, string packagesDir)
    {
        string installedTool = Path.Combine(s_toolsDir, "cosmos");
        ProcessStartInfo psi = new(File.Exists(installedTool) ? installedTool : "cosmos", ["build", "-a", Arch])
        {
            WorkingDirectory = projectDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.Environment["NUGET_PACKAGES"] = packagesDir;

        return Run(psi);
    }

    /// <summary>
    /// Run <c>dotnet build</c> from inside <paramref name="projectDir"/> with no
    /// runtime identifier, which is what the Build command of Visual Studio
    /// runs. Such a build publishes nowhere, so no publish folder is kept out
    /// of the project's items on its account. <paramref name="arguments"/> go
    /// after the standard ones.
    /// </summary>
    public BuildResult DotnetBuild(string projectDir, params string[] arguments)
    {
        return Run(Dotnet(projectDir, ["build", "-c", "Debug", .. arguments]));
    }

    /// <summary>
    /// Build a library named <paramref name="assemblyName"/> from
    /// <paramref name="source"/> in <paramref name="directory"/> and return the
    /// path of its assembly: a stand-in for the assembly of that name another
    /// release or a package ships. The library references the assembly at
    /// <paramref name="reference"/> when one is given, and its build copies that
    /// assembly beside its own.
    /// </summary>
    public string BuildLibrary(string directory, string assemblyName, string source, string? reference = null)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{assemblyName}.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                {(reference is null ? string.Empty : ReferenceByPath(reference))}
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(directory, "Library.cs"), source);

        string outputDir = Path.Combine(directory, "out");
        BuildResult result = Run(Dotnet(directory, "build", "-c", "Debug", "-o", outputDir));
        string assembly = Path.Combine(outputDir, $"{assemblyName}.dll");
        if (!result.Success || !File.Exists(assembly))
        {
            throw new InvalidOperationException($"The library {assemblyName} did not build:\n{result.Output}");
        }

        return assembly;
    }

    /// <summary>
    /// The project item that references the assembly at <paramref name="path"/>
    /// by its path, the one Visual Studio writes for an assembly picked on disk.
    /// </summary>
    public static string ReferenceByPath(string path)
    {
        return $"<Reference Include=\"{Path.GetFileNameWithoutExtension(path)}\"><HintPath>{path}</HintPath></Reference>";
    }

    /// <summary>
    /// Write version 1.0.0 of a package named <paramref name="id"/> into the
    /// folder feed <paramref name="feedDir"/>, holding
    /// <paramref name="files"/>: the path inside the package, then the file it
    /// is copied from.
    /// </summary>
    public void CreatePackage(string feedDir, string id, IReadOnlyDictionary<string, string> files)
    {
        Directory.CreateDirectory(feedDir);
        using ZipArchive package = ZipFile.Open(Path.Combine(feedDir, $"{id}.1.0.0.nupkg"), ZipArchiveMode.Create);
        using (StreamWriter nuspec = new(package.CreateEntry($"{id}.nuspec").Open()))
        {
            nuspec.Write(
                $"""
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{id}</id>
                    <version>1.0.0</version>
                    <authors>Cosmos</authors>
                    <description>A package of the build tests.</description>
                  </metadata>
                </package>
                """);
        }

        foreach ((string path, string source) in files)
        {
            package.CreateEntryFromFile(source, path);
        }
    }

    /// <summary>
    /// Restore the project in <paramref name="projectDir"/> with
    /// <paramref name="arguments"/> on the command line. An evaluation reads
    /// the props files of the project's packages only once it is restored.
    /// </summary>
    public BuildResult Restore(string projectDir, params string[] arguments)
    {
        return Run(Dotnet(projectDir, ["restore", .. arguments]));
    }

    /// <summary>
    /// The items named <paramref name="itemName"/> that the project in
    /// <paramref name="projectDir"/> evaluates to with
    /// <paramref name="arguments"/> on the command line, each by its include
    /// with forward slashes: what the default globs and the project file make
    /// of the folder before any target runs.
    /// </summary>
    public IReadOnlyList<string> EvaluateItems(string projectDir, string itemName, params string[] arguments)
    {
        string resultFile = Path.Combine(projectDir, $"{itemName}.items.json");
        try
        {
            BuildResult result = Run(Dotnet(projectDir, ["msbuild", $"-getItem:{itemName}", $"-getResultOutputFile:{resultFile}", .. arguments]));
            if (!result.Success || !File.Exists(resultFile))
            {
                throw new InvalidOperationException($"The project in {projectDir} did not evaluate:\n{result.Output}");
            }

            JsonArray items = JsonNode.Parse(File.ReadAllText(resultFile))!["Items"]![itemName]!.AsArray();
            return [.. items.Select(item => item!["Identity"]!.GetValue<string>().Replace('\\', '/'))];
        }
        finally
        {
            File.Delete(resultFile);
        }
    }

    /// <summary>
    /// The value the property <paramref name="propertyName"/> has once the
    /// project in <paramref name="projectDir"/> is evaluated with
    /// <paramref name="arguments"/> on the command line: what the SDKs and the
    /// project file make of it before any target runs.
    /// </summary>
    public string EvaluateProperty(string projectDir, string propertyName, params string[] arguments)
    {
        string resultFile = Path.Combine(projectDir, $"{propertyName}.property.txt");
        try
        {
            BuildResult result = Run(Dotnet(projectDir, ["msbuild", $"-getProperty:{propertyName}", $"-getResultOutputFile:{resultFile}", .. arguments]));
            if (!result.Success || !File.Exists(resultFile))
            {
                throw new InvalidOperationException($"The project in {projectDir} did not evaluate:\n{result.Output}");
            }

            return File.ReadAllText(resultFile).Trim();
        }
        finally
        {
            File.Delete(resultFile);
        }
    }

    private static ProcessStartInfo Dotnet(string workingDirectory, params string[] arguments)
    {
        return new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
    }

    private static BuildResult Run(ProcessStartInfo psi)
    {
        // Ensure dotnet tools are on PATH
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!path.Contains(s_toolsDir))
        {
            psi.Environment["PATH"] = $"{s_toolsDir}:{path}";
        }

        foreach (string variable in s_testRunVariables)
        {
            psi.Environment.Remove(variable);
        }

        using Process process = Process.Start(psi)!;

        // Read stdout/stderr concurrently to avoid deadlocks
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync()).Wait(s_buildTimeout))
        {
            // A build that does not come back, or whose output a process it
            // left behind keeps open, fails its test here instead of holding
            // the run.
            process.Kill(entireProcessTree: true);
            return new BuildResult(false, $"The build or its output did not end within {s_buildTimeout.TotalMinutes} minutes and was stopped.", string.Empty);
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();

        return new BuildResult(process.ExitCode == 0, stdout, stderr);
    }

    /// <summary>
    /// Injects a marker into a source file that actually affects the compiled output.
    /// Comment-only changes don't change .o/.obj bytes (compilers strip comments), so we
    /// inject something the assembler/compiler keeps in the output. Returns an IDisposable
    /// that reverts the change.
    /// </summary>
    public IDisposable InjectMarker(string filePath, string fileType)
    {
        string original = File.ReadAllText(filePath);
        long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string marker = fileType switch
        {
            // C# comment + a new field — affects metadata + IL
            "cs" => $"// CACHE_TEST_{ts}\n",
            // GAS: append a unique global symbol so the .obj actually differs
            "asm" => $"\n.global cache_test_{ts}\n.section .cache_test_{ts}\n.byte {ts & 0xff}\n",
            // C: append a unique function so the .o actually differs
            "c" => $"\nvoid cache_test_{ts}(void) {{ (void)0; }}\n",
            _ => $"// CACHE_TEST_{ts}\n"
        };

        // For asm/c: append at end (avoid breaking top-of-file directives)
        // For cs: prepend (top-of-file comment is fine in C#)
        string newContent = fileType == "cs" ? marker + original : original + marker;
        File.WriteAllText(filePath, newContent);
        return new FileRestorer(filePath, original);
    }

    /// <summary>
    /// Writes a new file into the DevKernel project, a source file the build then
    /// compiles. Returns an IDisposable that deletes it.
    /// </summary>
    public IDisposable AddFile(string fileName, string content)
    {
        string path = Path.Combine(DevKernelDir, fileName);
        File.WriteAllText(path, content);
        return new FileRemover(path);
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir, "CLAUDE.md")) &&
                Directory.Exists(Path.Combine(dir, "examples", "DevKernel")))
            {
                return dir;
            }
            dir = Path.GetDirectoryName(dir)!;
        }

        throw new InvalidOperationException(
            "Could not find repo root. Run tests from within the Cosmos repository.");
    }

    private sealed class FileRemover : IDisposable
    {
        private readonly string _path;

        public FileRemover(string path)
        {
            _path = path;
        }

        public void Dispose()
        {
            File.Delete(_path);
        }
    }

    private sealed class FileRestorer : IDisposable
    {
        private readonly string _path;
        private readonly string _original;

        public FileRestorer(string path, string original)
        {
            _path = path;
            _original = original;
        }

        public void Dispose()
        {
            File.WriteAllText(_path, _original);
        }
    }
}

public record BuildResult(bool Success, string Stdout, string Stderr)
{
    /// <summary>Combined stdout+stderr for assertion messages (MSBuild writes errors to stdout).</summary>
    public string Output => string.IsNullOrEmpty(Stderr) ? Stdout : $"{Stdout}\n--- stderr ---\n{Stderr}";
}
