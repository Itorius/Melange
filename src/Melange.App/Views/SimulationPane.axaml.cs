using Avalonia.Controls;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="SimulationPaneViewModel"/>.</summary>
public sealed partial class SimulationPane : UserControl
{
    public SimulationPane() => InitializeComponent();

    /// <summary>Puts the keyboard in the profile picker (the show command).</summary>
    public void FocusFirstField() => ProfilePicker.Focus();
}
