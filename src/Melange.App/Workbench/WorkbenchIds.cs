namespace Melange.App.Workbench;

/// <summary>The ids of the workbench's docks and panes; saved layouts refer to them.</summary>
public static class WorkbenchIds
{
    public const string Root = "Root";
    public const string MainLayout = "MainLayout";
    public const string Centre = "Centre";
    public const string LeftDock = "LeftDock";
    public const string RightDock = "RightDock";
    public const string BottomDock = "BottomDock";
    public const string Documents = "Documents";
    public const string SideDocuments = "SideDocuments";
    public const string Editors = "Editors";

    public const string Results = "Results";
    public const string Project = "Project";
    public const string Library = "Library";
    public const string Inspector = "Inspector";
    public const string Simulation = "Simulation";
    public const string Log = "Log";
    public const string Problems = "Problems";
    public const string Settings = "Settings";
    public const string SchematicDocument = "SchematicDocument";

    /// <summary>The panes of the left dock, which the activity rail switches between.</summary>
    public static IReadOnlyList<string> LeftTools { get; } = [Project, Library];

    /// <summary>Every pane and document a layout must have, visible or hidden.</summary>
    public static IReadOnlyList<string> Dockables { get; } = [Project, Library, Inspector, Simulation, Log, Problems, SchematicDocument, Settings, Results];
}
