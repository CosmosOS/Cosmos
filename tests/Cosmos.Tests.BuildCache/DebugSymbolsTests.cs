// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.IO.Compression;

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// The symbols of the assemblies a kernel is compiled from reach ILC, which
/// writes the kernel's debug information from them.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class DebugSymbolsTests : IClassFixture<BuildFixture>
{
    // The assemblies Cosmos ships into the kernel, in its own packages.
    private const string KernelAssemblyPrefix = "Cosmos.Kernel";

    // The one assembly of that prefix that holds no code of the kernel: it
    // runs in the C# compiler, and its package has it under lib/ as well.
    private const string GeneratorAssembly = "Cosmos.Kernel.SourceGenerators.dll";

    private readonly BuildFixture _fixture;

    public DebugSymbolsTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // Issue #3511: Visual Studio froze on a kernel that had panicked, listing
    // 600 static fields as the locals of Panic.HaltCpu. The packages shipped
    // no PDB, so ILC gave the methods of Cosmos no scope of their own, and gdb
    // took the static fields of the whole kernel for theirs. An assembly
    // records the path its PDB was written to, where ILC finds it on the
    // machine that built the packages: no kernel built there showed it.
    [Fact]
    public void PackageFiles_KernelAssemblies_ShipTheirSymbols()
    {
        List<string> assemblies = [];
        List<string> withoutSymbols = [];
        foreach (string packageFile in _fixture.PackageFiles())
        {
            using ZipArchive package = ZipFile.OpenRead(packageFile);
            HashSet<string> entries = [.. package.Entries.Select(entry => entry.FullName)];
            foreach (string assembly in entries.Where(entry => IsShippedToRun(entry) && IsKernelAssembly(entry)))
            {
                assemblies.Add(Path.GetFileName(assembly));
                if (!entries.Contains(Path.ChangeExtension(assembly, ".pdb")))
                {
                    withoutSymbols.Add($"{Path.GetFileName(packageFile)}: {assembly}");
                }
            }
        }

        // The controls: a multi-arch package and a single one were read.
        Assert.Contains("Cosmos.Kernel.Core.dll", assemblies);
        Assert.Contains("Cosmos.Kernel.Drivers.dll", assemblies);
        Assert.True(withoutSymbols.Count == 0, $"Assemblies packed without their PDB:\n{string.Join("\n", withoutSymbols)}");
    }

    // The patcher writes a PDB beside each assembly it patches. The others are
    // copied for ILC, and their PDB was left behind: those of Cosmos, and
    // System.Private.TypeLoader, whose PDB comes with the runtime pack.
    [Fact]
    public void DotnetBuild_Kernel_HandsTheSymbolsToIlc()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-symbols-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "SymbolKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(projectDir, "SymbolKernel");

            BuildResult result = _fixture.DotnetBuild(projectDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
            string ilcReferences = Path.Combine(projectDir, "obj", "Debug", "net11.0", "linux-x64", "cosmos", "ref");
            string[] assemblies =
            [
                .. Directory.EnumerateFiles(ilcReferences, "*.dll").Where(IsKernelAssembly),
                Path.Combine(ilcReferences, "System.Private.TypeLoader.dll")
            ];
            string[] withoutSymbols =
            [
                .. assemblies
                    .Where(assembly => !File.Exists(Path.ChangeExtension(assembly, ".pdb")))
                    .Select(assembly => Path.GetFileName(assembly))
            ];

            Assert.Contains(Path.Combine(ilcReferences, "Cosmos.Kernel.Core.dll"), assemblies);
            Assert.True(withoutSymbols.Length == 0, $"Assemblies handed to ILC without their PDB: {string.Join(", ", withoutSymbols)}");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // What a package has elsewhere (analyzers/, tasks/, tools/) runs on the host.
    private static bool IsShippedToRun(string entry)
    {
        return entry.StartsWith("lib/", StringComparison.Ordinal) || entry.StartsWith("runtimes/", StringComparison.Ordinal);
    }

    private static bool IsKernelAssembly(string path)
    {
        string name = Path.GetFileName(path);
        return name.StartsWith(KernelAssemblyPrefix, StringComparison.Ordinal)
               && name.EndsWith(".dll", StringComparison.Ordinal)
               && name != GeneratorAssembly;
    }
}
