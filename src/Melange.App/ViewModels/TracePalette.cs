using Avalonia.Media;

namespace Melange.App.ViewModels;

/// <summary>Trace colours that read well on light and dark backgrounds, in the order they are used.</summary>
public static class TracePalette
{
    public static IReadOnlyList<Color> Colors { get; } =
    [
        Color.FromRgb(0x1F, 0x77, 0xB4),
        Color.FromRgb(0xF2, 0x68, 0x1C),
        Color.FromRgb(0x2C, 0xA0, 0x2C),
        Color.FromRgb(0xD6, 0x27, 0x28),
        Color.FromRgb(0x94, 0x67, 0xBD),
        Color.FromRgb(0x17, 0xBE, 0xCF),
        Color.FromRgb(0xE3, 0x77, 0xC2),
        Color.FromRgb(0xBC, 0xBD, 0x22),
        Color.FromRgb(0x8C, 0x56, 0x4B),
        Color.FromRgb(0x7F, 0x7F, 0x7F),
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
