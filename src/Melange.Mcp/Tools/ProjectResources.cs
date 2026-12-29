using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

/// <summary>Read-only views of the project, for clients that prefer resources to tools.</summary>
internal sealed class ProjectResources(ProjectTools project, SchematicTools schematic, SimulationTools simulation)
{
    [McpServerResource(UriTemplate = "melange://project", Name = "project", Title = "Project", MimeType = "application/json")]
    [Description("The open project: sheets, profiles and simulator.")]
    public string Project() => project.GetProject();

    [McpServerResource(UriTemplate = "melange://sheets/{id}", Name = "sheet", Title = "Sheet", MimeType = "application/json")]
    [Description("What is on a sheet, by its id or name.")]
    public string Sheet(string id) => schematic.GetSheet(id);

    [McpServerResource(UriTemplate = "melange://runs/{id}/log", Name = "run-log", Title = "Run log", MimeType = "text/plain")]
    [Description("The simulator's log of a run.")]
    public string RunLog(string id) => simulation.ReadLog(id, 1000);
}
