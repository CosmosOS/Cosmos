// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Tools.Commands;

namespace Cosmos.Tests.Tools;

public class BuildCommandTests
{
    [Fact]
    public void CreatePublishStartInfo_PathsWithASpace_StayOneArgumentEach()
    {
        string projectFile = Path.Combine("Better Project", "MyKernel", "MyKernel.csproj");
        string outputDir = Path.Combine("Better Project", "MyKernel", "output-x64");
        string[] expected =
        [
            "publish", projectFile,
            "-c", "Debug",
            "-r", "linux-x64",
            "-p:DefineConstants=ARCH_X64",
            "-p:CosmosArch=x64",
            "-o", outputDir,
            "--verbosity:minimal"
        ];

        ProcessStartInfo startInfo = BuildCommand.CreatePublishStartInfo(projectFile, outputDir, "x64", "Debug", verbose: false);

        Assert.Equal("dotnet", startInfo.FileName);
        Assert.Equal(expected, startInfo.ArgumentList);
        Assert.Empty(startInfo.Arguments);
    }

    [Fact]
    public void CreatePublishStartInfo_Arm64_TargetsTheArm64RuntimeAndDefine()
    {
        ProcessStartInfo startInfo = BuildCommand.CreatePublishStartInfo("MyKernel.csproj", "output-arm64", "arm64", "Release", verbose: true);

        Assert.Contains("linux-arm64", startInfo.ArgumentList);
        Assert.Contains("-p:DefineConstants=ARCH_ARM64", startInfo.ArgumentList);
        Assert.Contains("-p:CosmosArch=arm64", startInfo.ArgumentList);
        Assert.Contains("--verbosity:normal", startInfo.ArgumentList);
    }
}
