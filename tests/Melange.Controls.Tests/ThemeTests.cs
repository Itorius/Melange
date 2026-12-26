using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Melange.Controls.Plotting;
using Melange.Controls.Theme;

namespace Melange.Controls.Tests;

public class ThemeTests
{
    private static readonly ThemeVariant[] Variants = [ThemeVariant.Light, ThemeVariant.Dark];

    private static readonly string[] Backgrounds = ["MelangeBackgroundColor", "MelangeSurfaceColor", "MelangeSurfaceRaisedColor"];

    // Every colour that is drawn as text on the backgrounds above.
    private static readonly string[] TextColours =
    [
        "MelangeTextColor", "MelangeTextMutedColor", "MelangeAccentColor",
        "MelangeErrorColor", "MelangeWarningColor", "MelangeSuccessColor", "MelangeInfoColor",
    ];

    public static TheoryData<string, string, string> TextPairs()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var variant in Variants)
        {
            foreach (var text in TextColours)
            {
                foreach (var background in Backgrounds)
                {
                    data.Add(variant.ToString(), text, background);
                }
            }

            data.Add(variant.ToString(), "MelangeOnAccentColor", "MelangeAccentColor");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TextPairs))]
    public Task Text_tokens_meet_WCAG_AA_on_every_background(string variant, string text, string background) => Headless.RunAsync(() =>
    {
        var theme = LoadTheme();
        var themeVariant = variant == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;

        var ratio = ContrastRatio(Colour(theme, text, themeVariant), Colour(theme, background, themeVariant));

        Assert.True(ratio >= 4.5, $"{text} on {background} ({variant}) has contrast {ratio:F2}:1; WCAG AA needs 4.5:1.");
    });

    /// <summary>
    /// VA monitors change slowly between very dark shades, so a thin line that differs much from its
    /// background shimmers while the window moves. The line must still be visible.
    /// </summary>
    [Theory]
    [InlineData("MelangeBackgroundColor")]
    [InlineData("MelangeSurfaceColor")]
    public Task Dark_dividers_stay_close_to_the_backgrounds_beside_them(string background) => Headless.RunAsync(() =>
    {
        var theme = LoadTheme();
        var line = Colour(theme, "MelangeDividerColor", ThemeVariant.Dark);
        var beside = Colour(theme, background, ThemeVariant.Dark);

        Assert.InRange(line.R - beside.R, 8, 24);
        Assert.InRange(line.G - beside.G, 8, 24);
        Assert.InRange(line.B - beside.B, 8, 24);
    });

    [Fact]
    public Task Both_variants_define_the_same_tokens() => Headless.RunAsync(() =>
    {
        var tokens = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/Tokens.axaml"));

        var lightDictionary = (ResourceDictionary)tokens.ThemeDictionaries[ThemeVariant.Light];
        var light = lightDictionary.Keys.Cast<string>().Order().ToArray();
        var dark = ((ResourceDictionary)tokens.ThemeDictionaries[ThemeVariant.Dark]).Keys.Cast<string>().Order().ToArray();

        Assert.NotEmpty(light);
        Assert.Equal(light, dark);

        // Every colour has a brush in the same variant (brushes are per variant, so a window
        // with its own RequestedThemeVariant gets its own colours).
        foreach (var key in light.Where(k => k.EndsWith("Color", StringComparison.Ordinal)))
        {
            var brush = key[..^"Color".Length] + "Brush";
            Assert.True(lightDictionary.ContainsKey(brush), $"{key} has no {brush}.");
        }
    });

    [Theory]
    [InlineData("SystemAccentColor", "MelangeAccentColor")]
    [InlineData("SystemRegionColor", "MelangeBackgroundColor")]
    [InlineData("SystemErrorTextColor", "MelangeErrorColor")]
    public Task Fluent_palette_matches_the_tokens(string fluentKey, string token) => Headless.RunAsync(() =>
    {
        var theme = LoadTheme();

        foreach (var variant in Variants)
        {
            Assert.Equal(Colour(theme, token, variant), Colour(theme, fluentKey, variant));
        }
    });

    [Fact]
    public Task Light_and_dark_resolve_to_different_colours() => Headless.RunAsync(() =>
    {
        var theme = LoadTheme();

        Assert.NotEqual(Colour(theme, "MelangeBackgroundColor", ThemeVariant.Light), Colour(theme, "MelangeBackgroundColor", ThemeVariant.Dark));
        Assert.NotEqual(Colour(theme, "MelangeTextColor", ThemeVariant.Light), Colour(theme, "MelangeTextColor", ThemeVariant.Dark));
    });

    [Theory]
    [InlineData(0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 21.0)]
    [InlineData(0x77, 0x77, 0x77, 0xFF, 0xFF, 0xFF, 4.48)]
    public void Contrast_ratio_follows_WCAG(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2, double expected) =>
        Assert.Equal(expected, ContrastRatio(Color.FromRgb(r1, g1, b1), Color.FromRgb(r2, g2, b2)), 2);

    [Fact]
    public Task Built_in_plot_colours_equal_the_plot_tokens() => Headless.RunAsync(() =>
    {
        var window = new Window();
        window.Styles.Add(LoadTheme());

        Assert.Equal(PlotTheme.Light, PlotTheme.Resolve(window, ThemeVariant.Light));
        Assert.Equal(PlotTheme.Dark, PlotTheme.Resolve(window, ThemeVariant.Dark));
    });

    [Fact]
    public void Plot_text_meets_WCAG_AA()
    {
        foreach (var theme in new[] { PlotTheme.Light, PlotTheme.Dark })
        {
            Assert.True(ContrastRatio(theme.Foreground, theme.Background) >= 4.5);
            Assert.True(ContrastRatio(theme.Axis, theme.Background) >= 4.5);
            Assert.True(ContrastRatio(theme.Cursor, theme.Background) >= 4.5);
        }
    }

    [Fact]
    public void Every_trace_colour_stands_out_on_both_plot_backgrounds()
    {
        Assert.Equal(TracePalette.Colors.Count, TracePalette.Colors.Distinct().Count());
        foreach (var colour in TracePalette.Colors)
        {
            foreach (var theme in new[] { PlotTheme.Light, PlotTheme.Dark })
            {
                var ratio = ContrastRatio(colour, theme.Background);
                Assert.True(ratio >= 3, $"Trace colour {colour} has {ratio:F2}:1 on {theme.Background}; graphics need 3:1.");
            }
        }
    }

    [Fact]
    public Task The_plot_follows_a_theme_switch() => Headless.RunAsync(() =>
    {
        var plot = new WaveformPlot();
        var window = new Window { Content = plot, RequestedThemeVariant = ThemeVariant.Light };
        window.Styles.Add(LoadTheme());
        window.Show();

        Assert.Equal(PlotTheme.Light, plot.PlotColours);
        window.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.Equal(PlotTheme.Dark, plot.PlotColours);
        window.Close();
    });

    private static Styles LoadTheme() => (Styles)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/MelangeTheme.axaml"));

    private static Color Colour(Styles theme, string key, ThemeVariant variant)
    {
        Assert.True(theme.TryGetResource(key, variant, out var value), $"{key} is not defined for {variant}.");
        return Assert.IsType<Color>(value);
    }

    /// <summary>The WCAG 2 contrast ratio of two opaque colours.</summary>
    internal static double ContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double RelativeLuminance(Color c) =>
        (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));

    private static double Linear(byte channel)
    {
        var s = channel / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}
