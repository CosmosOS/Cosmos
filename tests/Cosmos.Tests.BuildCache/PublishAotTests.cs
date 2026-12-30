// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// A kernel project that sets <c>PublishAot</c> is compiled once, by Cosmos.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class PublishAotTests : IClassFixture<BuildFixture>
{
    private readonly BuildFixture _fixture;

    public PublishAotTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // The publish of such a kernel went on to the NativeAOT targets of the .NET
    // SDK once Cosmos had made the ISO, and their ILC stopped on "Multiple
    // input files matching same simple name", the kernel's patched assembly
    // twice. `dotnet build` does not publish, so it passed.
    [Fact]
    public void CosmosBuild_ProjectThatSetsPublishAot_ProducesIso()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-publish-aot-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "AotKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(projectDir, "AotKernel");
            string projectFile = Path.Combine(projectDir, "AotKernel.csproj");
            File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("</Project>",
                """
                  <PropertyGroup>
                    <PublishAot>true</PublishAot>
                  </PropertyGroup>
                </Project>
                """));

            // The control: the property reaches the build, so the targets of
            // the .NET SDK are there.
            Assert.Equal("true", _fixture.EvaluateProperty(projectDir, "PublishAot"));

            BuildResult result = _fixture.CosmosBuild(projectDir, _fixture.PackagesDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
            Assert.True(File.Exists(Path.Combine(projectDir, "output-x64", "AotKernel.iso")),
                $"The build made no ISO:\n{result.Output}");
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
