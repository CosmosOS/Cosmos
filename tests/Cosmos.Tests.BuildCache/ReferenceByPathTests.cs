// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// An assembly a kernel references by its path is compiled into the kernel,
/// with the assemblies it needs.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class ReferenceByPathTests : IClassFixture<BuildFixture>
{
    private const string InnerSource = "public class Inner { public int Answer() => 42; }";
    private const string OuterSource = "public static class Outer { public static int Answer() => new Inner().Answer(); }";

    // The kernel calls the assembly, so ILC has to load it.
    private const string CallerSource = "internal static class Caller { [System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = \"call_outer\")] public static int Call() => Outer.Answer(); }";

    private readonly BuildFixture _fixture;

    public ReferenceByPathTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // A kernel that referenced the assemblies of Avalonia by path did not
    // build: ILC stopped on "Failed to load assembly 'Avalonia.Controls'". The
    // references of the project that came from neither a package nor a project
    // were dropped with the ones of the .NET reference pack.
    [Fact]
    public void DotnetBuild_ReferenceByPath_HandsTheAssemblyAndItsDependencyToIlc()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-reference-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "ReferenceKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            string inner = _fixture.BuildLibrary(Path.Combine(root, "Inner"), "Inner", InnerSource);
            string outer = _fixture.BuildLibrary(Path.Combine(root, "Outer"), "Outer", OuterSource, inner);

            // The project names Outer alone. Inner is the file beside it.
            _fixture.CreateTemplateKernel(projectDir, "ReferenceKernel");
            File.WriteAllText(Path.Combine(projectDir, "Caller.cs"), CallerSource);
            string projectFile = Path.Combine(projectDir, "ReferenceKernel.csproj");
            File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("</Project>",
                $"""
                  <ItemGroup>
                    {BuildFixture.ReferenceByPath(outer)}
                  </ItemGroup>
                </Project>
                """));

            BuildResult result = _fixture.DotnetBuild(projectDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
            string ilcReferences = Path.Combine(projectDir, "obj", "Debug", "net11.0", "linux-x64", "cosmos", "ref");
            Assert.Equal(File.ReadAllBytes(outer), File.ReadAllBytes(Path.Combine(ilcReferences, "Outer.dll")));
            Assert.Equal(File.ReadAllBytes(inner), File.ReadAllBytes(Path.Combine(ilcReferences, "Inner.dll")));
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
