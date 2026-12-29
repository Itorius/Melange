using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="ProjectPaneViewModel"/>: double click or Enter opens, F2 renames, Delete deletes, and a right click lists the rest. Several runs can be selected to compare or delete them.</summary>
public sealed partial class ProjectPane : UserControl
{
    private ProjectPaneViewModel? _viewModel;

    public ProjectPane()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.RenameRequested -= OnRenameRequested;
            }

            _viewModel = DataContext as ProjectPaneViewModel;
            if (_viewModel is not null)
            {
                _viewModel.RenameRequested += OnRenameRequested;
            }
        };
        Tree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
        Tree.SelectionChanged += (_, _) => _viewModel?.Pick(Tree.SelectedItems.OfType<ProjectNode>());
        Tree.ContextRequested += (_, e) =>
        {
            if (ItemOf(e.Source) is { DataContext: ProjectNode node } item)
            {
                ShowActions(node, item, atPointer: e.TryGetPosition(this, out Point _));
                e.Handled = true;
            }
        };
    }

    private static TreeViewItem? ItemOf(object? source) => (source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Two quick clicks with Ctrl or Shift are about the selection.
        if (e.KeyModifiers == KeyModifiers.None && ItemOf(e.Source)?.DataContext is ProjectNode { IsGroup: false } node)
        {
            _viewModel?.Open(node);
            e.Handled = true;
        }
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Delete && _viewModel is { HasSeveralRuns: true } several)
        {
            several.DeletePickedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None || e.Source is TextBox or Button || _viewModel is not { Selected: { } node } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when !node.IsGroup:
                viewModel.Open(node);
                e.Handled = true;
                break;
            case Key.F2 when viewModel.CanRename(node):
                viewModel.RequestRename(node);
                e.Handled = true;
                break;
            case Key.Delete when viewModel.ActionsFor(node).FirstOrDefault(a => a.Label.StartsWith("Delete", StringComparison.Ordinal)) is { Run: { } delete }:
                delete();
                e.Handled = true;
                break;
        }
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProjectNode node } button || _viewModel is null)
        {
            return;
        }

        var actions = _viewModel.ActionsFor(node);
        if (actions is [{ Run: { } only }])
        {
            only();
        }
        else
        {
            ShowActions(node, button, atPointer: false);
        }
    }

    private void ShowActions(ProjectNode node, Control at, bool atPointer)
    {
        if (_viewModel is null)
        {
            return;
        }

        var menu = new MenuFlyout();
        foreach (var action in _viewModel.ActionsFor(node))
        {
            if (action.StartsGroup)
            {
                menu.Items.Add(new Separator());
            }

            var item = new MenuItem { Header = action.Label, IsEnabled = action.Run is not null };
            item.Click += (_, _) => action.Run?.Invoke();
            menu.Items.Add(item);
        }

        menu.ShowAt(at, atPointer);
    }

    private void OnRenameRequested(object? sender, ProjectNode node)
    {
        if (_viewModel is not { } viewModel || Tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => ReferenceEquals(i.DataContext, node)) is not { } item)
        {
            return;
        }

        var box = new TextBox { Name = "RenameBox", Text = viewModel.NameOf(node), MinWidth = 180 };
        var flyout = new Flyout { Content = box, Placement = PlacementMode.BottomEdgeAlignedLeft };
        box.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                flyout.Hide();
                if (e.Key == Key.Enter)
                {
                    viewModel.Rename(node, box.Text ?? "");
                }

                e.Handled = true;
            }
        };
        flyout.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        flyout.ShowAt(item);
    }
}
