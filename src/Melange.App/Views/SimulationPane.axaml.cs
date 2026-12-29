using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="SimulationPaneViewModel"/>.</summary>
public sealed partial class SimulationPane : UserControl
{
    public SimulationPane()
    {
        InitializeComponent();
        foreach (var tab in Tabs.Items.OfType<TabItem>())
        {
            tab.PropertyChanged += (_, e) =>
            {
                // The panel of the tabs measures a header that got longer, such as "Measure (1)", but leaves the tabs where they were.
                if (e.Property == HeaderedContentControl.HeaderProperty)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => (tab.GetVisualParent() as Layoutable)?.InvalidateArrange(), Avalonia.Threading.DispatcherPriority.Loaded);
                }
            };
        }
    }

    /// <summary>Puts the keyboard in the profile picker (the show command).</summary>
    public void FocusFirstField() => ProfilePicker.Focus();
}
