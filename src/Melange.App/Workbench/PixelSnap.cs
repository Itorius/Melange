using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Melange.App.Workbench;

/// <summary>
/// Keeps a pane's edges on whole screen pixels. Layout rounds to whole units before the interface size is applied, so at
/// any size but 100 % a pane's edge can land between two pixels. Its border is then smeared over both, more or less with
/// every step, and shimmers while a splitter is dragged. The pane is drawn moved and stretched by less than a pixel, so its
/// border, and all it holds, looks the same wherever it is.
/// </summary>
public static class PixelSnap
{
    /// <summary>Whether the control is drawn on whole pixels.</summary>
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsEnabled", typeof(PixelSnap));

    static PixelSnap() => IsEnabledProperty.Changed.AddClassHandler<Control>((control, e) =>
    {
        control.LayoutUpdated -= OnLayoutUpdated;
        if (e.GetNewValue<bool>())
        {
            control.RenderTransformOrigin = RelativePoint.TopLeft;
            control.LayoutUpdated += OnLayoutUpdated;
        }
        else
        {
            control.RenderTransform = null;
        }
    });

    public static bool GetIsEnabled(Control control) => control.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(Control control, bool value) => control.SetValue(IsEnabledProperty, value);

    /// <summary>
    /// The scale and offset that put an edge pair on whole pixels.
    /// </summary>
    /// <param name="start">The near edge, in the parent's units.</param>
    /// <param name="length">The distance to the far edge, in the parent's units.</param>
    /// <param name="scale">Pixels per unit of the parent.</param>
    /// <param name="origin">Where the parent's zero is, in pixels.</param>
    internal static (double Scale, double Offset) Snap(double start, double length, double scale, double origin)
    {
        var near = origin + (start * scale);
        var far = near + (length * scale);
        var snappedNear = Math.Round(near, MidpointRounding.AwayFromZero);
        var snappedFar = Math.Round(far, MidpointRounding.AwayFromZero);
        return snappedFar <= snappedNear ? (1, 0) : ((snappedFar - snappedNear) / (far - near), (snappedNear - near) / scale);
    }

    private static void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (sender is not Control control || TopLevel.GetTopLevel(control) is not { } top
            || control.GetVisualParent()?.TransformToVisual(top) is not { } toWindow || toWindow.M12 != 0 || toWindow.M21 != 0)
        {
            return;
        }

        var pixels = top.RenderScaling;
        var (scaleX, offsetX) = Snap(control.Bounds.X, control.Bounds.Width, toWindow.M11 * pixels, toWindow.M31 * pixels);
        var (scaleY, offsetY) = Snap(control.Bounds.Y, control.Bounds.Height, toWindow.M22 * pixels, toWindow.M32 * pixels);
        var snap = new Matrix(scaleX, 0, 0, scaleY, offsetX, offsetY);
        if (IsClose(snap, Matrix.Identity))
        {
            if (control.RenderTransform is not null)
            {
                control.RenderTransform = null;
            }
        }
        else if (control.RenderTransform is not { } current || !IsClose(snap, current.Value))
        {
            control.RenderTransform = new MatrixTransform(snap);
        }
    }

    private static bool IsClose(Matrix a, Matrix b) =>
        Math.Abs(a.M11 - b.M11) < 1e-6 && Math.Abs(a.M22 - b.M22) < 1e-6
        && Math.Abs(a.M31 - b.M31) < 1e-3 && Math.Abs(a.M32 - b.M32) < 1e-3;
}
