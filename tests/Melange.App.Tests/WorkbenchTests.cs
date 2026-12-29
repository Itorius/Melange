using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Dock.Model.Core;
using Melange.App.Commands;
using Melange.App.Views;
using Melange.App.Workbench;

namespace Melange.App.Tests;

public sealed class WorkbenchTests
{
    private static WorkbenchController Controller() => new(id => id);

    [Fact]
    public Task The_default_layout_shows_the_project_and_the_schematic() => Headless.RunAsync(() =>
    {
        var workbench = Controller();

        Assert.Equal(WorkbenchIds.Project, workbench.ActiveLeftTool);
        Assert.True(workbench.IsVisible(WorkbenchIds.SchematicDocument));
        Assert.True(workbench.IsVisible(WorkbenchIds.Inspector));
        Assert.False(workbench.IsVisible(WorkbenchIds.Log));
        Assert.False(workbench.IsVisible(WorkbenchIds.Problems));
        Assert.All(WorkbenchIds.Dockables, id => Assert.Equal(id, workbench.Find(id)!.Context));
    });

    [Fact]
    public Task Showing_a_hidden_pane_puts_it_back_in_its_dock() => Headless.RunAsync(() =>
    {
        var workbench = Controller();

        workbench.Show(WorkbenchIds.Log);

        var log = workbench.Find(WorkbenchIds.Log)!;
        Assert.True(workbench.IsVisible(WorkbenchIds.Log));
        Assert.Equal(WorkbenchIds.BottomDock, log.Owner!.Id);
        Assert.Same(log, ((IDock)log.Owner).ActiveDockable);

        workbench.Hide(WorkbenchIds.Log);
        Assert.False(workbench.IsVisible(WorkbenchIds.Log));
    });

    [Fact]
    public Task Closing_a_pane_hides_it_so_it_can_come_back() => Headless.RunAsync(() =>
    {
        var workbench = Controller();
        var inspector = workbench.Find(WorkbenchIds.Inspector)!;

        workbench.Factory.CloseDockable(inspector);

        Assert.False(workbench.IsVisible(WorkbenchIds.Inspector));
        workbench.Show(WorkbenchIds.Inspector);
        Assert.Equal(WorkbenchIds.RightDock, inspector.Owner!.Id);
    });

    public static TheoryData<string> Panes => [.. WorkbenchIds.Dockables];

    [Theory]
    [MemberData(nameof(Panes))]
    public Task A_pane_hidden_in_a_saved_layout_can_be_shown_again(string id) => Headless.RunAsync(() =>
    {
        // Dock does not save which dock a hidden pane came from: showing it lost it, and showing it once more crashed the app.
        var before = Controller();
        var home = Owner(before.Factory.CreateLayout(), id);
        before.Hide(id);
        var workbench = Controller();
        Assert.True(workbench.Restore(before.Save()), workbench.RestoreWarning);
        Assert.False(workbench.IsVisible(id));

        workbench.Show(id);
        workbench.Show(id);

        var pane = workbench.Find(id)!;
        Assert.True(workbench.IsVisible(id));
        Assert.Equal(home, pane.Owner!.Id);
        Assert.Same(pane, ((IDock)pane.Owner).ActiveDockable);
        Assert.Equal(id, pane.Context);

        string? Owner(IDock dock, string pane) =>
            dock.VisibleDockables!.Any(d => d.Id == pane) ? dock.Id : dock.VisibleDockables!.OfType<IDock>().Select(d => Owner(d, pane)).FirstOrDefault(o => o is not null);
    });

