// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// The assemblies of a package that ILC compiles into the kernel are the ones
/// the package ships to run, not the ones it ships to the C# compiler.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class PackageAssembliesTests : IClassFixture<BuildFixture>
{
    // What the package ships under ref/ and what it ships under lib/.
    private const string ReferenceSource = "public static class Packaged { public static int Answer() => throw null!; }";
    private const string ImplementationSource = "public static class Packaged { public static int Answer() => 42; }";

    // An assembly of lib/ with no counterpart under ref/.
    private const string RuntimeOnlySource = "public static class RuntimeOnly { }";

    private readonly BuildFixture _fixture;

    public PackageAssembliesTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // A kernel that referenced Avalonia halted in AppBuilder.Setup with
    // "Attempted to load a type that was not created during ahead of time
    // compilation". ILC was handed the assemblies of the package's ref/
    // folder, where IRuntimePlatform has a member that StandardRuntimePlatform
    // does not implement, so it could not load the class.
    [Fact]
    public void DotnetBuild_PackageWithReferenceAssembly_HandsTheImplementationToIlc()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-package-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "PackageKernel");
        string feedDir = Path.Combine(root, "feed");

        // A name of its own for each run: NuGet installs a version once and
        // would hand a later run the package of an earlier one.
        string packageId = $"cosmos.tests.packaged.{Guid.NewGuid():N}";

        try
        {
            _fixture.PinRepositorySdk(root);
            string reference = _fixture.BuildLibrary(Path.Combine(root, "Reference"), "Packaged", ReferenceSource);
            string implementation = _fixture.BuildLibrary(Path.Combine(root, "Implementation"), "Packaged", ImplementationSource);
            string runtimeOnly = _fixture.BuildLibrary(Path.Combine(root, "RuntimeOnly"), "RuntimeOnly", RuntimeOnlySource);
            _fixture.CreatePackage(feedDir, packageId, new Dictionary<string, string>
            {
                ["ref/net11.0/Packaged.dll"] = reference,
                ["lib/net11.0/Packaged.dll"] = implementation,
                ["lib/net11.0/RuntimeOnly.dll"] = runtimeOnly
            });

            _fixture.CreateTemplateKernel(projectDir, "PackageKernel");
            string projectFile = Path.Combine(projectDir, "PackageKernel.csproj");
            File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("</Project>",
                $"""
                  <PropertyGroup>
                    <RestoreAdditionalProjectSources>{feedDir}</RestoreAdditionalProjectSources>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="{packageId}" Version="1.0.0" />
                  </ItemGroup>
                </Project>
                """));

            BuildResult result = _fixture.DotnetBuild(projectDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
            string ilcReferences = Path.Combine(projectDir, "obj", "Debug", "net11.0", "linux-x64", "cosmos", "ref");
            Assert.Equal(File.ReadAllBytes(implementation), File.ReadAllBytes(Path.Combine(ilcReferences, "Packaged.dll")));
            Assert.True(File.Exists(Path.Combine(ilcReferences, "RuntimeOnly.dll")),
                "ILC was not handed the assembly the package ships under lib/ alone");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            string installed = Path.Combine(_fixture.PackagesDir, packageId);
            if (Directory.Exists(installed))
            {
                Directory.Delete(installed, recursive: true);
            }
        }
    }
}
