using Avalonia;
using Avalonia.Media;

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

        var x = new AxisMapping(frame.X, area.Left, area.Right, frame.XLogarithmic);
        var y = new AxisMapping(frame.Y, area.Bottom, area.Top);
        var minorGrid = Color.FromArgb((byte)(theme.Grid.A / 2), theme.Grid.R, theme.Grid.G, theme.Grid.B);

        // Grid and tick labels; on a log axis the minor ticks get a fainter grid line and no label.
        foreach (var tick in frame.XTicks)
        {
            var px = Snap(x.ToPixel(tick.Value));
            r.DrawLine(new Point(px, area.Top), new Point(px, area.Bottom), tick.IsMajor ? theme.Grid : minorGrid, 1);
            if (tick.IsMajor)
            {
                r.DrawText(Ticks.Label(tick.Value, tick.Step, frame.XUnit), new Point(px, area.Bottom + 4), TextAnchor.TopCenter, theme.Foreground, FontSize);
            }
        }

        foreach (var tick in frame.YTicks)
        {
            var py = Snap(y.ToPixel(tick.Value));
            r.DrawLine(new Point(area.Left, py), new Point(area.Right, py), theme.Grid, 1);
            r.DrawText(Ticks.Label(tick.Value, tick.Step, frame.YUnit), new Point(area.Left - 6, py), TextAnchor.MiddleRight, theme.Foreground, FontSize);
        }

        // The right axis has labels and tick marks but no grid of its own.
        if (frame.Y2 is { } y2Range && frame.Y2Ticks is { } y2Ticks)
        {
            var y2 = new AxisMapping(y2Range, area.Bottom, area.Top);
            foreach (var tick in y2Ticks)
            {
                var py = Snap(y2.ToPixel(tick.Value));
                r.DrawLine(new Point(area.Right, py), new Point(area.Right + 4, py), theme.Axis, 1);
                r.DrawText(Ticks.Label(tick.Value, tick.Step, frame.Y2Unit), new Point(area.Right + 6, py), TextAnchor.MiddleLeft, theme.Foreground, FontSize);
            }
        }

        r.PushClip(area);
        foreach (var trace in frame.Traces)
        {
            r.DrawPolyline(trace.Points.AsSpan(0, trace.Length), trace.Color, trace.Thickness, trace.Dashed, trace.Antialias);
        }

        foreach (var cursor in frame.Cursors)
        {
            var px = Math.Round(cursor.X) + 0.5;
            r.DrawLine(new Point(px, area.Top), new Point(px, area.Bottom), theme.Foreground, 1, dashed: true);
            if (!double.IsNaN(cursor.MarkerY))
            {
                r.FillRectangle(new Rect(px - 4, cursor.MarkerY - 4, 8, 8), theme.Foreground);
                r.FillRectangle(new Rect(px - 2.5, cursor.MarkerY - 2.5, 5, 5), cursor.MarkerColor);
            }

            var size = r.MeasureText(cursor.Label, FontSize);
            var tag = new Rect(px - (size.Width / 2) - 4, area.Top, size.Width + 8, size.Height + 4);
            r.FillRectangle(tag, theme.Foreground);
            r.DrawText(cursor.Label, new Point(px, area.Top + 2), TextAnchor.TopCenter, theme.Background, FontSize, bold: true);
        }

        if (frame.ZoomBox is { } box)
        {
            r.FillRectangle(box, theme.Selection);
            r.DrawRectangle(box, theme.Axis, 1, dashed: true);
        }

        r.PopClip();
        r.DrawRectangle(area, theme.Axis, 1);

        if (frame.Stats is { } stats)
        {
            r.DrawText(stats, new Point(area.Left + 6, area.Top + 4), TextAnchor.TopLeft, theme.Axis, FontSize);
        }

        if (frame.Message is { } message)
        {
            r.DrawText(message, area.Center, TextAnchor.TopCenter, theme.Axis, FontSize + 2);
        }
    }

    /// <summary>Puts a 1 px line on the pixel grid so it stays sharp.</summary>
    private static double Snap(double pixel) => Math.Floor(pixel) + 0.5;
}
