using Avalonia;

namespace Melange.Controls.Plotting;

/// <summary>Paints a <see cref="PlotFrame"/>: background, grid, traces, axes and labels.</summary>
internal static class PlotPainter
{
    public const double FontSize = 11;

    public static void Paint(ITraceRenderer r, PlotFrame frame)
    {
        var theme = frame.Theme;
        var area = frame.PlotArea;
        r.FillRectangle(new Rect(frame.Size), theme.Background);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        var x = new AxisMapping(frame.X, area.Left, area.Right);
        var y = new AxisMapping(frame.Y, area.Bottom, area.Top);

        // Grid and tick labels.
        foreach (var tick in Ticks.Linear(frame.X, frame.XStep))
        {
            var px = Snap(x.ToPixel(tick));
            r.DrawLine(new Point(px, area.Top), new Point(px, area.Bottom), theme.Grid, 1);
            r.DrawText(Ticks.Label(tick, frame.XStep, frame.XUnit), new Point(px, area.Bottom + 4), TextAnchor.TopCenter, theme.Foreground, FontSize);
        }

        foreach (var tick in Ticks.Linear(frame.Y, frame.YStep))
        {
            var py = Snap(y.ToPixel(tick));
            r.DrawLine(new Point(area.Left, py), new Point(area.Right, py), theme.Grid, 1);
            r.DrawText(Ticks.Label(tick, frame.YStep, frame.YUnit), new Point(area.Left - 6, py), TextAnchor.MiddleRight, theme.Foreground, FontSize);
        }

        r.PushClip(area);
        foreach (var trace in frame.Traces)
        {
            r.DrawPolyline(trace.Points.AsSpan(0, trace.Length), trace.Color, trace.Thickness, trace.Dashed);
        }

        if (frame.ZoomBox is { } box)
        {
            r.FillRectangle(box, theme.Selection);
            r.DrawRectangle(box, theme.Axis, 1, dashed: true);
        }

        r.PopClip();
        r.DrawRectangle(area, theme.Axis, 1);

        if (frame.Message is { } message)
        {
            r.DrawText(message, area.Center, TextAnchor.TopCenter, theme.Axis, FontSize + 2);
        }
    }

    /// <summary>Puts a 1 px line on the pixel grid so it stays sharp.</summary>
    private static double Snap(double pixel) => Math.Floor(pixel) + 0.5;
}
