using System.ComponentModel;
using Melange.Application;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

internal sealed class ProjectTools(ToolContext context)
{
    [McpServerTool(Name = "open_project", Title = "Open project", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Opens a Melange project (.mproj) in the project folder, or makes a new empty one with one sheet named Main. Not needed when get_project already shows one.")]
    public async Task<string> OpenProject(
        [Description("The project file, relative to the project folder.")] string path,
        [Description("Make a new project with this name.")] bool create = false,
        CancellationToken cancellationToken = default)
    {
        await context.Host.OpenAsync(path, create, cancellationToken).ConfigureAwait(false);
        return GetProject();
    }

    [McpServerTool(Name = "get_project", Title = "Get project", ReadOnly = true, OpenWorld = false)]
    [Description("The open project: its sheets, simulation profiles, own models, its own copies of imported parts, simulator and whether it has unsaved changes.")]
    public string GetProject()
    {
        if (context.Host.Session is null)
        {
            return AgentJson.Write(new
            {
                Project = (string?)null,
                Message = "No project is open. Open one with open_project, or make one with create.",
                Projects = context.Host.Projects(),
            });
        }

        var session = context.Session;
        var project = session.Project;
        return AgentJson.Write(new
        {
            Project = project.Name,
            File = session.Path is { } path ? Path.GetFileName(path) : null,
            UnsavedChanges = session.IsDirty,
            Sheets = Sheets(session),
            Profiles = project.Profiles.Select(p => p.Name),
            ActiveProfile = session.ActiveProfile?.Name,
            Models = SchematicTools.Any(session.Schematic.Models.Select(m => new { m.Name, Kind = m.IsSubcircuit ? "subcircuit" : m.Type, m.Text })),
            KeptParts = SchematicTools.Any(session.Schematic.Parts.Select(p => p.Reference.ToString())),
            Simulator = context.Host.Simulators.All.Count == 0 ? null : context.Backend().Id,
            Expressions = project.Expressions.Count == 0 ? null : project.Expressions.Select(e => new { e.Name, e.Formula }),
        });
    }

    [McpServerTool(Name = "list_sheets", Title = "List sheets", ReadOnly = true, OpenWorld = false)]
    [Description("The sheets of the project, with how many parts each has and whether it is used as a block on another sheet.")]
    public string ListSheets() => AgentJson.Write(new { Sheets = Sheets(context.Session) });

    [McpServerTool(Name = "save_project", Title = "Save project", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Saves the project to its file. Changes are not on disk before this; runs do not need it.")]
    public async Task<string> SaveProject()
    {
        _ = context.Folder; // says what to do when it never had a file
        await context.Host.SaveAsync().ConfigureAwait(false);
        return AgentJson.Write(new { Saved = Path.GetFileName(context.Session.Path) });
    }

    private static IEnumerable<object> Sheets(DocumentSession session)
    {
        var hierarchy = Schematic.Hierarchy.SheetHierarchy.Of(session.Schematic);
        return session.Schematic.Sheets.Select(s => new
        {
            s.Name,
            Id = s.Id.ToString(),
            Parts = s.Components.Count(),
            UsedAsBlock = hierarchy.IsBlock(s.Id) ? true : (bool?)null,
        });
    }
}
