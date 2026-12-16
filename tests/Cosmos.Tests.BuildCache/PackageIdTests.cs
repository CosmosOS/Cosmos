// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.IO.Compression;
using System.Xml.Linq;

namespace Cosmos.Tests.BuildCache;

/// <summary>
/// The ids of the packages a kernel restores. NuGet keeps what it downloads
/// from a feed in files named after the package id, and two ids that get the
/// same file name hand each other's content to the restore.
/// </summary>
public class PackageIdTests : IClassFixture<BuildFixture>
{
    // The analyzer package every kernel references through Cosmos.Sdk.
    private const string AnalyzerPackageId = "Cosmos.Build.Analyzer.Patcher";

    private readonly BuildFixture _fixture;

    public PackageIdTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // Issue #3446: Cosmos.Build.Analyzer.Patcher depended on a package named
    // _Cosmos.Build.Analyzer.Patcher, and NuGet kept both in the file
    // nupkg_cosmos.build.analyzer.patcher.<version>.dat of its HTTP cache. A
    // restore from nuget.org warned "Expected package
    // _Cosmos.Build.Analyzer.Patcher, but got package
    // Cosmos.Build.Analyzer.Patcher" and left the content of one package in
    // the folder of the other, so the kernel was built without the plug
    // analyzer. A restore from a folder goes through no HTTP cache, which is
    // why no build of this repository showed it.
    [Fact]
    public void PackageFiles_IdsOfPackagesAndDependencies_ShareNoHttpCacheFile()
    {
        Dictionary<string, SortedSet<string>> idsByCacheFile = [];
        foreach (string packageFile in _fixture.PackageFiles())
        {
            foreach (string id in ReadIds(packageFile))
            {
                string cacheFile = HttpCacheFileName(id);
                if (!idsByCacheFile.TryGetValue(cacheFile, out SortedSet<string>? ids))
                {
                    ids = new(StringComparer.OrdinalIgnoreCase);
                    idsByCacheFile[cacheFile] = ids;
                }

                ids.Add(id);
            }
        }

        // The controls: the packages were read, and the two ids of the report
        // are given one file name.
        Assert.Contains(HttpCacheFileName(AnalyzerPackageId), idsByCacheFile.Keys);
        Assert.Equal(HttpCacheFileName(AnalyzerPackageId), HttpCacheFileName($"_{AnalyzerPackageId}"));

        string[] shared =
        [
            .. idsByCacheFile
                .Where(entry => entry.Value.Count > 1)
                .Select(entry => $"{string.Join(" and ", entry.Value)} share {entry.Key}")
        ];
        Assert.True(shared.Length == 0, $"Package ids that NuGet keeps in one file of its HTTP cache:\n{string.Join("\n", shared)}");
    }

    // The id of a package and the ids of the packages it depends on, read
    // from the nuspec at the root of the package.
    private static string[] ReadIds(string packageFile)
    {
        using ZipArchive package = ZipFile.OpenRead(packageFile);
        ZipArchiveEntry nuspec = package.Entries.Single(entry =>
            !entry.FullName.Contains('/') && entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using Stream stream = nuspec.Open();
        XElement metadata = XDocument.Load(stream).Descendants().Single(element => element.Name.LocalName == "metadata");

        string id = metadata.Elements().Single(element => element.Name.LocalName == "id").Value;
        IEnumerable<string> dependencies = metadata.Descendants()
            .Where(element => element.Name.LocalName == "dependency")
            .Select(element => element.Attributes("id").Single().Value);
        return [id, .. dependencies];
    }

    // The name NuGet gives a package's file in its HTTP cache, less the
    // version and the extension: "nupkg_" and the id in lower case, in which
    // CachingUtility.RemoveInvalidFileNameChars folds a double underscore
    // into one, twice. The file of a package's versions is named the same way
    // behind "list_".
    private static string HttpCacheFileName(string id)
    {
        return $"nupkg_{id.ToLowerInvariant()}".Replace("__", "_").Replace("__", "_");
    }
}
