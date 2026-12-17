namespace Melange.Architecture.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Source_projects_follow_the_dependency_rules()
    {
        var graph = ProjectGraph.Load(Path.Combine(RepositoryRoot(), "src"));
        Assert.NotEmpty(graph.Projects);

        var violations = DependencyRules.Check(graph);

        Assert.True(violations.Count == 0, "Dependency rule violations:\n  " + string.Join("\n  ", violations));
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Melange.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"Melange.slnx not found above {AppContext.BaseDirectory}.");
    }
}
