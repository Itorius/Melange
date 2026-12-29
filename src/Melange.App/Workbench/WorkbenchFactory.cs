using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;

namespace Melange.App.Workbench;

/// <summary>
/// Builds the workbench layout: the Project and Library panes on the left; the schematic in the centre with the results
/// and then Log and Problems below it; the Inspector and the simulation setup on the right. Panes are plain Dock tools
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

        var project = Pane(WorkbenchIds.Project, "Project");
        var library = Pane(WorkbenchIds.Library, "Library");
        var inspector = Pane(WorkbenchIds.Inspector, "Inspector");
        var simulation = Pane(WorkbenchIds.Simulation, "Simulation setup");
        var log = Pane(WorkbenchIds.Log, "Log");
        var problems = Pane(WorkbenchIds.Problems, "Problems");
        var schematic = new Document { Id = WorkbenchIds.SchematicDocument, Title = "Schematic", CanClose = false, CanFloat = true };
        var results = new Document { Id = WorkbenchIds.Results, Title = "Results", CanClose = true, CanFloat = true };

        var left = new ToolDock
        {
            Id = WorkbenchIds.LeftDock,
            Proportion = 0.17,
            Alignment = Alignment.Left,
            ActiveDockable = project,
            VisibleDockables = CreateList<IDockable>(project, library),
        };
        var documents = new DocumentDock
        {
            Id = WorkbenchIds.Documents,
            CanCreateDocument = false,
            ActiveDockable = schematic,
            VisibleDockables = CreateList<IDockable>(schematic),
        };
        // Results open below the schematic at its full width, so the circuit and its waveforms are seen together.
        var resultsDock = new DocumentDock
        {
            Id = WorkbenchIds.ResultsDock,
            Proportion = 0.48,
            CanCreateDocument = false,
            ActiveDockable = results,
            VisibleDockables = CreateList<IDockable>(results),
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
            VisibleDockables = CreateList<IDockable>(documents, new ProportionalDockSplitter(), resultsDock, new ProportionalDockSplitter(), bottom),
        };
        var right = new ToolDock
        {
            Id = WorkbenchIds.RightDock,
            Proportion = 0.24,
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

    /// <summary>
    /// The docks of the default layout stay in it when their last pane is hidden or floated; they take no space while
    /// they are empty, and the pane comes back to its place. Docks the user made by dragging go with their last pane.
    /// </summary>
    public override void CollapseDock(IDock dock)
    {
        if (dock?.Id is WorkbenchIds.LeftDock or WorkbenchIds.RightDock or WorkbenchIds.BottomDock or WorkbenchIds.Documents or WorkbenchIds.ResultsDock)
        {
            return;
        }

        base.CollapseDock(dock!);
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
