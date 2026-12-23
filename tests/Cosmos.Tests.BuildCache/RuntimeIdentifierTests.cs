// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// A kernel is built for linux-&lt;arch&gt; on every host: its runtime
/// identifier names the CoreLib ILC compiles into it, not the machine the
/// build runs on. These tests evaluate projects and build none.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class RuntimeIdentifierTests : IClassFixture<BuildFixture>
{
    // Where the .NET SDK reads the runtime identifier of the host, which it
    // gives to a self-contained build that names none. Set on the command
    // line, it stands in for a host these tests do not run on.
    private const string HostRuntimeIdentifierProperty = "NETCoreSdkPortableRuntimeIdentifier";

    private const string SelfContainedProgram =
        """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net11.0</TargetFramework>
            <SelfContained>true</SelfContained>
          </PropertyGroup>
        </Project>
        """;

    private readonly BuildFixture _fixture;

    public RuntimeIdentifierTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // Issue #3438: Build Solution in Visual Studio, which names no runtime
    // identifier, built the kernel for win-x64. The build passed, its ISO was
    // under bin\Debug\net11.0\win-x64\cosmos and did not boot, while the one
    // `cosmos build` made for linux-x64 did.
    [Theory]
    [InlineData("win-x64")]
    [InlineData("osx-arm64")]
    public void EvaluateProperty_NoRuntimeIdentifierOnAHostThatIsNotLinux_IsLinuxX64(string hostRuntimeIdentifier)
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-rid-{Guid.NewGuid():N}");
        string kernelDir = Path.Combine(root, "RidKernel");
        string programDir = Path.Combine(root, "Program");
        string asOnThatHost = $"-p:{HostRuntimeIdentifierProperty}={hostRuntimeIdentifier}";

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(kernelDir, "RidKernel");
            Directory.CreateDirectory(programDir);
            File.WriteAllText(Path.Combine(programDir, "Program.csproj"), SelfContainedProgram);

            // The control: the stand-in decides for a self-contained program
            // of the .NET SDK alone, so it would decide for a kernel too.
            Assert.Equal(hostRuntimeIdentifier, _fixture.EvaluateProperty(programDir, "RuntimeIdentifier", asOnThatHost));
            Assert.Equal("linux-x64", _fixture.EvaluateProperty(kernelDir, "RuntimeIdentifier", asOnThatHost));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // The kernel packages pick the assemblies of an architecture by runtime
    // identifier, in props files a restored project reads ahead of its own
    // file. The default is in place before them: set after them, it left a
    // build that asks for arm64 through CosmosArch alone with the x64
    // assemblies, and its link failed on "undefined symbol:
    // _native_x64_get_code_selector".
    [Fact]
    public void EvaluateItems_Arm64AskedForThroughCosmosArchAlone_TakesTheArm64KernelAssemblies()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-rid-{Guid.NewGuid():N}");
        string kernelDir = Path.Combine(root, "RidKernel");
        const string Arm64 = "-p:CosmosArch=arm64";

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(kernelDir, "RidKernel");
            BuildResult restore = _fixture.Restore(kernelDir, Arm64);
            Assert.True(restore.Success, $"Restore failed:\n{restore.Output}");

            IReadOnlyList<string> assemblies = _fixture.EvaluateItems(kernelDir, "CosmosMultiArchReference", Arm64);

            Assert.NotEmpty(assemblies);
            Assert.All(assemblies, assembly => Assert.Contains("/runtimes/linux-arm64/", assembly));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // The multi-arch packages carry a build of each assembly per .NET a kernel
    // can target, and a kernel takes the one of its own target framework.
    [Theory]
    [InlineData("net10.0")]
    [InlineData("net11.0")]
    public void EvaluateItems_KernelTargetFramework_TakesTheKernelAssembliesBuiltForIt(string targetFramework)
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-tfm-{Guid.NewGuid():N}");
        string kernelDir = Path.Combine(root, "TfmKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(kernelDir, "TfmKernel");
            string project = Path.Combine(kernelDir, "TfmKernel.csproj");
            File.WriteAllText(project, File.ReadAllText(project).Replace(
                "<TargetFramework>net11.0</TargetFramework>",
                $"<TargetFramework>{targetFramework}</TargetFramework>",
                StringComparison.Ordinal));
            BuildResult restore = _fixture.Restore(kernelDir);
            Assert.True(restore.Success, $"Restore failed:\n{restore.Output}");

            IReadOnlyList<string> assemblies = _fixture.EvaluateItems(kernelDir, "CosmosMultiArchReference");

            Assert.NotEmpty(assemblies);
            Assert.All(assemblies, assembly => Assert.Contains($"/lib/{targetFramework}/", assembly));
            Assert.All(assemblies, assembly => Assert.True(File.Exists(assembly), $"{assembly} is not in the package"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // The architecture a build asks for decides the default, and a runtime
    // identifier a build names, as `cosmos build -a arm64` does, is kept.
    [Theory]
    [InlineData("-p:CosmosArch=arm64")]
    [InlineData("-p:RuntimeIdentifier=linux-arm64")]
    public void EvaluateProperty_Arm64AskedFor_IsLinuxArm64(string argument)
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-rid-{Guid.NewGuid():N}");
        string kernelDir = Path.Combine(root, "RidKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(kernelDir, "RidKernel");

            Assert.Equal("linux-arm64", _fixture.EvaluateProperty(kernelDir, "RuntimeIdentifier", argument));
            Assert.Equal("arm64", _fixture.EvaluateProperty(kernelDir, "CosmosArch", argument));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
