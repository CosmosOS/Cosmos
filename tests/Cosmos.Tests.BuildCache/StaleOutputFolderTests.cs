// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// What an earlier build published into the kernel's folder is no part of the
/// next build: the kernel is compiled against the assemblies of its packages.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class StaleOutputFolderTests : IClassFixture<BuildFixture>
{
    // Cosmos.Kernel.HAL as a release older than the driver kit shipped it: the
    // namespace is there, Cosmos.Kernel.HAL.DriverKit is not.
    private const string OlderHalSource =
        """
        namespace Cosmos.Kernel.HAL;

        public static class OlderRelease
        {
        }
        """;

    // A folder of the project that no build publishes into.
    private const string OtherFolder = "backup";

    // Where `cosmos build`, the tasks of the kernel templates and the IDE
    // extensions publish.
    private static readonly string[] s_publishFolders = ["output-x64", "output-arm64"];

    private readonly BuildFixture _fixture;

    public StaleOutputFolderTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // Issue #3427: a kernel moved from 3.0.89 to 3.0.99 no longer compiled,
    // CS0234 on DriverManifest.g.cs, "'DriverKit' does not exist in the
    // namespace 'Cosmos.Kernel.HAL'". output-x64 still held the assemblies the
    // older release had published, its files were items of the project, and
    // MSBuild takes a reference from the files of the project before the path
    // its package gives. A build that publishes into output-x64 keeps that
    // folder out by itself, so this one publishes nowhere.
    [Fact]
    public void DotnetBuild_OlderKernelAssemblyInPublishFolder_CompilesAgainstThePackage()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-stale-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "StaleKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(projectDir, "StaleKernel");
            string olderHal = _fixture.BuildLibrary(Path.Combine(root, "OlderHal"), "Cosmos.Kernel.HAL", OlderHalSource);
            string publishDir = Path.Combine(projectDir, s_publishFolders[0]);
            Directory.CreateDirectory(publishDir);
            File.Copy(olderHal, Path.Combine(publishDir, "Cosmos.Kernel.HAL.dll"));

            BuildResult result = _fixture.DotnetBuild(projectDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // A build publishes into one folder and the .NET SDK keeps that one out of
    // the project's items. The folder of the other architecture, and both of
    // them in a build that publishes nowhere, hold what earlier builds
    // published all the same.
    [Fact]
    public void EvaluateItems_PublishFoldersOfBothArchitectures_AreNotItemsOfTheProject()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-stale-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "StaleKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            _fixture.CreateTemplateKernel(projectDir, "StaleKernel");
            foreach (string folder in s_publishFolders.Append(OtherFolder))
            {
                Directory.CreateDirectory(Path.Combine(projectDir, folder));
                File.WriteAllText(Path.Combine(projectDir, folder, "Leftover.dll"), string.Empty);
            }

            IReadOnlyList<string> items = _fixture.EvaluateItems(projectDir, "None");

            // The control: any other folder is still part of the project.
            Assert.Contains($"{OtherFolder}/Leftover.dll", items);
            foreach (string folder in s_publishFolders)
            {
                Assert.DoesNotContain($"{folder}/Leftover.dll", items);
            }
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
