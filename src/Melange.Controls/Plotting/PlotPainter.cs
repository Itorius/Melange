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
        var lower = frame.LowerArea;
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
            var line = tick.IsMajor ? theme.Grid : minorGrid;
            r.DrawLine(new Point(px, area.Top), new Point(px, area.Bottom), line, 1);
            foreach (var pane in new[] { lower, frame.Below?.Area }.OfType<Rect>())
            {
                r.DrawLine(new Point(px, pane.Top), new Point(px, pane.Bottom), line, 1);
            }

            if (tick.IsMajor)
            {
                r.DrawText(Ticks.Label(tick.Value, tick.Step, frame.XUnit), new Point(px, (frame.Below?.Area ?? lower ?? area).Bottom + 4), TextAnchor.TopCenter, theme.Foreground, FontSize);
            }
        }

        LeftAxis(area, y, frame.YTicks, frame.YUnit);

        // In a pane of its own the right axis is a left axis too; else it has labels and tick marks but no grid.
        if (frame.Y2 is { } lowerRange && frame.Y2Ticks is { } lowerTicks && lower is { } lowerPane)
        {
            LeftAxis(lowerPane, new AxisMapping(lowerRange, lowerPane.Bottom, lowerPane.Top), lowerTicks, frame.Y2Unit);
        }
        else if (frame.Y2 is { } y2Range && frame.Y2Ticks is { } y2Ticks)
        {
            var y2 = new AxisMapping(y2Range, area.Bottom, area.Top);
            foreach (var tick in y2Ticks)
            {
                var py = Snap(y2.ToPixel(tick.Value));
                r.DrawLine(new Point(area.Right, py), new Point(area.Right + 4, py), theme.Axis, 1);
                r.DrawText(Ticks.Label(tick.Value, tick.Step, frame.Y2Unit), new Point(area.Right + 6, py), TextAnchor.MiddleLeft, theme.Foreground, FontSize);
            }
        }

        if (lower is { } clip)
        {
            DrawPane(clip, PlotPane.Lower, c => c.LowerMarkerY);
        }

        if (frame.Below is { } below)
        {
            LeftAxis(below.Area, new AxisMapping(below.Y, below.Area.Bottom, below.Area.Top), below.Ticks, below.Unit);
            DrawPane(below.Area, PlotPane.Below, c => c.BelowMarkerY);
        }

        r.PushClip(area);
        DrawTraces(PlotPane.Main);
        foreach (var cursor in frame.Cursors)
        {
            var px = DrawCursor(area, cursor, cursor.MarkerY);
            var size = r.MeasureText(cursor.Label, FontSize);
            var tag = new Rect(px - (size.Width / 2) - 4, area.Top, size.Width + 8, size.Height + 4);
            r.FillRectangle(tag, theme.Cursor);
            r.DrawText(cursor.Label, new Point(px, area.Top + 2), TextAnchor.TopCenter, theme.Background, FontSize, bold: true);
        }

        r.PopClip();
        r.DrawRectangle(area, theme.Axis, 1);
        if (frame.ZoomBox is { } box)
        {
            r.FillRectangle(box, theme.Selection);
            r.DrawRectangle(box, theme.Axis, 1, dashed: true);
        }

        if (frame.Stats is { } stats)
        {
            r.DrawText(stats, new Point(area.Left + 6, area.Top + 4), TextAnchor.TopLeft, theme.Axis, FontSize);
        }

        if (frame.Message is { } message)
        {
            r.DrawText(message, area.Center, TextAnchor.TopCenter, theme.Axis, FontSize + 2);
        }

        void LeftAxis(Rect pane, AxisMapping map, IReadOnlyList<Tick> ticks, string unit)
        {
            foreach (var tick in ticks)
            {
                var py = Snap(map.ToPixel(tick.Value));
                r.DrawLine(new Point(pane.Left, py), new Point(pane.Right, py), theme.Grid, 1);
                r.DrawText(Ticks.Label(tick.Value, tick.Step, unit), new Point(pane.Left - 6, py), TextAnchor.MiddleRight, theme.Foreground, FontSize);
            }
        }

        void DrawPane(Rect pane, PlotPane which, Func<CursorMark, double> marker)
        {
            r.PushClip(pane);
            DrawTraces(which);
            foreach (var cursor in frame.Cursors)
            {
                DrawCursor(pane, cursor, marker(cursor));
            }

            r.PopClip();
            r.DrawRectangle(pane, theme.Axis, 1);
        }

        void DrawTraces(PlotPane pane)
        {
            foreach (var band in (frame.Bands ?? []).Where(b => b.Pane == pane))
            {
                r.FillPolygon(band.Points, band.Color);
            }

            foreach (var trace in frame.Traces.Where(t => t.Pane == pane))
            {
                r.DrawPolyline(trace.Points.AsSpan(0, trace.Length), trace.Color, trace.Thickness, trace.Dashed, trace.Antialias);
            }
        }

        // Its line through a pane, and the marker on its trace; returns the pixel it is drawn at.
        double DrawCursor(Rect pane, CursorMark cursor, double markerY)
        {
            var px = Math.Round(cursor.X) + 0.5;
            r.DrawLine(new Point(px, pane.Top), new Point(px, pane.Bottom), theme.Cursor, 1, dashed: true);
            if (!double.IsNaN(markerY))
            {
                r.FillRectangle(new Rect(px - 4, markerY - 4, 8, 8), theme.Cursor);
                r.FillRectangle(new Rect(px - 2.5, markerY - 2.5, 5, 5), cursor.MarkerColor);
            }

            return px;
        }
    }

    /// <summary>Puts a 1 px line on the pixel grid so it stays sharp.</summary>
    private static double Snap(double pixel) => Math.Floor(pixel) + 0.5;
}
