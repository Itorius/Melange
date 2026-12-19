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
    public const int LayoutVersion = 4;

    private static readonly string[] HiddenAtStart = [WorkbenchIds.Log, WorkbenchIds.Problems, WorkbenchIds.Settings, WorkbenchIds.SimulationResults];

    private readonly DockSerializer _serializer = new();

    public WorkbenchController(Func<string, object?> contexts)
    {
        Factory = new WorkbenchFactory(contexts);
        Layout = CreateDefaultLayout();

        // Panes move under the user's hand too: dragged, closed, pinned or switched by their tabs.
        Factory.ActiveDockableChanged += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableAdded += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableRemoved += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableHidden += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableRestored += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockablePinned += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
        Factory.DockableUnpinned += (_, _) => OnPropertyChanged(nameof(ActiveLeftTool));
    }

    public WorkbenchFactory Factory { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveLeftTool))]
    public partial IRootDock Layout { get; private set; }

    /// <summary>The pane shown in the left dock: Results, Project or Library; null when none is.</summary>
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

    /// <summary>Brings a pane into view and makes it the active one, restoring it if it was hidden.</summary>
    public void Show(string id)
    {
        var dockable = Find(id) ?? throw new ArgumentException($"{id} is not a workbench pane.", nameof(id));
        if (Layout.HiddenDockables?.Contains(dockable) == true)
        {
            Factory.RestoreDockable(dockable);
        }

        if (dockable.Owner is IDock owner)
        {
            Factory.SetActiveDockable(dockable);
            Factory.SetFocusedDockable(owner, dockable);
        }

        OnPropertyChanged(nameof(ActiveLeftTool));
    }

    /// <summary>Hides a pane; <see cref="Show"/> brings it back where it was.</summary>
    public void Hide(string id)
    {
        if (Find(id) is { } dockable && Layout.HiddenDockables?.Contains(dockable) != true)
        {
            Factory.HideDockable(dockable);
            OnPropertyChanged(nameof(ActiveLeftTool));
        }
    }

    public bool IsVisible(string id) => Find(id) is { } dockable && Layout.HiddenDockables?.Contains(dockable) != true;

    /// <summary>Throws away the current layout, floating panes included, for the default one.</summary>
    public void ResetLayout()
    {
        CloseWindows(Layout);
        Layout = CreateDefaultLayout();
    }

    /// <summary>The layout as text, for the settings file.</summary>
    public string Save()
    {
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
