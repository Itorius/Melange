using Avalonia.Controls;
using Avalonia.Media;

namespace Melange.App.Workbench;

/// <summary>Shows an <see cref="EmptyStateViewModel"/>.</summary>
public sealed partial class EmptyStateView : UserControl
{
    public EmptyStateView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
            StateIcon.Data = DataContext is EmptyStateViewModel state && this.TryFindResource("Icon." + state.Icon, out var data)
                ? data as Geometry
                : null;
    }
}
