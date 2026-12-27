using System.Xml.Linq;
using FabTwin.Tests.Integration;
using Xunit;

namespace FabTwin.Tests.Architecture;

public sealed class ProjectGraphTests
{
    [Fact]
    public void ProductionProjects_RespectApprovedDependencyBoundaries()
    {
        var source = Path.Combine(IntegrationFixture.RepositoryRoot, "src");
        var paths = Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal);
        Dictionary<string, string[]> allowed = new(StringComparer.Ordinal)
        {
            ["FabTwin.Contracts"] = [],
            ["FabTwin.Server"] = ["FabTwin.Cli"],
            ["FabTwin.Simulation"] = ["FabTwin.Contracts"],
            ["FabTwin.Persistence"] = ["FabTwin.Contracts"],
            ["FabTwin.Cli"] = ["FabTwin.Contracts", "FabTwin.Persistence", "FabTwin.Simulation", "FabTwin.Equipment", "FabTwin.Material", "FabTwin.Amhs", "FabTwin.Eap", "FabTwin.Cim", "FabTwin.ProcessControl"],
            ["FabTwin.ProcessControl"] = ["FabTwin.Contracts"],
            ["FabTwin.Material"] = ["FabTwin.Contracts"],
            ["FabTwin.Equipment"] = ["FabTwin.Contracts"],
            ["FabTwin.Amhs"] = ["FabTwin.Contracts"],
            ["FabTwin.Cim"] = ["FabTwin.Contracts"],
            ["FabTwin.Eap"] = ["FabTwin.Contracts"],
        };
        Assert.Equal(allowed.Keys.Order(StringComparer.Ordinal), paths.Keys.Order(StringComparer.Ordinal));

        var graph = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (name, path) in paths)
        {
            var project = XDocument.Load(path);
            if (Path.GetFileNameWithoutExtension(path) == "FabTwin.Server")
            {
                var codec = Assert.Single(project.Descendants("PackageReference"));
                Assert.Equal("Secs4Net",(string?)codec.Attribute("Include"));
                Assert.Equal("3.1.0",(string?)codec.Attribute("Version"));
            }
            else Assert.Empty(project.Descendants("PackageReference"));
            var references = project.Descendants("ProjectReference").Select(reference =>
            {
                var include = (string?)reference.Attribute("Include")
                    ?? throw new InvalidDataException($"Project reference without an Include attribute in {path}.");
                var normalized = include.Replace('\\', Path.DirectorySeparatorChar);
                return Path.GetFullPath(normalized, Path.GetDirectoryName(path)!);
            }).ToArray();
            var targets = references.Select(reference =>
            {
                var target = Path.GetFileNameWithoutExtension(reference);
                Assert.True(
                    paths.TryGetValue(target, out var expectedPath)
                    && string.Equals(reference, expectedPath, StringComparison.OrdinalIgnoreCase),
                    $"{name} references an unexpected project at {reference}.");
                return target;
            }).ToArray();

            Assert.All(targets, target => Assert.Contains(target, allowed[name]));
            graph.Add(name, targets);
        }

        var active = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in graph.Keys)
        {
            CheckDependencies(name);
        }

        void CheckDependencies(string node)
        {
            if (visited.Contains(node))
            {
                return;
            }
            Assert.True(active.Add(node), $"Dependency cycle at {node}.");
            foreach (var child in graph[node])
            {
                CheckDependencies(child);
            }
            active.Remove(node);
            visited.Add(node);
        }
    }
}
