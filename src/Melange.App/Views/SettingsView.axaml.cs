using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Melange.App.Commands;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="SettingsViewModel"/> over the window; while a shortcut is recorded, takes the key presses.</summary>
public sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        // Tunnel, so the recorded keys reach the page before the window runs them as commands.
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        // Bubble, after what has the keyboard: Esc closes the settings.
        AddHandler(KeyDownEvent, OnUnusedKey, RoutingStrategies.Bubble);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible)
            {
                Dispatcher.UIThread.Post(() => (SectionList.ContainerFromItem(SectionList.SelectedItem ?? "") ?? SectionList).Focus());
            }
        };
        // The slider handles these itself. Losing the capture ends every drag, also one that is interrupted.
        ScaleSlider.AddHandler(PointerPressedEvent, (_, _) => ChooseScale(true), RoutingStrategies.Tunnel);
        ScaleSlider.AddHandler(PointerReleasedEvent, (_, _) => ChooseScale(false), RoutingStrategies.Bubble, handledEventsToo: true);
        ScaleSlider.AddHandler(PointerCaptureLostEvent, (_, _) => ChooseScale(false), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>In a narrow window the sections go above the settings: the size slider has to stay usable, or a large size could not be undone.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var narrow = e.NewSize.Width < 520;
        DockPanel.SetDock(SectionPane, narrow ? Avalonia.Controls.Dock.Top : Avalonia.Controls.Dock.Left);
        SectionPane.BorderThickness = narrow ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);
    }

    private void ChooseScale(bool choosing)
    {
        if (DataContext is SettingsViewModel page)
        {
            page.IsChoosingUiScale = choosing;
        }
    }

    private void OnUnusedKey(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Escape)
        {
            (DataContext as SettingsViewModel)?.CloseCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Shows the number that was kept. The binding does not when that is the one from before, as after typing nonsense.</summary>
    private void OnNumberTyped(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            // After the binding has taken the text.
            Dispatcher.UIThread.Post(() => BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateTarget());
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Box.IsPointerOver)
        {
            (DataContext as SettingsViewModel)?.CloseCommand.Execute(null);
        }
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
