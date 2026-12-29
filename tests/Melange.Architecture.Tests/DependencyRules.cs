namespace Melange.Architecture.Tests;

/// <summary>
/// The project dependency rules from docs/architecture/02-solution-layout.md.
/// A pattern ending in <c>.*</c> matches every project with that prefix.
/// </summary>
public static class DependencyRules
{
    private const string LayoutDoc = "docs/architecture/02-solution-layout.md";

    // The domain projects that a higher layer may reference directly.
    private static readonly string[] Domain =
    [
        "Melange.Core", "Melange.Schematic", "Melange.Library", "Melange.Analysis",
        "Melange.Netlist", "Melange.Results", "Melange.Simulation", "Melange.Formats.*",
    ];

    /// <summary>Which projects each project may reference directly.</summary>
    public static IReadOnlyDictionary<string, string[]> AllowedReferences { get; } = new Dictionary<string, string[]>
    {
        ["Melange.Core"] = [],
        ["Melange.Schematic"] = ["Melange.Core"],
        ["Melange.Library"] = ["Melange.Core"],
        ["Melange.Analysis"] = ["Melange.Core"],
        ["Melange.Netlist"] = ["Melange.Core", "Melange.Schematic", "Melange.Library", "Melange.Analysis"],
        ["Melange.Results"] = ["Melange.Core"],
        ["Melange.Simulation"] = ["Melange.Core", "Melange.Netlist", "Melange.Results"],
        ["Melange.Simulators.*"] = Domain,
        ["Melange.SimHost"] = ["Melange.Core"],
        ["Melange.Formats.*"] = ["Melange.Core"],
        ["Melange.IO"] = ["Melange.Core", "Melange.Schematic", "Melange.Library", "Melange.Analysis"],
        ["Melange.IO.Import"] = ["Melange.Core", "Melange.IO", "Melange.Schematic", "Melange.Library", "Melange.Analysis", "Melange.Formats.*"],
        ["Melange.Application"] = [.. Domain, "Melange.IO", "Melange.IO.Import"],
        ["Melange.Controls"] = ["Melange.Core", "Melange.Schematic", "Melange.Library", "Melange.Results"],
        // Front ends call Application for every use case; as composition roots they may also
        // reference simulator backends, to register them.
        ["Melange.App"] = ["Melange.Application", "Melange.Controls", "Melange.Mcp", "Melange.Simulators.*"],
        ["Melange.Cli"] = ["Melange.Application", "Melange.Mcp", "Melange.Simulators.*"],
        // Draws sheets and plots for the agent with the controls that draw them for the user.
        ["Melange.Mcp"] = ["Melange.Application", "Melange.Controls"],
    };

    /// <summary>The only projects that may reference Avalonia packages.</summary>
    public static IReadOnlyList<string> UiProjects { get; } = ["Melange.Controls", "Melange.App"];

    public static IReadOnlyList<string> Check(ProjectGraph graph)
    {
        var violations = new List<string>();

        foreach (var project in graph.Projects.Values.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var allowed = AllowedReferences.FirstOrDefault(rule => Matches(rule.Key, project.Name)).Value;
            if (allowed is null)
            {
                violations.Add($"{project.Name} has no dependency rule. Add it to {nameof(DependencyRules)} and {LayoutDoc}.");
                continue;
            }

            foreach (var reference in project.ProjectReferences.Where(r => !allowed.Any(a => Matches(a, r))))
            {
                violations.Add($"{project.Name} must not reference {reference} (allowed: {Describe(allowed)}; see {LayoutDoc}).");
            }

            if (!UiProjects.Contains(project.Name))
            {
                foreach (var package in project.PackageReferences.Where(IsAvalonia))
                {
                    violations.Add($"{project.Name} must not reference {package}: only {string.Join(" and ", UiProjects)} may use Avalonia.");
                }
            }
        }

        // The direct rules imply these, but they are stated in the plan on their own, so they are
        // checked transitively too and stay true if the table above is ever loosened.
        if (graph.Projects.ContainsKey("Melange.Results") &&
            graph.TransitiveReferences("Melange.Results").Contains("Melange.Schematic"))
        {
            violations.Add("Melange.Results must not depend on Melange.Schematic, even indirectly: it opens any raw file on its own.");
        }

        foreach (var simulator in graph.Projects.Keys.Where(n => Matches("Melange.Simulators.*", n)).Order(StringComparer.Ordinal))
        {
            foreach (var other in graph.TransitiveReferences(simulator).Where(n => Matches("Melange.Simulators.*", n)).Order(StringComparer.Ordinal))
            {
                violations.Add($"{simulator} must not depend on {other}: simulator backends are independent of each other.");
            }
        }

        return violations;
    }

    public static bool Matches(string pattern, string projectName) =>
        pattern.EndsWith(".*", StringComparison.Ordinal)
            ? projectName.StartsWith(pattern[..^1], StringComparison.Ordinal)
            : string.Equals(pattern, projectName, StringComparison.Ordinal);

    private static bool IsAvalonia(string package) =>
        package.Equals("Avalonia", StringComparison.OrdinalIgnoreCase) ||
        package.StartsWith("Avalonia.", StringComparison.OrdinalIgnoreCase) ||
        // Dock (docking panes) is built on Avalonia.
        package.StartsWith("Dock.", StringComparison.OrdinalIgnoreCase);

    private static string Describe(string[] allowed) => allowed.Length == 0 ? "nothing" : string.Join(", ", allowed);
}
