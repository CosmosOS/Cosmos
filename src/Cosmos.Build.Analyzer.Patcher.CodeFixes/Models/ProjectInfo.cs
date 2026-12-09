using System.Xml.Linq;

namespace Cosmos.Build.Analyzer.Patcher.CodeFixes.Models;

public readonly record struct ProjectInfo(IEnumerable<string> PlugReferences)
{
    public static ProjectInfo From(XDocument csproj) => new(
        // PlugReference is a child of ItemGroup, not an ItemGroup itself.
        // Missing Include attributes are ignored instead of dereferenced.
        csproj.Descendants("PlugReference")
             .Select(x => (string?)x.Attribute("Include"))
             .OfType<string>()
        );

}
