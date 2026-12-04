using System.Xml.Linq;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Tests;

public class ArchitectureRulesTests
{
    [Fact]
    public void Project_references_follow_the_layer_graph()
    {
        var root = RepoRoot();
        var refs = ProjectReferences(root);
        Assert.Empty(refs["AlgoTrader.Domain"]);
        Assert.Equal(["AlgoTrader.Domain"], refs["AlgoTrader.Application"]);
        Assert.Equal(["AlgoTrader.Application", "PL2CS.Runtime"], refs["AlgoTrader.Infrastructure"]);
        Assert.Equal(["AlgoTrader.Infrastructure"], refs["AlgoTrader.Server"]);
        Assert.Equal(["AlgoTrader.Server"], refs["AlgoTrader.Desktop"]);
    }

    [Fact]
    public void Compiled_assemblies_do_not_point_inward()
    {
        var domain = ReferencedAlgoTrader(typeof(Bar).Assembly);
        Assert.Empty(domain);

        var application = ReferencedAlgoTrader(typeof(AlgoTrader.Application.Abstractions.IBarAggregator).Assembly);
        Assert.Equal(["AlgoTrader.Domain"], application);

        var infrastructure = ReferencedAlgoTrader(typeof(AlgoTrader.Infrastructure.FubonNeo.FubonNeoSession).Assembly);
        Assert.DoesNotContain("AlgoTrader.Server", infrastructure);
        Assert.DoesNotContain("AlgoTrader.Desktop", infrastructure);
        Assert.Contains("AlgoTrader.Application", infrastructure);

        var server = ReferencedAlgoTrader(typeof(Program).Assembly);
        Assert.Contains("AlgoTrader.Infrastructure", server);
        Assert.DoesNotContain("AlgoTrader.Desktop", server);
    }

    [Fact]
    public void Fubon_sdk_packages_and_types_stay_inside_the_adapter()
    {
        var root = RepoRoot();
        var packageHits = new List<string>();
        foreach (var project in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
        {
            if (IsGenerated(project))
            {
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(project);
            foreach (var include in XDocument.Load(project).Descendants("PackageReference").Select(node => node.Attribute("Include")?.Value ?? ""))
            {
                if (include.Contains("Fubon", StringComparison.OrdinalIgnoreCase) && name != "AlgoTrader.Infrastructure")
                {
                    packageHits.Add($"{name}: {include}");
                }
            }
        }

        Assert.True(packageHits.Count == 0, string.Join("; ", packageHits));

        var sourceHits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (IsGenerated(file))
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, file);
            if (relative.StartsWith(Path.Combine("src", "AlgoTrader.Infrastructure", "FubonNeo"), StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (var token in AlgoTrader.Infrastructure.FubonNeo.FubonSdkBoundary.ForbiddenNamespaces)
            {
                if (text.Contains(token, StringComparison.Ordinal))
                {
                    sourceHits.Add($"{relative}: {token}");
                }
            }
        }

        Assert.True(sourceHits.Count == 0, string.Join("; ", sourceHits));

        foreach (var assembly in new[]
        {
            typeof(Bar).Assembly,
            typeof(AlgoTrader.Application.Abstractions.IBarAggregator).Assembly,
            typeof(AlgoTrader.Infrastructure.FubonNeo.FubonNeoSession).Assembly,
            typeof(Program).Assembly,
        })
        {
            var sdk = assembly.GetReferencedAssemblies()
                .Where(reference => reference.Name is not null
                    && reference.Name.Contains("Fubon", StringComparison.OrdinalIgnoreCase)
                    && !reference.Name.StartsWith("AlgoTrader.", StringComparison.Ordinal))
                .Select(reference => reference.Name)
                .ToArray();
            if (assembly.GetName().Name != "AlgoTrader.Infrastructure")
            {
                Assert.True(sdk.Length == 0, $"{assembly.GetName().Name} references {string.Join(", ", sdk)}");
            }
        }
    }

    private static Dictionary<string, string[]> ProjectReferences(string root)
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var project in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var refs = XDocument.Load(project)
                .Descendants("ProjectReference")
                .Select(node => Path.GetFileNameWithoutExtension(node.Attribute("Include")!.Value.Replace('\\', '/')))
                .Order(StringComparer.Ordinal)
                .ToArray();
            result[Path.GetFileNameWithoutExtension(project)] = refs;
        }

        return result;
    }

    private static string[] ReferencedAlgoTrader(System.Reflection.Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "")
            .Where(name => name.StartsWith("AlgoTrader.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static bool IsGenerated(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AlgoTrader.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("AlgoTrader.slnx was not found.");
    }
}
