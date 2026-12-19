using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;

namespace Melange.App.Workbench;

/// <summary>
/// Builds the workbench layout: the Results, Project and Library panes on the left, documents in
/// the centre with Log and Problems below, the Inspector and Simulation panes on the right. Panes are plain Dock tools
/// whose context comes from <see cref="Contexts"/> by id, so a saved layout holds only Dock's own
/// types and is reattached to the live view models when it is loaded.
/// </summary>
public sealed class WorkbenchFactory(Func<string, object?> contexts) : Factory
{
    public Func<string, object?> Contexts { get; } = contexts ?? throw new ArgumentNullException(nameof(contexts));

    public override IRootDock CreateLayout()
    {
        Tool Pane(string id, string title) =>
            new() { Id = id, Title = title, CanClose = true, CanPin = true, CanFloat = true };

        var results = Pane(WorkbenchIds.Results, "Results");
        var project = Pane(WorkbenchIds.Project, "Project");
        var library = Pane(WorkbenchIds.Library, "Library");
        var inspector = Pane(WorkbenchIds.Inspector, "Inspector");
        var simulation = Pane(WorkbenchIds.Simulation, "Simulation");
        var log = Pane(WorkbenchIds.Log, "Log");
        var problems = Pane(WorkbenchIds.Problems, "Problems");
        var document = new Document { Id = WorkbenchIds.ResultsDocument, Title = "Results", CanClose = false, CanFloat = true };
        var schematic = new Document { Id = WorkbenchIds.SchematicDocument, Title = "Schematic", CanClose = false, CanFloat = true };
        var settings = new Document { Id = WorkbenchIds.Settings, Title = "Settings", CanClose = true, CanFloat = true };
        var simulationResults = new Document { Id = WorkbenchIds.SimulationResults, Title = "Simulation results", CanClose = true, CanFloat = true };

        var left = new ToolDock
        {
            Id = WorkbenchIds.LeftDock,
            Proportion = 0.2,
            Alignment = Alignment.Left,
            ActiveDockable = results,
            VisibleDockables = CreateList<IDockable>(results, project, library),
        };
        var documents = new DocumentDock
        {
            Id = WorkbenchIds.Documents,
            IsCollapsable = false,
            CanCreateDocument = false,
            ActiveDockable = document,
            VisibleDockables = CreateList<IDockable>(document, schematic, settings),
        };
        // Simulation results open beside the schematic, so the circuit and its waveforms are seen together.
        var side = new DocumentDock
        {
            Id = WorkbenchIds.SideDocuments,
            Proportion = 0.45,
            IsCollapsable = false,
            CanCreateDocument = false,
            ActiveDockable = simulationResults,
            VisibleDockables = CreateList<IDockable>(simulationResults),
        };
        var editors = new ProportionalDock
        {
            Id = WorkbenchIds.Editors,
            Orientation = Orientation.Horizontal,
            IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(documents, new ProportionalDockSplitter(), side),
        };
        var bottom = new ToolDock
        {
            Id = WorkbenchIds.BottomDock,
            Proportion = 0.25,
            Alignment = Alignment.Bottom,
            ActiveDockable = log,
            VisibleDockables = CreateList<IDockable>(log, problems),
        };
        var centre = new ProportionalDock
        {
            Id = WorkbenchIds.Centre,
            Orientation = Orientation.Vertical,
            IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(editors, new ProportionalDockSplitter(), bottom),
        };
        var right = new ToolDock
        {
            Id = WorkbenchIds.RightDock,
            Proportion = 0.2,
            Alignment = Alignment.Right,
            ActiveDockable = inspector,
            VisibleDockables = CreateList<IDockable>(inspector, simulation),
        };
        var main = new ProportionalDock
        {
            Id = WorkbenchIds.MainLayout,
            Orientation = Orientation.Horizontal,
            IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(left, new ProportionalDockSplitter(), centre, new ProportionalDockSplitter(), right),
        };

        var root = CreateRootDock();
        root.Id = WorkbenchIds.Root;
        root.IsCollapsable = false;
        root.ActiveDockable = main;
        root.DefaultDockable = main;
        root.VisibleDockables = CreateList<IDockable>(main);
        root.HiddenDockables = CreateList<IDockable>();
        root.LeftPinnedDockables = CreateList<IDockable>();
        root.RightPinnedDockables = CreateList<IDockable>();
        root.TopPinnedDockables = CreateList<IDockable>();
        root.BottomPinnedDockables = CreateList<IDockable>();
        return root;
    }

    public override void InitLayout(IDockable layout)
    {
        // Closing a pane hides it; View > the pane brings it back where it was.
        HideToolsOnClose = true;
        HideDocumentsOnClose = true;
        ContextLocator = WorkbenchIds.Dockables.ToDictionary(id => id, id => (Func<object?>)(() => Contexts(id)));
        HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
        {
            [nameof(IDockWindow)] = () => new HostWindow(),
        };
        base.InitLayout(layout);
    }
}
