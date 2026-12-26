using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Melange.Controls.Schematic;

/// <summary>
/// Colours of the schematic sheet, from the Melange schematic tokens (Theme/Tokens.axaml). The
/// built-in <see cref="Light"/> and <see cref="Dark"/> values repeat the tokens for hosts without
/// the Melange theme; a test keeps them equal.
/// </summary>
public sealed record SchematicTheme(
    Color Background,
    Color Grid,
    Color Wire,
    Color Junction,
    Color Body,
    Color Pin,
    Color Label,
    Color Text,
    Color Directive,
    Color Selection,
    Color Highlight,
    Color Marker)
{
    public static SchematicTheme Light { get; } = new(
        Rgb(0xFF, 0xFF, 0xFF), Rgb(0xC9, 0xC0, 0xB6), Rgb(0x1F, 0x5F, 0xA8), Rgb(0x1F, 0x5F, 0xA8),
        Rgb(0x8A, 0x34, 0x10), Rgb(0x6B, 0x62, 0x5A), Rgb(0x15, 0x7A, 0x3A), Rgb(0x1C, 0x19, 0x17),
        Rgb(0x6D, 0x28, 0xD9), Rgb(0xC2, 0x41, 0x0C), Rgb(0xB4, 0x53, 0x09), Rgb(0xB9, 0x1C, 0x1C));

    public static SchematicTheme Dark { get; } = new(
        Rgb(0x26, 0x22, 0x20), Rgb(0x4A, 0x43, 0x3D), Rgb(0x60, 0xA5, 0xFA), Rgb(0x60, 0xA5, 0xFA),
        Rgb(0xF2, 0xA9, 0x7E), Rgb(0xA3, 0x9A, 0x92), Rgb(0x4A, 0xDE, 0x80), Rgb(0xED, 0xE8, 0xE3),
        Rgb(0xC4, 0xB5, 0xFD), Rgb(0xF2, 0x68, 0x1C), Rgb(0xFB, 0xBF, 0x24), Rgb(0xF8, 0x71, 0x71));

    /// <summary>The sheet colours for <paramref name="variant"/> from the tokens around <paramref name="host"/>.</summary>
    public static SchematicTheme Resolve(IResourceHost host, ThemeVariant variant)
    {
        ArgumentNullException.ThrowIfNull(host);
        var fallback = variant == ThemeVariant.Dark ? Dark : Light;
        Color Token(string name, Color otherwise) =>
            host.TryFindResource($"MelangeSchematic{name}Color", variant, out var value) && value is Color c ? c : otherwise;

        return new SchematicTheme(
            Token("Background", fallback.Background), Token("Grid", fallback.Grid), Token("Wire", fallback.Wire),
            Token("Junction", fallback.Junction), Token("Body", fallback.Body), Token("Pin", fallback.Pin),
            Token("Label", fallback.Label), Token("Text", fallback.Text), Token("Directive", fallback.Directive),
            Token("Selection", fallback.Selection), Token("Highlight", fallback.Highlight), Token("Marker", fallback.Marker));
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
