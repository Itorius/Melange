using Avalonia;
using Avalonia.Media;

namespace Melange.Controls.Plotting;

/// <summary>Paints a <see cref="PlotFrame"/>: background, grid, traces, axes and labels.</summary>
internal static class PlotPainter
{
    public const double FontSize = 11;

    /// <summary>The names of lanes that have a second line for their run.</summary>
    private const double DetailSize = 9.5;

    /// <summary>In lower lanes a text could not be read.</summary>
    private const double MinLabelSize = 7;

    /// <summary>Between a lane and its name.</summary>
    private const double LabelGap = 6;

    public static void Paint(ITraceRenderer r, PlotFrame frame)
    {
        var theme = frame.Theme;
        var area = frame.PlotArea;
        var lower = frame.LowerArea;
        r.FillRectangle(new Rect(frame.Size), theme.Background);
        if (area.Width <= 0 || (area.Height <= 0 && frame.Lanes is null))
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
            foreach (var pane in new[] { lower, frame.Below?.Area, frame.Lanes?.Area }.OfType<Rect>())
            {
                r.DrawLine(new Point(px, pane.Top), new Point(px, pane.Bottom), line, 1);
            }

            if (tick.IsMajor)
            {
                r.DrawText(Ticks.Label(tick.Value, tick.Step, frame.XUnit), new Point(px, (frame.Lanes?.Area ?? frame.Below?.Area ?? lower ?? area).Bottom + 4), TextAnchor.TopCenter, theme.Foreground, FontSize);
            }
        }

