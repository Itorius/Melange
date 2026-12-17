using Avalonia.Media;

namespace Melange.Controls.Theme;

/// <summary>
/// Trace colours, in the order they are used. One palette for both themes: every colour has at
/// least 3:1 contrast (WCAG 1.4.11, graphics) on the light and the dark plot background, which a
/// test checks against the plot tokens. Lives with the theme because it is the one set of
/// colours views take from code rather than from resources.
/// </summary>
public static class TracePalette
{
    public static IReadOnlyList<Color> Colors { get; } =
    [
        Color.FromRgb(0x1F, 0x7D, 0xDB), // blue
        Color.FromRgb(0xD4, 0x56, 0x0C), // orange
        Color.FromRgb(0x24, 0x8F, 0x36), // green
        Color.FromRgb(0xDE, 0x45, 0x45), // red
        Color.FromRgb(0x99, 0x66, 0xCC), // purple
        Color.FromRgb(0x10, 0x88, 0x93), // teal
        Color.FromRgb(0xD0, 0x43, 0xA1), // pink
        Color.FromRgb(0x82, 0x82, 0x17), // olive
        Color.FromRgb(0xA9, 0x6E, 0x51), // brown
        Color.FromRgb(0x7D, 0x7D, 0x7D), // grey
    ];

    /// <summary>The first palette colour not in <paramref name="used"/>, or the one used least.</summary>
    public static Color Next(IEnumerable<Color> used)
    {
        var counts = Colors.ToDictionary(c => c, _ => 0);
        foreach (var color in used)
        {
            if (counts.ContainsKey(color))
            {
                counts[color]++;
            }
        }

        return Colors.OrderBy(c => counts[c]).First();
    }
}
