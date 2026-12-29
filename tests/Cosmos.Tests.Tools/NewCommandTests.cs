// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using Cosmos.Tools.Commands;

namespace Cosmos.Tests.Tools;

public class NewCommandTests
{
    [Theory]
    [InlineData("csharp", "cosmos-kernel-csharp")]
    [InlineData("vb", "cosmos-kernel-vb")]
    [InlineData("VB", "cosmos-kernel-vb")]
    public void TemplateFor_KnownLanguage_NamesItsTemplate(string language, string template)
    {
        Assert.Equal(template, NewCommand.TemplateFor(language));
    }

    [Theory]
    [InlineData("fsharp")]
    [InlineData("c#")]
    [InlineData("")]
    public void TemplateFor_OtherLanguage_IsNull(string language)
    {
        Assert.Null(NewCommand.TemplateFor(language));
    }

    [Fact]
    public void Validate_RejectsALanguageWithNoTemplate()
    {
        NewSettings settings = new NewSettings { Name = "MyKernel", Language = "fsharp" };

        Assert.False(settings.Validate().Successful);
    }

    [Fact]
    public void Validate_DefaultsToCSharp()
    {
        NewSettings settings = new NewSettings { Name = "MyKernel" };

        Assert.True(settings.Validate().Successful);
        Assert.Equal("cosmos-kernel-csharp", NewCommand.TemplateFor(settings.Language));
    }

    [Theory]
    [InlineData("net10.0")]
    [InlineData("net11.0")]
    public void Validate_AcceptsTheFrameworksOfTheTemplates(string framework)
    {
        NewSettings settings = new NewSettings { Name = "MyKernel", Framework = framework };

        Assert.True(settings.Validate().Successful);
    }

    [Theory]
    [InlineData("net9.0")]
    [InlineData("net12.0")]
    [InlineData("NET10.0")]
    public void Validate_RejectsAnotherFramework(string framework)
    {
        NewSettings settings = new NewSettings { Name = "MyKernel", Framework = framework };

        Assert.False(settings.Validate().Successful);
    }

    [Fact]
    public void CreateStartInfo_Framework_GoesToTheTemplate()
    {
        string[] expected = ["new", "cosmos-kernel-vb", "-n", "MyKernel", "-o", "MyKernel", "--framework", "net10.0"];

        ProcessStartInfo startInfo = NewCommand.CreateStartInfo("cosmos-kernel-vb", "MyKernel", "MyKernel", "net10.0");

        Assert.Equal(expected, startInfo.ArgumentList);
    }

    [Fact]
    public void Validate_DefaultsToTheShell()
    {
        NewSettings settings = new NewSettings { Name = "MyKernel" };

        Assert.True(settings.Validate().Successful);
        Assert.Equal("shell", settings.Template);
    }

    [Theory]
    [InlineData("shell")]
    [InlineData("blank")]
    public void Validate_AcceptsTheKnownTemplates(string template)
    {
        NewSettings settings = new NewSettings { Name = "MyKernel", Template = template };

        Assert.True(settings.Validate().Successful);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("BLANK")]
    [InlineData("")]
    public void Validate_RejectsAnotherTemplate(string template)
    {
        NewSettings settings = new NewSettings { Name = "MyKernel", Template = template };

        Assert.False(settings.Validate().Successful);
    }

    [Theory]
    [InlineData("cosmos-kernel-csharp")]
    [InlineData("cosmos-kernel-vb")]
    public void CreateStartInfo_Blank_GoesToTheTemplate(string template)
    {
        string[] expected = ["new", template, "-n", "MyKernel", "-o", "MyKernel", "--blank"];

        ProcessStartInfo startInfo = NewCommand.CreateStartInfo(template, "MyKernel", "MyKernel", blank: true);

        Assert.Equal(expected, startInfo.ArgumentList);
    }

    [Fact]
    public void CreateStartInfo_OutputWithASpace_StaysOneArgument()
    {
        string outputDir = Path.Combine("Better Project", "MyKernel");
        string[] expected = ["new", "cosmos-kernel-csharp", "-n", "MyKernel", "-o", outputDir];

        ProcessStartInfo startInfo = NewCommand.CreateStartInfo("cosmos-kernel-csharp", "MyKernel", outputDir);

        Assert.Equal("dotnet", startInfo.FileName);
        Assert.Equal(expected, startInfo.ArgumentList);
        Assert.Empty(startInfo.Arguments);
    }
}
