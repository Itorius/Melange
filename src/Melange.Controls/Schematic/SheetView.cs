using Avalonia;
using Melange.Core.Geometry;

namespace Melange.Controls.Schematic;

/// <summary>
/// The visible part of the infinite sheet: <see cref="Origin"/> is the sheet point (in base units,
/// fractional) at the control's top-left corner, and <see cref="Zoom"/> is pixels per base unit.
/// Pure arithmetic, so it is tested without a window.
/// </summary>
public readonly record struct SheetView(Point Origin, double Zoom)
{
    public const double MinZoom = 0.01;
    public const double MaxZoom = 16;

    /// <summary>The default view: one snap step (16 units) is 16 pixels.</summary>
    public static SheetView Default => new(new Point(-64, -64), 1);

    public Point ToScreen(Point sheet) => new((sheet.X - Origin.X) * Zoom, (sheet.Y - Origin.Y) * Zoom);

    public Point ToScreen(GridPoint sheet) => ToScreen(new Point(sheet.X, sheet.Y));

    public Point ToSheet(Point screen) => new((screen.X / Zoom) + Origin.X, (screen.Y / Zoom) + Origin.Y);

    /// <summary>The grid point nearest to a screen point, snapped to <paramref name="step"/> base units.</summary>
    public GridPoint Snap(Point screen, int step)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
        var sheet = ToSheet(screen);
        return new GridPoint((int)Math.Round(sheet.X / step) * step, (int)Math.Round(sheet.Y / step) * step);
    }

    /// <summary>The sheet rectangle a control of <paramref name="size"/> shows, rounded outwards to whole units.</summary>
    public GridRect Visible(Size size)
    {
        var a = ToSheet(default);
        var b = ToSheet(new Point(size.Width, size.Height));
        return new GridRect(
            new GridPoint(Clamp(Math.Floor(a.X)), Clamp(Math.Floor(a.Y))),
            new GridPoint(Clamp(Math.Ceiling(b.X)), Clamp(Math.Ceiling(b.Y))));
    }

    /// <summary>Moves the view by a screen distance, as a drag does (the sheet follows the pointer).</summary>
    public SheetView Pan(Vector screenDelta) => this with { Origin = Origin - (screenDelta / Zoom) };

    /// <summary>Zooms by <paramref name="factor"/> keeping the sheet point under <paramref name="screen"/> in place.</summary>
    public SheetView ZoomAround(Point screen, double factor)
    {
        var zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        var anchor = ToSheet(screen);
        return new SheetView(new Point(anchor.X - (screen.X / zoom), anchor.Y - (screen.Y / zoom)), zoom);
    }

    /// <summary>A view showing <paramref name="bounds"/> centred in <paramref name="size"/> with a margin in pixels.</summary>
    public static SheetView Fit(GridRect bounds, Size size, double margin = 32, double maxZoom = 4)
    {
        if (size.Width <= 0 || size.Height <= 0)
        {
            return Default;
        }

        var width = Math.Max(bounds.Width, 16);
        var height = Math.Max(bounds.Height, 16);
        var zoom = Math.Clamp(
            Math.Min((size.Width - (2 * margin)) / width, (size.Height - (2 * margin)) / height),
            MinZoom,
            Math.Min(maxZoom, MaxZoom));
        var centre = new Point(bounds.Min.X + (bounds.Width / 2.0), bounds.Min.Y + (bounds.Height / 2.0));
        return new SheetView(new Point(centre.X - (size.Width / 2 / zoom), centre.Y - (size.Height / 2 / zoom)), zoom);
    }

    private static int Clamp(double value) => (int)Math.Clamp(value, int.MinValue / 2, int.MaxValue / 2);
}
