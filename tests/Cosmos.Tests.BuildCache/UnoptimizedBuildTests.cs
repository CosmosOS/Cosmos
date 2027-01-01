// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// A kernel project that sets <c>CosmosOptimize</c> to false is compiled
/// without optimizations, so a debugger finds each of its methods.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class UnoptimizedBuildTests : IClassFixture<BuildFixture>
{
    // A method short enough for ILC to inline it into its one caller, which
    // keeps its own code in every build.
    private const string KernelSource =
        """
        using System.Runtime.CompilerServices;
        using Cosmos.Kernel.System.Diagnostics;
        using Sys = Cosmos.Kernel.System;

        namespace StepKernel;

        public class Kernel : Sys.Kernel
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            protected override void BeforeRun() => Log.WriteNumber(Add(40, 2));

            protected override void Run() => Stop();

            private static int Add(int left, int right) => left + right;
        }
        """;

    private readonly BuildFixture _fixture;

    public UnoptimizedBuildTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // ILC optimized every kernel, a Debug build included: a short method had
    // no code of its own, so a breakpoint in it landed on another line and a
    // step went over its call. Leaving -O out was not enough, since the link
    // then failed on "undefined symbol: RhAllocateThunksMapping".
    [Theory]
    [InlineData("true", false)]
    [InlineData("false", true)]
    public void DotnetBuild_CosmosOptimize_DecidesWhetherAShortMethodKeepsItsCode(string cosmosOptimize, bool keepsItsCode)
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-unoptimized-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "StepKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(projectDir, "StepKernel");
            File.WriteAllText(Path.Combine(projectDir, "Kernel.cs"), KernelSource);
            string projectFile = Path.Combine(projectDir, "StepKernel.csproj");
            File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("</Project>",
                $"""
                  <PropertyGroup>
                    <CosmosOptimize>{cosmosOptimize}</CosmosOptimize>
                  </PropertyGroup>
                </Project>
                """));

            BuildResult result = _fixture.DotnetBuild(projectDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
            string outputDir = Path.Combine(projectDir, "obj", "Debug", "net11.0", "linux-x64", "cosmos", "native");
            string map = File.ReadAllText(Path.Combine(outputDir, "StepKernel.map.xml"));

            // The control: the map names the methods of the kernel.
            Assert.Contains("StepKernel_StepKernel_Kernel__BeforeRun", map);
            Assert.Equal(keepsItsCode, map.Contains("StepKernel_StepKernel_Kernel__Add"));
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
