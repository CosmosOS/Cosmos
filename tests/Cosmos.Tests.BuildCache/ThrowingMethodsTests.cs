// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// A method ILC cannot compile throws when it is called. In a library that is a
/// warning of the build, in the kernel or in a plugged assembly an error.
/// Same collection as the cache tests so kernel builds never run in parallel.
/// </summary>
[Collection("BuildCache")]
public class ThrowingMethodsTests : IClassFixture<BuildFixture>
{
    private const string InnerSource = "public class Inner { public int Answer() => 42; }";
    private const string OuterSource = "public static class Outer { public static int Answer() => new Inner().Answer(); }";

    // What the package ships under ref/, for the C# compiler, and what it ships
    // under lib/, for ILC, which lacks a method the first has.
    private const string ReferenceSource = "public static class Packaged { public static int Answer() => 0; public static void Gone() { } }";
    private const string ImplementationSource = "public static class Packaged { public static int Answer() => 42; }";

    // An unmanaged entry point is compiled whether or not the kernel calls it.
    private const string OuterCaller = "internal static class Caller { [System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = \"call_outer\")] public static int Call() => Outer.Answer(); }";
    private const string GoneCaller = "internal static class Caller { [System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = \"call_gone\")] public static void Call() => Packaged.Gone(); }";

    // Of a member Cosmos has no plug for, which would replace this one.
    private const string GonePlug = """
        using Cosmos.Build.API.Attributes;

        [Plug("System.Console")]
        internal static class ConsoleImpl
        {
            [PlugMember]
            public static void set_Title(string value) => Packaged.Gone();
        }

        internal static class Caller
        {
            [System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = "call_title")]
            public static void Call() => System.Console.Title = "Gone";
        }
        """;

    private readonly BuildFixture _fixture;

    public ThrowingMethodsTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // A kernel that referenced Avalonia.Headless without the HarfBuzzSharp
    // package did not build: ILC stopped on a method of Avalonia.HarfBuzz the
    // kernel never called. The same program published with NativeAOT for Linux
    // built and ran.
    [Fact]
    public void DotnetBuild_LibraryWithAMissingAssembly_BuildsWithAWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-throwing-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "LibraryKernel");

        try
        {
            _fixture.PinRepositorySdk(root);
            string inner = _fixture.BuildLibrary(Path.Combine(root, "Inner"), "Inner", InnerSource);
            string outer = _fixture.BuildLibrary(Path.Combine(root, "Outer"), "Outer", OuterSource, inner);
            File.Delete(Path.Combine(Path.GetDirectoryName(outer)!, "Inner.dll"));

            CreateKernel(projectDir, "LibraryKernel", $"<ItemGroup>{BuildFixture.ReferenceByPath(outer)}</ItemGroup>");
            File.WriteAllText(Path.Combine(projectDir, "Caller.cs"), OuterCaller);

            BuildResult result = _fixture.DotnetBuild(projectDir);

            Assert.True(result.Success, $"Build failed:\n{result.Output}");
            Assert.Contains("warning IL1005: [Outer]Outer.Answer(): Method will always throw because: Failed to load assembly 'Inner'", result.Output);

            BuildResult strict = _fixture.DotnetBuild(projectDir, "-p:IlcResilient=false");

            Assert.False(strict.Success, $"Build passed with the resilient mode off:\n{strict.Output}");
            Assert.Contains("error IL1005: Outer.Answer(): Method will always throw because: Failed to load assembly 'Inner'", strict.Output);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData(GoneCaller, "[BrokenKernel]Caller.Call()")]
    [InlineData(GonePlug, "[System.Console]System.Console.set_Title(string)")]
    public void DotnetBuild_KernelOrPlugWithAMissingMethod_FailsAndLeavesNoCache(string source, string method)
    {
        string root = Path.Combine(Path.GetTempPath(), $"cosmos-throwing-{Guid.NewGuid():N}");
        string projectDir = Path.Combine(root, "BrokenKernel");
        string feedDir = Path.Combine(root, "feed");
        string ilcHashFile = Path.Combine(projectDir, "obj", "Debug", "net11.0", "linux-x64", "cosmos", "native", ".ilc-hash");

        // A name of its own for each run: NuGet installs a version once and
        // would hand a later run the package of an earlier one.
        string packageId = $"cosmos.tests.packaged.{Guid.NewGuid():N}";

        try
        {
            _fixture.PinRepositorySdk(root);
            string reference = _fixture.BuildLibrary(Path.Combine(root, "Reference"), "Packaged", ReferenceSource);
            string implementation = _fixture.BuildLibrary(Path.Combine(root, "Implementation"), "Packaged", ImplementationSource);
            _fixture.CreatePackage(feedDir, packageId, new Dictionary<string, string>
            {
                ["ref/net11.0/Packaged.dll"] = reference,
                ["lib/net11.0/Packaged.dll"] = implementation
            });

            CreateKernel(projectDir, "BrokenKernel",
                $"""
                <PropertyGroup><RestoreAdditionalProjectSources>{feedDir}</RestoreAdditionalProjectSources></PropertyGroup>
                <ItemGroup><PackageReference Include="{packageId}" Version="1.0.0" /></ItemGroup>
                """);

            // The control: without the call the same kernel builds, and leaves
            // the hash that a later build with the same inputs is served from.
            BuildResult sound = _fixture.DotnetBuild(projectDir);
            Assert.True(sound.Success, $"Build failed:\n{sound.Output}");
            Assert.True(File.Exists(ilcHashFile), "The build recorded no ILC hash");

            File.WriteAllText(Path.Combine(projectDir, "Broken.cs"), source);
            BuildResult broken = _fixture.DotnetBuild(projectDir);

            Assert.False(broken.Success, $"Build passed:\n{broken.Output}");
            Assert.Contains($"error IL1005: {method}: Method will always throw because: Missing method", broken.Output);
            Assert.False(File.Exists(ilcHashFile), "The hash of the build before vouches for the object of the failed one");
        }
        finally
        {
            DeleteDirectory(root);
            DeleteDirectory(Path.Combine(_fixture.PackagesDir, packageId));
        }
    }

    private void CreateKernel(string projectDir, string name, string projectContent)
    {
        _fixture.CreateTemplateKernel(projectDir, name);
        string projectFile = Path.Combine(projectDir, $"{name}.csproj");
        File.WriteAllText(projectFile, File.ReadAllText(projectFile).Replace("</Project>", $"{projectContent}\n</Project>"));
    }

    private static void DeleteDirectory(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
