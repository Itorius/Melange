using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Serializer.SystemTextJson;

namespace Melange.App.Workbench;

/// <summary>
/// The workbench's layout: building the default one, showing and focusing panes, and saving and
/// restoring the layout between runs. A saved layout that is from another version, cannot be
/// read or lacks a pane is dropped for the default.
/// </summary>
public sealed partial class WorkbenchController : ObservableObject
{
    /// <summary>The layout format; a saved layout of another version is not used.</summary>
    public const int LayoutVersion = 6;

    private static readonly string[] HiddenAtStart = [WorkbenchIds.Log, WorkbenchIds.Problems, WorkbenchIds.Results];

    private readonly DockSerializer _serializer = new();

    public WorkbenchController(Func<string, object?> contexts)
    {
        Factory = new WorkbenchFactory(contexts);
        Layout = CreateDefaultLayout();

        // Panes move under the user's hand too: dragged, closed, pinned or switched by their tabs.
        Factory.ActiveDockableChanged += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableAdded += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableRemoved += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableHidden += (_, e) =>
        {
            KeepHiddenPane(e.Dockable);
            OnPropertyChanged(nameof(ActiveLeftTool));
        };
        Factory.DockableRestored += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockablePinned += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableUnpinned += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
    }

