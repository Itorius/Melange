using Avalonia;
using Avalonia.Controls;
using Melange.Application.Settings;

namespace Melange.App.Services;

/// <summary>Saves and restores where a window was.</summary>
public static class WindowPlacements
{
    /// <summary>The window's placement now; the normal bounds are kept while it is maximized.</summary>
    public static WindowPlacement Capture(Window window, WindowPlacement? previous)
    {
        ArgumentNullException.ThrowIfNull(window);
        var maximized = window.WindowState == WindowState.Maximized;
        if (maximized && previous is not null)
        {
            return previous with { IsMaximized = true };
        }

        return new WindowPlacement(window.Position.X, window.Position.Y, window.Width, window.Height, maximized);
    }

    /// <summary>
    /// Puts the window back where it was, if that is still on a screen; otherwise it keeps its
    /// default size and startup location.
    /// </summary>
    public static void Restore(Window window, WindowPlacement? placement)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (placement is null)
        {
            return;
        }

        window.Width = Math.Max(placement.Width, window.MinWidth);
        window.Height = Math.Max(placement.Height, window.MinHeight);
        var topLeft = new PixelPoint(placement.X, placement.Y);
        var screens = window.Screens?.All;
        if (screens is { Count: > 0 } && screens.Any(s => s.WorkingArea.Contains(topLeft + new PixelPoint(40, 20))))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = topLeft;
        }

        if (placement.IsMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }
}
