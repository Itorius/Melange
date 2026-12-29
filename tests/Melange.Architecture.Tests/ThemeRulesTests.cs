using System.Text.RegularExpressions;

namespace Melange.Architecture.Tests;

/// <summary>
/// Colours live in the theme (src/Melange.Controls/Theme), so a theme switch reaches every view
/// (docs/architecture/11-design-system.md).
/// </summary>
public partial class ThemeRulesTests
{
    private const string ThemeFolder = "src/Melange.Controls/Theme/";

    [Fact]
    public void No_AXAML_outside_the_theme_names_a_hex_colour() =>
        AssertNone(HexColour(), "Use a Melange token (DynamicResource Melange…Brush) instead of a raw colour");

    // Controls and panels have the theme's two sizes, so a corner is never square or odd by accident.
    [Fact]
    public void No_AXAML_outside_the_theme_names_a_corner_radius() =>
        AssertNone(CornerRadius(), "Use MelangeControlCornerRadius or MelangePanelCornerRadius instead of a number");

    private static void AssertNone(Regex pattern, string advice)
    {
        var root = RepositoryRoot.Find();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.axaml", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith(ThemeFolder, StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(files);

        var violations = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(Path.Combine(root, file));
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match match in pattern.Matches(lines[i]))
                {
                    violations.Add($"{file}:{i + 1}: {match.Value}");
                }
            }
        }

        Assert.True(violations.Count == 0, advice + ":\n  " + string.Join("\n  ", violations));
    }

    [Theory]
    [InlineData("Background=\"#33D13438\"", true)]
    [InlineData("<Color>#fff</Color>", true)]
    [InlineData("Fill=\"#FFAA00\"", true)]
    [InlineData("Source=\"avares://x/y.png\"", false)]
    [InlineData("FontFamily=\"fonts:Inter#Inter\"", false)]
    [InlineData("Text=\"Issue #42\"", false)]
    [InlineData("Text=\"&#x2192;\"", false)]
    public void Hex_colours_are_recognised(string line, bool isColour) =>
        Assert.Equal(isColour, HexColour().IsMatch(line));

    [Theory]
    [InlineData("<Border CornerRadius=\"4\" />", true)]
    [InlineData("<Setter Property=\"CornerRadius\" Value=\"0,0,4,4\" />", true)]
    [InlineData("<Border CornerRadius=\"{DynamicResource MelangePanelCornerRadius}\" />", false)]
    public void Corner_radii_are_recognised(string line, bool isNumber) =>
        Assert.Equal(isNumber, CornerRadius().IsMatch(line));

    [GeneratedRegex(@"CornerRadius"" Value=""\d[^""]*""|CornerRadius=""\d[^""]*""")]
    private static partial Regex CornerRadius();

    // "#" then 3, 4, 6 or 8 hex digits, inside an attribute value or element text, not part of a
    // character reference (&#x…;) or a font name (fonts:Inter#Inter).
    [GeneratedRegex(@"(?<=[""'>\s])#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3,4})(?![0-9A-Za-z])")]
    private static partial Regex HexColour();
}