    [Fact]
    public Task A_pane_closed_while_it_floats_can_be_shown_again() => Headless.RunAsync(() =>
    {
        var workbench = Controller();
        workbench.Show(WorkbenchIds.Results);
        workbench.Factory.FloatDockable(workbench.Find(WorkbenchIds.Results)!);
        workbench.Factory.CloseDockable(workbench.Find(WorkbenchIds.Results)!);
        Assert.False(workbench.IsVisible(WorkbenchIds.Results));

        var restored = Controller();
        Assert.True(restored.Restore(workbench.Save()), restored.RestoreWarning);

        foreach (var each in new[] { workbench, restored })
        {
            each.Show(WorkbenchIds.Results);
            Assert.True(each.IsVisible(WorkbenchIds.Results));
            Assert.Equal(WorkbenchIds.ResultsDock, each.Find(WorkbenchIds.Results)!.Owner!.Id);
            each.ResetLayout();
        }
    });

    [Fact]
    public Task A_pane_missing_from_the_layout_is_made_again() => Headless.RunAsync(() =>
    {
        var workbench = Controller();
        workbench.Factory.RemoveDockable(workbench.Find(WorkbenchIds.Library)!, collapse: true);
        Assert.Null(workbench.Find(WorkbenchIds.Library));

        workbench.Show(WorkbenchIds.Library);

        var library = workbench.Find(WorkbenchIds.Library)!;
        Assert.Equal(WorkbenchIds.LeftDock, library.Owner!.Id);
        Assert.Equal(WorkbenchIds.Library, library.Context);
        Assert.Throws<ArgumentException>(() => workbench.Show("NoSuchPane"));
    });

