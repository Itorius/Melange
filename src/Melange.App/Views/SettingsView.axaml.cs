using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Melange.App.Commands;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="SettingsViewModel"/>; while a shortcut is recorded, takes the key presses.</summary>
public sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        // Tunnel, so the recorded keys reach the page before the window runs them as commands.
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SettingsViewModel { IsRecording: true } page)
        {
            return;
        }

        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            page.CancelRecordingCommand.Execute(null);
        }
        else
        {
            // A modifier on its own is not a shortcut yet; wait for the key that completes it.
            page.Record(Gestures.FromKey(e.Key, e.KeyModifiers));
        }
    }
}
