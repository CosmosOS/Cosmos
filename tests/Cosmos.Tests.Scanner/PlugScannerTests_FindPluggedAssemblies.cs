using Cosmos.Patcher;
using Cosmos.Tests.NativeWrapper;

namespace Cosmos.Tests.Scanner;

public class PlugScannerTests_FindPluggedAssemblies
{
    [Fact]
    public void FindPluggedAssemblies_ShouldReturnMatchingAssemblies()
    {
        // Arrange
        string plugPath = typeof(MockPlug).Assembly.Location;
        string targetAssembly = typeof(MockTarget).Assembly.Location;
        string unrelatedAssembly = typeof(string).Assembly.Location;

        PlugScanner scanner = new();

        // Act
        List<string> result = [.. scanner.FindPluggedAssemblies(new[] { plugPath }, new[] { targetAssembly, unrelatedAssembly })];

        // Assert
        Assert.Contains(targetAssembly, result);
        Assert.DoesNotContain(unrelatedAssembly, result);
    }

    [Fact]
    public void FindPluggedAssembliesWithPlugs_ListsThePlugAssembliesOfEachTarget()
    {
        // Arrange: a second plug assembly with no plug for the target.
        string plugPath = typeof(MockPlug).Assembly.Location;
        string unrelatedPlugPath = typeof(PlugScanner).Assembly.Location;
        string targetAssembly = typeof(MockTarget).Assembly.Location;
        string unrelatedAssembly = typeof(string).Assembly.Location;

        PlugScanner scanner = new();

        // Act
        IReadOnlyList<PluggedAssembly> result = scanner.FindPluggedAssembliesWithPlugs(
            [plugPath, unrelatedPlugPath], [targetAssembly, unrelatedAssembly]);

        // Assert
        PluggedAssembly plugged = Assert.Single(result);
        Assert.Equal(targetAssembly, plugged.Path);
        Assert.Equal([plugPath], plugged.PlugAssemblies);
    }
}