    public WorkbenchFactory Factory { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveLeftTool))]
    public partial IRootDock Layout { get; private set; }

    /// <summary>The pane shown in the left dock: Project or Library; null when none is.</summary>
    public string? ActiveLeftTool
    {
        get
        {
            var left = Factory.FindDockable(Layout, d => d.Id == WorkbenchIds.LeftDock) as IDock;
            return left?.VisibleDockables?.Count > 0 ? left.ActiveDockable?.Id : null;
        }
    }

    /// <summary>Why the saved layout was not used; null when it was, or there was none.</summary>
    public string? RestoreWarning { get; private set; }

    /// <summary>Finds a pane wherever it is: docked, hidden, pinned or floating.</summary>
    public IDockable? Find(string id)
    {
        var found = Factory.FindDockable(Layout, d => d.Id == id);
        if (found is not null)
        {
            return found;
        }

        IEnumerable<IDockable> elsewhere =
        [
            .. Layout.HiddenDockables ?? [],
            .. Layout.LeftPinnedDockables ?? [],
            .. Layout.RightPinnedDockables ?? [],
            .. Layout.TopPinnedDockables ?? [],
            .. Layout.BottomPinnedDockables ?? [],
        ];
        return elsewhere.FirstOrDefault(d => d.Id == id);
    }

    /// <summary>
    /// Brings a pane into view and makes it the active one, restoring it if it was hidden. A pane that is nowhere in
    /// the layout is made again, so a pane of <see cref="WorkbenchIds.Dockables"/> can always be shown.
    /// </summary>
    public void Show(string id)
    {
        var dockable = Find(id);
        if (dockable is null)
        {
            var (pane, home) = DefaultPane(id);
            Factory.AddDockable(home, pane);
            dockable = pane;
        }
        else if (Layout.HiddenDockables?.Contains(dockable) == true)
        {
            // Dock remembers where a hidden pane came from only until the layout is saved, and drops a pane without that.
            if (dockable.OriginalOwner is not IDock origin || !IsInLayout(origin))
            {
                dockable.OriginalOwner = DefaultPane(id).Home;
            }

            Factory.RestoreDockable(dockable);
        }

        if (dockable.Owner is IDock owner)
        {
            Factory.SetActiveDockable(dockable);
            Factory.SetFocusedDockable(owner, dockable);
        }

        OnPropertyChanged(nameof(ActiveLeftTool));
        PaneShown?.Invoke(this, id);
    }

    /// <summary>Raised when <see cref="Show"/> brought a pane into view, with its id.</summary>
    public event EventHandler<string>? PaneShown;

    /// <summary>Hides a pane; <see cref="Show"/> brings it back where it was.</summary>
    public void Hide(string id)
    {
        if (Find(id) is { } dockable && Layout.HiddenDockables?.Contains(dockable) != true)
        {
            Factory.HideDockable(dockable);
            OnPropertyChanged(nameof(ActiveLeftTool));
        }
    }

    /// <summary>
    /// Shows a pane, or, when it is the one shown in its dock, closes the dock: what the buttons of the activity rail
    /// and the status bar do.
    /// </summary>
    public void Toggle(string id)
    {
        if (!IsShown(id) || Find(id)?.Owner is not IDock { VisibleDockables: { } panes })
        {
            Show(id);
            return;
        }

        foreach (var pane in panes.Where(p => p.Id is not null).ToList())
        {
            Hide(pane.Id);
        }
    }

    /// <summary>Whether a pane is in the layout and the one its dock shows.</summary>
    public bool IsShown(string id) => IsVisible(id) && Find(id) is { Owner: IDock owner } pane && owner.ActiveDockable == pane;

    /// <summary>The pane that has the window to itself; null when none does.</summary>
    [ObservableProperty]
    public partial string? Maximized { get; private set; }

    private IReadOnlyList<(string Id, bool Active)> _beforeMaximized = [];
    private IReadOnlyList<(IDock Dock, double Proportion)> _proportions = [];

    /// <summary>Hides every pane but this one, or brings those panes back.</summary>
    public void ToggleMaximized(string id)
    {
        if (Maximized == id)
        {
            RestorePanes();
            return;
        }

        RestorePanes();
        Show(id);
        _beforeMaximized = [.. WorkbenchIds.Dockables.Where(other => other != id && IsVisible(other) && Factory.FindDockable(Layout, d => d.Id == other) is not null).Select(other => (other, IsShown(other)))];
        _proportions = [.. Docks().Select(d => (d, d.Proportion))];
        foreach (var (other, _) in _beforeMaximized)
        {
            Hide(other);
        }

        Maximized = id;
    }

    /// <summary>Ends <see cref="ToggleMaximized"/>: the hidden panes come back, the ones that were in front in front.</summary>
    private void RestorePanes()
    {
        if (Maximized is not { } maximized)
        {
            return;
        }

        Maximized = null;
        foreach (var (id, _) in _beforeMaximized.OrderBy(p => p.Active))
        {
            Show(id);
        }

        _beforeMaximized = [];
        Show(maximized);
        foreach (var (dock, proportion) in _proportions)
        {
            dock.Proportion = proportion;
        }

        _proportions = [];
    }

    /// <summary>The docks of the main window that share its space.</summary>
    private IEnumerable<IDock> Docks()
    {
        static IEnumerable<IDock> Of(IDock dock) => (dock.VisibleDockables ?? []).OfType<IDock>().SelectMany(d => Of(d).Prepend(d));
        return Of(Layout);
    }

    public bool IsVisible(string id) => Find(id) is { } dockable && Layout.HiddenDockables?.Contains(dockable) != true;

    /// <summary>Throws away the current layout, floating panes included, for the default one.</summary>
    public void ResetLayout()
    {
        CloseWindows(Layout);
        Maximized = null;
        _beforeMaximized = [];
        Layout = CreateDefaultLayout();
    }

    /// <summary>The layout as text, for the settings file.</summary>
    public string Save()
    {
        RestorePanes();
        foreach (var window in Layout.Windows ?? [])
        {
            window.Save();
        }

        var document = new JsonObject
        {
            ["version"] = LayoutVersion,
            ["layout"] = JsonNode.Parse(_serializer.Serialize(Layout)),
        };
        return document.ToJsonString();
    }

    /// <summary>
    /// Uses a layout saved by <see cref="Save"/>. Returns false, keeping the current layout and
    /// setting <see cref="RestoreWarning"/>, when it cannot be used.
    /// </summary>
    public bool Restore(string? saved)
    {
        RestoreWarning = null;
        if (string.IsNullOrWhiteSpace(saved))
        {
            return false;
        }

        IRootDock? layout;
        try
        {
            var document = JsonNode.Parse(saved);
            if (document?["version"]?.GetValue<int>() != LayoutVersion || document["layout"] is not { } node)
            {
                RestoreWarning = "The saved window layout is from another version of Melange; the default layout is used.";
                return false;
            }

            layout = _serializer.Deserialize<IRootDock>(node.ToJsonString());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            RestoreWarning = $"The saved window layout could not be read ({e.Message}); the default layout is used.";
            return false;
        }

        if (layout is null || WorkbenchIds.Dockables.FirstOrDefault(id => !Contains(layout, id)) is { } missing)
        {
            RestoreWarning = "The saved window layout is incomplete; the default layout is used.";
            return false;
        }

        CloseWindows(Layout);
        Factory.InitLayout(layout);
        Layout = layout;
        return true;
    }

    /// <summary>Gives every pane its context again, after the contexts have changed.</summary>
    public void RefreshContexts()
    {
        foreach (var id in WorkbenchIds.Dockables)
        {
            if (Find(id) is { } dockable)
            {
                dockable.Context = Factory.Contexts(id);
            }
        }
    }

    /// <summary>
    /// A new pane as the default layout has it, and the dock of the current layout it belongs in: the one it has in the
    /// default layout, or the documents when the user's changes have removed that.
    /// </summary>
    private (IDockable Pane, IDock Home) DefaultPane(string id)
    {
        var defaults = Factory.CreateLayout();
        if (!WorkbenchIds.Dockables.Contains(id)
            || Factory.FindDockable(defaults, d => d.Id == id) is not { } pane
            || Factory.FindDockable(defaults, d => d is IDock dock && dock.VisibleDockables?.Contains(pane) == true) is not { } owner)
        {
            throw new ArgumentException($"{id} is not a workbench pane.", nameof(id));
        }

        var home = Factory.FindDockable(Layout, d => d is IDock && d.Id == owner.Id)
            ?? Factory.FindDockable(Layout, d => d is IDock && d.Id == WorkbenchIds.Documents)
            ?? throw new InvalidOperationException("The layout has no documents dock.");
        return (pane, (IDock)home);
    }

    private bool IsInLayout(IDock dock) => Factory.FindDockable(Layout, d => ReferenceEquals(d, dock)) is not null;

    /// <summary>
    /// Dock lists a pane that is hidden while it floats in the floating window, and loses it with that window; the main
    /// layout keeps it instead.
    /// </summary>
    private void KeepHiddenPane(IDockable? dockable)
    {
        if (dockable?.Owner is IRootDock { Window: not null } floating && floating.HiddenDockables?.Remove(dockable) == true)
        {
            Layout.HiddenDockables ??= Factory.CreateList<IDockable>();
            Layout.HiddenDockables.Add(dockable);
            dockable.Owner = Layout;
        }
    }

    private IRootDock CreateDefaultLayout()
    {
        var layout = Factory.CreateLayout();
        Factory.InitLayout(layout);
        foreach (var id in HiddenAtStart)
        {
            if (Factory.FindDockable(layout, d => d.Id == id) is { } dockable)
            {
                Factory.HideDockable(dockable);
            }
        }

        return layout;
    }

    private bool Contains(IRootDock layout, string id) =>
        Factory.FindDockable(layout, d => d.Id == id) is not null
        || new[] { layout.HiddenDockables, layout.LeftPinnedDockables, layout.RightPinnedDockables, layout.TopPinnedDockables, layout.BottomPinnedDockables }
            .Any(list => list?.Any(d => d.Id == id) == true);

    private static void CloseWindows(IRootDock layout)
    {
        foreach (var window in layout.Windows?.ToList() ?? [])
        {
            window.Exit();
        }
    }
}
