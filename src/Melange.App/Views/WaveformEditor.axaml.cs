using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="WaveformViewModel"/> over the window. Enter applies, Esc closes without changes.</summary>
public sealed partial class WaveformEditor : UserControl
{
    private IInputElement? _focusedBefore;

    public WaveformEditor()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnUnusedKey, RoutingStrategies.Bubble);
        // The preview follows the waveform, also after it was zoomed.
        Preview.PropertyChanged += (_, e) =>
        {
            if (e.Property == Controls.Plotting.WaveformPlot.TracesProperty)
            {
                Preview.AutoScale();
            }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty)
            {
                return;
            }

            if (IsVisible)
            {
                _focusedBefore = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                Dispatcher.UIThread.Post(() => KindBox.Focus());
            }
            else
            {
                _focusedBefore?.Focus();
                _focusedBefore = null;
            }
        };
    }

    private WaveformViewModel? Waveform => DataContext as WaveformViewModel;

    /// <summary>In a narrow window the preview goes above the fields.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var narrow = e.NewSize.Width < 700;
        DockPanel.SetDock(PreviewPane, narrow ? Avalonia.Controls.Dock.Top : Avalonia.Controls.Dock.Right);
        (PreviewPane.Width, PreviewPane.Height) = narrow ? (double.NaN, 180) : (440, 300);
        PreviewPane.Margin = new Thickness(0, 0, 0, narrow ? 8 : 0);
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        // A click beside the box does not throw away changes.
        if (!Box.IsPointerOver && Waveform is { IsChanged: false } waveform)
        {
            waveform.CancelCommand.Execute(null);
        }
    }

    private void OnUnusedKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            Waveform?.CancelCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
        {
            Waveform?.ApplyCommand.Execute(null);
            e.Handled = true;
        }
    }
}
