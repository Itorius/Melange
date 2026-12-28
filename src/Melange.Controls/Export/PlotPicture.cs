using Avalonia;
using Melange.Controls.Plotting;
using SkiaSharp;

namespace Melange.Controls.Export;

/// <summary>A plot with a heading: its title and legend, which on screen are controls around it.</summary>
internal static class PlotPicture
{
    private const double Left = 72;
    private const double Right = 18;
    private const double RowHeight = 18;
    private const double Swatch = 14;
    private const double Gap = 6;
    private const double Between = 18;

    /// <summary>More than this many entries would leave no room for the plot in a document.</summary>
    internal const int MaxEntries = 24;

    /// <param name="frame">The plot itself.</param>
    /// <param name="title">The picture's title, shown above the legend.</param>
    /// <param name="legend">The legend.</param>
    /// <param name="notes">Lines of text below the legend.</param>
    public static Picture Of(PlotFrame frame, string title, IReadOnlyList<PlotLegendEntry> legend, IReadOnlyList<string> notes)
    {
        var width = frame.Size.Width;
        var entries = legend.Take(MaxEntries).ToList();
        if (legend.Count > entries.Count)
        {
            entries.Add(new PlotLegendEntry($"and {legend.Count - entries.Count} more", default));
        }

        var places = new List<(Point At, PlotLegendEntry Entry)>();
        var texts = new List<(Point At, string Text)>();
        double y;
        using (var nowhere = new SKNoDrawCanvas(1, 1))
        using (var measure = new SkiaTraceRenderer(nowhere) { ExactText = true })
        {
            y = 10 + RowHeight;
            var x = Left;
            foreach (var entry in entries)
            {
                var room = Swatch + Gap + measure.MeasureText(entry.Text, PlotPainter.FontSize).Width;
                if (x > Left && x + room > width - Right)
                {
                    (x, y) = (Left, y + RowHeight);
                }

                places.Add((new Point(x, y), entry));
                x += room + Between;
            }

            if (entries.Count > 0)
            {
                y += RowHeight;
            }

            foreach (var line in notes.SelectMany(n => Wrap(n, width - Left - Right, measure)))
            {
                texts.Add((new Point(Left, y), line));
                y += RowHeight;
            }
        }

        var top = y;
        return new Picture(title, new Size(width, top + frame.Size.Height), canvas =>
        {
            using var r = new SkiaTraceRenderer(canvas) { ExactText = true };
            r.FillRectangle(new Rect(0, 0, width, top + frame.Size.Height), frame.Theme.Background);
            r.DrawText(title, new Point(Left, 8), TextAnchor.TopLeft, frame.Theme.Cursor, PlotPainter.FontSize + 2, bold: true);
            foreach (var (at, entry) in places)
            {
                var middle = at.Y + (RowHeight / 2);
                if (entry.Color.A > 0)
                {
                    r.DrawLine(new Point(at.X, middle), new Point(at.X + Swatch, middle), entry.Color, 2.5, entry.Dashed);
                }

                r.DrawText(entry.Text, new Point(at.X + Swatch + Gap, middle), TextAnchor.MiddleLeft, frame.Theme.Cursor, PlotPainter.FontSize);
            }

            foreach (var (at, text) in texts)
            {
                r.DrawText(text, new Point(at.X, at.Y + (RowHeight / 2)), TextAnchor.MiddleLeft, frame.Theme.Foreground, PlotPainter.FontSize);
            }

            canvas.Save();
            canvas.Translate(0, (float)top);
            PlotPainter.Paint(r, frame);
            canvas.Restore();
        });
    }

    private static IEnumerable<string> Wrap(string text, double width, SkiaTraceRenderer measure)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            var longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && measure.MeasureText(longer, PlotPainter.FontSize).Width > width)
            {
                yield return line;
                longer = word;
            }

            line = longer;
        }

        yield return line;
    }
}
