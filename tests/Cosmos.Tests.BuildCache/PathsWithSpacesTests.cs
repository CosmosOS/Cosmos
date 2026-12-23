// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// A kernel builds from paths that hold a space, the way they do on a machine
/// whose user profile or project folder is named with one.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class PathsWithSpacesTests : IClassFixture<BuildFixture>
{
    private readonly BuildFixture _fixture;

    public PathsWithSpacesTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // Issue #3438: a kernel under "Better Project" failed in `cosmos build`
    // with MSB1008 and in the link step with "cannot open ...\Better", and a
    // NuGet package folder under a profile such as "John Doe" failed in the
    // assembly and C steps. Paths went to dotnet, clang, ld.lld and xorriso
    // without quotes.
    [Fact]
    public void CosmosBuild_ProjectAndPackagesUnderPathsWithASpace_ProducesIso()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos spaces {Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "Better Project", "SpaceKernel");
        string packagesDir = Path.Combine(root, "John Doe", ".nuget", "packages");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(projectDir, "SpaceKernel");

            BuildResult result = _fixture.CosmosBuild(projectDir, packagesDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
            Assert.True(File.Exists(Path.Combine(projectDir, "output-x64", "SpaceKernel.iso")),
                $"The build made no ISO:\n{result.Output}");
            Assert.True(Directory.Exists(Path.Combine(packagesDir, "cosmos.kernel.native.x64")),
                "The build did not read its packages from the folder with a space");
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