    [Fact]
    public Task The_left_pane_follows_the_shown_tool() => Headless.RunAsync(() =>
    {
        var workbench = Controller();
        var changes = new List<string?>();
        workbench.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkbenchController.ActiveLeftTool))
            {
                changes.Add(workbench.ActiveLeftTool);
            }
        };

        workbench.Show(WorkbenchIds.Library);
        Assert.Equal(WorkbenchIds.Library, workbench.ActiveLeftTool);
        Assert.Contains(WorkbenchIds.Library, changes);

        foreach (var id in WorkbenchIds.LeftTools)
        {
            workbench.Hide(id);
        }

        Assert.Null(workbench.ActiveLeftTool);
    });

    [Fact]
    public Task Results_open_below_the_schematic_and_either_can_have_the_window() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.Results);
        window.Workbench.Show(WorkbenchIds.Simulation);
        window.Settle();
        var schematic = window.GetVisualDescendants().OfType<SchematicEditorView>().Single();
        var results = window.GetVisualDescendants().OfType<ResultsView>().Single();
        Rect In(Control view) => new(view.TranslatePoint(default, window)!.Value, view.Bounds.Size);
        Assert.True(In(results).Top > In(schematic).Bottom);
        Assert.Equal(In(schematic).Width, In(results).Width, 2.0);
        Assert.True(In(results).Width > 700, $"{In(results)}");
        var split = In(results).Height;

        Assert.True(window.Commands.Execute(AppCommands.MaximizeResults));
        window.Settle();
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.SchematicDocument));
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.Project));
        Assert.True(window.GetVisualDescendants().OfType<ResultsView>().Single().Bounds.Height > 700);

        Assert.True(window.Commands.Execute(AppCommands.MaximizeResults));
        window.Settle();
        Assert.True(window.Workbench.IsVisible(WorkbenchIds.SchematicDocument));
        Assert.True(window.Workbench.IsShown(WorkbenchIds.Project));
        Assert.True(window.Workbench.IsShown(WorkbenchIds.Simulation));
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.Log));
        Assert.Equal(split, window.GetVisualDescendants().OfType<ResultsView>().Single().Bounds.Height, 2.0);
        window.Close();
    });

    [Fact]
    public Task A_saved_layout_comes_back_with_its_floating_pane() => Headless.RunAsync(() =>
    {
        var workbench = Controller();
        workbench.Show(WorkbenchIds.Problems);
        workbench.Show(WorkbenchIds.Project);
        workbench.Factory.FloatDockable(workbench.Find(WorkbenchIds.Inspector)!);
        Assert.Single(workbench.Layout.Windows!);
        var saved = workbench.Save();
        workbench.ResetLayout();
        Assert.Empty(workbench.Layout.Windows ?? []);

        var restored = Controller();
        Assert.True(restored.Restore(saved), restored.RestoreWarning);

        Assert.Null(restored.RestoreWarning);
        Assert.Equal(WorkbenchIds.Project, restored.ActiveLeftTool);
        Assert.True(restored.IsVisible(WorkbenchIds.Problems));
        Assert.False(restored.IsVisible(WorkbenchIds.Log));
        var window = Assert.Single(restored.Layout.Windows!);
        Assert.NotNull(restored.Factory.FindDockable(window.Layout!, d => d.Id == WorkbenchIds.Inspector));
        Assert.All(WorkbenchIds.Dockables, id => Assert.Equal(id, restored.Find(id)!.Context));
        restored.ResetLayout();
    });

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":0,\"layout\":{}}")]
    [InlineData("{\"version\":1}")]
    public Task A_layout_that_cannot_be_used_leaves_the_default(string saved) => Headless.RunAsync(() =>
    {
        var workbench = Controller();
        var layout = workbench.Layout;

        Assert.False(workbench.Restore(saved));

        Assert.NotNull(workbench.RestoreWarning);
        Assert.Same(layout, workbench.Layout);
    });

    [Fact]
    public Task A_layout_missing_a_pane_leaves_the_default() => Headless.RunAsync(() =>
    {
        var other = Controller();
        other.Factory.RemoveDockable(other.Find(WorkbenchIds.Library)!, collapse: true);
        var workbench = Controller();

        Assert.False(workbench.Restore(other.Save()));

        Assert.Contains("incomplete", workbench.RestoreWarning, StringComparison.Ordinal);
        Assert.True(workbench.IsVisible(WorkbenchIds.Library));
    });

    [Fact]
    public Task No_saved_layout_is_no_warning() => Headless.RunAsync(() =>
    {
        var workbench = Controller();

        Assert.False(workbench.Restore(null));
        Assert.Null(workbench.RestoreWarning);
    });

    [Fact]
    public Task The_view_menu_and_the_rail_show_panes_in_the_window() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.Settle();
        Assert.Contains("active", window.Named<Button>("RailProject").Classes);

        Assert.True(window.Commands.Execute(AppCommands.ShowLog));
        // The schematic alone and the rail's panes have no tabs; the Inspector and the simulation setup do.
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Dock.Avalonia.Controls.DocumentTabStrip>(), t => t.IsEffectivelyVisible);
        Assert.Single(window.GetVisualDescendants().OfType<Dock.Avalonia.Controls.ToolTabStrip>(), t => t.IsEffectivelyVisible);

        window.Named<Button>("RailLibrary").Command!.Execute("toggle");
        window.Settle();
        Assert.Contains("active", window.Named<Button>("RailLibrary").Classes);
        Assert.DoesNotContain("active", window.Named<Button>("RailProject").Classes);
        window.Named<Button>("RailProject").Command!.Execute(null);
        window.Settle();

        Assert.True(window.Workbench.IsVisible(WorkbenchIds.Log));
        Assert.Contains("active", window.Named<Button>("RailProject").Classes);
        Assert.Contains(window.GetVisualDescendants().OfType<ProjectPane>(), pane => pane.IsEffectivelyVisible);
        Assert.Contains(window.GetVisualDescendants().OfType<LogPane>(), pane => pane.IsEffectivelyVisible);

        // Clicked again, the rail's button closes the pane, and so does the status bar's.
        window.Named<Button>("RailProject").Command!.Execute("toggle");
        window.Named<Button>("StatusLog").Command!.Execute("toggle");
        window.Settle();
        Assert.Null(window.Workbench.ActiveLeftTool);
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.Log));
        window.Named<Button>("StatusProblems").Command!.Execute("toggle");
        window.Settle();
        Assert.True(window.Workbench.IsShown(WorkbenchIds.Problems));

        Assert.True(window.Commands.Execute(AppCommands.ResetLayout));
        window.Settle();
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.Log));
        Assert.Contains("active", window.Named<Button>("RailProject").Classes);
        window.Close();
    });
}
