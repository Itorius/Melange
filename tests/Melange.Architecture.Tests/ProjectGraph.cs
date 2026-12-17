using System.Xml.Linq;

namespace Melange.Architecture.Tests;

/// <summary>The production projects under <c>src/</c> and what each one references.</summary>
public sealed class ProjectGraph
{
    public ProjectGraph(IEnumerable<ProjectNode> projects)
    {
        Projects = projects.ToDictionary(p => p.Name, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, ProjectNode> Projects { get; }

    /// <summary>All projects reachable from <paramref name="name"/> through project references, excluding itself.</summary>
    public IReadOnlySet<string> TransitiveReferences(string name)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([name]);
        while (stack.TryPop(out var current))
        {
            if (!Projects.TryGetValue(current, out var node))
            {
                continue;
            }

            foreach (var reference in node.ProjectReferences)
            {
                if (seen.Add(reference))
                {
                    stack.Push(reference);
                }
            }
        }

        seen.Remove(name);
        return seen;
    }

    public static ProjectGraph Load(string sourceDirectory)
    {
        var projects = Directory
            .EnumerateFiles(sourceDirectory, "*.csproj", SearchOption.AllDirectories)
            .Select(LoadProject);
        return new ProjectGraph(projects);
    }

    private static ProjectNode LoadProject(string path)
    {
        var document = XDocument.Load(path);
        var items = document.Descendants().Where(e => e.Name.LocalName is "ProjectReference" or "PackageReference");

        var projectReferences = new List<string>();
        var packageReferences = new List<string>();
        foreach (var item in items)
        {
            var include = item.Attribute("Include")?.Value;
            if (string.IsNullOrWhiteSpace(include))
            {
                continue;
            }

            if (item.Name.LocalName == "ProjectReference")
            {
                // Paths use '\' in the project files; normalise so this works on every OS.
                projectReferences.Add(Path.GetFileNameWithoutExtension(include.Replace('\\', '/')));
            }
            else
            {
                packageReferences.Add(include);
            }
        }

        return new ProjectNode(Path.GetFileNameWithoutExtension(path), projectReferences, packageReferences);
    }
}

public sealed record ProjectNode(string Name, IReadOnlyList<string> ProjectReferences, IReadOnlyList<string> PackageReferences)
{
    public ProjectNode(string name, params string[] projectReferences)
        : this(name, projectReferences, [])
    {
    }
}
