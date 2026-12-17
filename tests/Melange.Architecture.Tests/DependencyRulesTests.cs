namespace Melange.Architecture.Tests;

public class DependencyRulesTests
{
    private static readonly ProjectNode[] Valid =
    [
        new("Melange.Core"),
        new("Melange.Schematic", "Melange.Core"),
        new("Melange.Library", "Melange.Core"),
        new("Melange.Analysis", "Melange.Core"),
        new("Melange.Netlist", "Melange.Schematic", "Melange.Library", "Melange.Analysis"),
        new("Melange.Results", "Melange.Core"),
        new("Melange.Simulation", "Melange.Netlist", "Melange.Results"),
        new("Melange.Simulators.LTspice", "Melange.Simulation", "Melange.Formats.LTspice"),
        new("Melange.Simulators.Ngspice", "Melange.Simulation"),
        new("Melange.Formats.LTspice", "Melange.Core"),
        new("Melange.IO", "Melange.Schematic", "Melange.Library", "Melange.Analysis"),
        new("Melange.Application", "Melange.Simulation", "Melange.IO"),
        new("Melange.Controls", ["Melange.Schematic", "Melange.Library", "Melange.Results"], ["Avalonia"]),
        new("Melange.App", ["Melange.Application", "Melange.Controls"], ["Avalonia.Desktop"]),
        new("Melange.Cli", "Melange.Application"),
    ];

    [Fact]
    public void Valid_graph_has_no_violations()
    {
        Assert.Empty(DependencyRules.Check(Graph()));
    }

    [Fact]
    public void Results_referencing_Schematic_is_reported()
    {
        var violations = DependencyRules.Check(Graph(new ProjectNode("Melange.Results", "Melange.Core", "Melange.Schematic")));

        Assert.Contains(violations, v => v.StartsWith("Melange.Results must not reference Melange.Schematic", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("Melange.Results must not depend on Melange.Schematic", StringComparison.Ordinal));
    }

    [Fact]
    public void Indirect_dependency_of_Results_on_Schematic_is_reported()
    {
        // Results -> Core is allowed, but here Core (wrongly) pulls in Schematic.
        var violations = DependencyRules.Check(Graph(new ProjectNode("Melange.Core", "Melange.Schematic")));

        Assert.Contains("Melange.Results must not depend on Melange.Schematic, even indirectly: it opens any raw file on its own.", violations);
    }

    [Fact]
    public void Avalonia_below_the_UI_layer_is_reported()
    {
        var violations = DependencyRules.Check(Graph(new ProjectNode("Melange.Schematic", ["Melange.Core"], ["Avalonia.Base"])));

        Assert.Equal(["Melange.Schematic must not reference Avalonia.Base: only Melange.Controls and Melange.App may use Avalonia."], violations);
    }

    [Theory]
    [InlineData("Melange.Cli", "Melange.Simulation")]
    [InlineData("Melange.Cli", "Melange.Schematic")]
    [InlineData("Melange.App", "Melange.IO")]
    public void Front_ends_calling_lower_layers_directly_is_reported(string frontEnd, string lowerLayer)
    {
        var node = Valid.Single(p => p.Name == frontEnd);
        var violations = DependencyRules.Check(Graph(node with { ProjectReferences = [.. node.ProjectReferences, lowerLayer] }));

        var violation = Assert.Single(violations);
        Assert.StartsWith($"{frontEnd} must not reference {lowerLayer}", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Simulator_referencing_another_simulator_is_reported()
    {
        var violations = DependencyRules.Check(Graph(new ProjectNode("Melange.Simulators.Ngspice", "Melange.Simulation", "Melange.Simulators.LTspice")));

        Assert.Contains(violations, v => v.StartsWith("Melange.Simulators.Ngspice must not reference Melange.Simulators.LTspice", StringComparison.Ordinal));
        Assert.Contains("Melange.Simulators.Ngspice must not depend on Melange.Simulators.LTspice: simulator backends are independent of each other.", violations);
    }

    [Fact]
    public void Project_without_a_rule_is_reported()
    {
        var violations = DependencyRules.Check(Graph(new ProjectNode("Melange.Experimental", "Melange.Core")));

        var violation = Assert.Single(violations);
        Assert.StartsWith("Melange.Experimental has no dependency rule", violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Melange.Simulators.*", "Melange.Simulators.LTspice", true)]
    [InlineData("Melange.Simulators.*", "Melange.Simulation", false)]
    [InlineData("Melange.IO", "Melange.IO.Import", false)]
    [InlineData("Melange.IO", "Melange.IO", true)]
    public void Patterns_match_by_exact_name_or_prefix(string pattern, string name, bool expected)
    {
        Assert.Equal(expected, DependencyRules.Matches(pattern, name));
    }

    /// <summary>The valid graph with some projects replaced or added.</summary>
    private static ProjectGraph Graph(params ProjectNode[] overrides)
    {
        var names = overrides.Select(o => o.Name).ToHashSet();
        return new ProjectGraph(Valid.Where(p => !names.Contains(p.Name)).Concat(overrides));
    }
}
