namespace Melange.Architecture.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Source_projects_follow_the_dependency_rules()
    {
        var graph = ProjectGraph.Load(Path.Combine(RepositoryRoot.Find(), "src"));
        Assert.NotEmpty(graph.Projects);

        var violations = DependencyRules.Check(graph);

        Assert.True(violations.Count == 0, "Dependency rule violations:\n  " + string.Join("\n  ", violations));
    }
}