        if (frame.Lanes is { } lanes)
        {
            DrawLanes(lanes);
            if (area.Height <= 0)
            {
                // Lanes alone have the whole plot.
                DrawTags(lanes.Area);
                DrawOver(lanes.Area);
                return;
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
        if (frame.Nyquist is { Smith: { } smith } chart)
        {
            foreach (var line in smith.Lines)
            {
                r.DrawPolyline(line, theme.Grid, 1, dashed: false);
            }

            r.DrawPolyline(chart.UnitCircle, theme.Axis, 1, dashed: false);
            foreach (var label in smith.Labels)
            {
                r.DrawText(label.Text, label.At - new Point(0, r.MeasureText(label.Text, FontSize).Height / 2), TextAnchor.TopCenter, theme.Foreground, FontSize);
            }
        }
        else if (frame.Nyquist is { } behind)
        {
            // The axes through the origin, and the circle of gain 1.
            var (originX, originY) = (Snap(x.ToPixel(0)), Snap(y.ToPixel(0)));
            r.DrawLine(new Point(originX, area.Top), new Point(originX, area.Bottom), theme.Axis, 1);
            r.DrawLine(new Point(area.Left, originY), new Point(area.Right, originY), theme.Axis, 1);
            r.DrawPolyline(behind.UnitCircle, theme.Axis, 1, dashed: true);
        }

        DrawTraces(PlotPane.Main);
        if (frame.Nyquist is { } marks)
        {
            DrawMarks(marks);
        }

        foreach (var cursor in frame.Cursors)
        {
            DrawCursor(area, cursor, cursor.MarkerY);
        }

        DrawTags(area);
        r.PopClip();
        r.DrawRectangle(area, theme.Axis, 1);
        DrawOver(area);

        void DrawTags(Rect pane)
        {
            foreach (var cursor in frame.Cursors)
            {
                var px = Math.Round(cursor.X) + 0.5;
                var size = r.MeasureText(cursor.Label, FontSize);
                var tag = new Rect(px - (size.Width / 2) - 4, pane.Top, size.Width + 8, size.Height + 4);
                r.FillRectangle(tag, theme.Cursor);
                r.DrawText(cursor.Label, new Point(px, pane.Top + 2), TextAnchor.TopCenter, theme.Background, FontSize, bold: true);
            }
        }

        void DrawOver(Rect pane)
        {
            if (frame.ZoomBox is { } box)
            {
                r.FillRectangle(box, theme.Selection);
                r.DrawRectangle(box, theme.Axis, 1, dashed: true);
            }

            if (frame.Stats is { } stats)
            {
                r.DrawText(stats, new Point(pane.Left + 6, pane.Top + 4), TextAnchor.TopLeft, theme.Axis, FontSize);
            }

            if (frame.Message is { } message)
            {
                r.DrawText(message, pane.Center, TextAnchor.TopCenter, theme.Axis, FontSize + 2);
            }
        }

        void DrawLanes(LanesFrame all)
        {
            foreach (var lane in all.Lanes)
            {
                var middle = lane.Area.Center.Y;
                var size = Math.Min(FontSize, lane.Area.Height);
                if (size >= MinLabelSize)
                {
                    // The run has a line of its own where there is room for two.
                    var room = all.Area.Left - LabelGap - 2;
                    if (lane.Detail.Length > 0 && lane.Area.Height >= 2 * DetailSize)
                    {
                        r.DrawText(Fit(lane.Label, room, DetailSize), new Point(all.Area.Left - LabelGap, middle - (DetailSize / 2)), TextAnchor.MiddleRight, theme.Foreground, DetailSize);
                        r.DrawText(Fit(lane.Detail, room, DetailSize), new Point(all.Area.Left - LabelGap, middle + (DetailSize / 2)), TextAnchor.MiddleRight, theme.Foreground, DetailSize);
                    }
                    else
                    {
                        r.DrawText(Fit(lane.Label, room, size), new Point(all.Area.Left - LabelGap, middle), TextAnchor.MiddleRight, theme.Foreground, size);
                    }
                }
            }

            r.PushClip(all.Area);
            foreach (var lane in all.Lanes)
            {
                foreach (var block in lane.Blocks)
                {
                    r.FillRectangle(block.Area, block.Color);
                }

                r.DrawPolyline(lane.Line, lane.Color, 1.5, antialias: false);
                r.DrawPolyline(lane.Undriven, lane.Color, 1.5, dashed: true);
                r.DrawPolyline(lane.Undefined, theme.Unknown, 1);
                foreach (var text in lane.Texts)
                {
                    var size = Math.Min(FontSize, text.Room.Height - 2);
                    if (size >= MinLabelSize && r.MeasureText(text.Text, size).Width + 6 <= text.Room.Width)
                    {
                        r.DrawText(text.Text, new Point(text.Room.Center.X - (r.MeasureText(text.Text, size).Width / 2), text.Room.Center.Y), TextAnchor.MiddleLeft, text.IsUndefined ? theme.Unknown : theme.Cursor, size);
                    }
                }
            }

            foreach (var cursor in frame.Cursors)
            {
                DrawCursor(all.Area, cursor, double.NaN);
            }

            r.PopClip();
            r.DrawRectangle(all.Area, theme.Axis, 1);
        }

        // As much of a name as there is room for.
        string Fit(string text, double room, double size)
        {
            if (r.MeasureText(text, size).Width <= room)
            {
                return text;
            }

            var length = text.Length - 1;
            while (length > 1 && r.MeasureText(text[..length] + "…", size).Width > room)
            {
                length--;
            }

            return text[..length] + "…";
        }

        void DrawMarks(NyquistMarks marks)
        {
            foreach (var (corners, color) in marks.Arrows)
            {
                r.FillPolygon(corners, color);
            }

            if (marks.Critical is { } critical)
            {
                r.DrawLine(critical + new Point(-5, -5), critical + new Point(5, 5), theme.Cursor, 2);
                r.DrawLine(critical + new Point(-5, 5), critical + new Point(5, -5), theme.Cursor, 2);
                r.DrawText(marks.CriticalLabel, critical + new Point(0, 8), TextAnchor.TopCenter, theme.Cursor, FontSize, bold: true);
            }

            foreach (var point in marks.Points)
            {
                r.FillRectangle(new Rect(point.At.X - 4, point.At.Y - 4, 8, 8), theme.Cursor);
                r.FillRectangle(new Rect(point.At.X - 2.5, point.At.Y - 2.5, 5, 5), point.Color);

                // Beside the point, on the side where there is room.
                var size = r.MeasureText(point.Label, FontSize);
                var left = point.At.X + 8 + size.Width + 8 > area.Right ? point.At.X - 8 - size.Width - 8 : point.At.X + 8;
                var top = Math.Max(area.Top, point.At.Y - size.Height - 8);
                r.FillRectangle(new Rect(left, top, size.Width + 8, size.Height + 4), point.IsCursor ? theme.Cursor : theme.Background);
                r.DrawText(point.Label, new Point(left + 4, top + 2), TextAnchor.TopLeft, point.IsCursor ? theme.Background : theme.Cursor, FontSize, bold: point.IsCursor);
            }

            if (marks.Smith is not null)
            {
                return;
            }

            r.DrawText("Re", new Point(area.Right - 6, area.Bottom - 18), TextAnchor.TopRight, theme.Foreground, FontSize);
            r.DrawText("Im", new Point(area.Left + 6, area.Top + 4), TextAnchor.TopLeft, theme.Foreground, FontSize);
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

        // Its line through a pane, and the marker on its trace.
        void DrawCursor(Rect pane, CursorMark cursor, double markerY)
        {
            var px = Math.Round(cursor.X) + 0.5;
            r.DrawLine(new Point(px, pane.Top), new Point(px, pane.Bottom), theme.Cursor, 1, dashed: true);
            if (!double.IsNaN(markerY))
            {
                r.FillRectangle(new Rect(px - 4, markerY - 4, 8, 8), theme.Cursor);
                r.FillRectangle(new Rect(px - 2.5, markerY - 2.5, 5, 5), cursor.MarkerColor);
            }
        }
    }

    /// <summary>Puts a 1 px line on the pixel grid so it stays sharp.</summary>
    private static double Snap(double pixel) => Math.Floor(pixel) + 0.5;
}
