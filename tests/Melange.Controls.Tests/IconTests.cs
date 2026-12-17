using Avalonia.Headless;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Markup.Xaml;

namespace Melange.Controls.Tests;

public class IconTests
{
    public static TheoryData<string> IconKeys()
    {
        var data = new TheoryData<string>();
        // The list in tools/icons is the source of the generated dictionary.
        foreach (var key in ReadIconList())
        {
            data.Add(key);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(IconKeys))]
    public Task Every_icon_parses_and_fits_the_grid(string key) => Headless.RunAsync(() =>
    {
        var icons = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/Icons.axaml"));

        Assert.True(icons.TryGetResource(key, null, out var value), $"{key} is missing from Icons.axaml.");
        var geometry = Assert.IsAssignableFrom<Geometry>(value);
        var bounds = geometry.Bounds;
        Assert.True(bounds.Width > 0 || bounds.Height > 0, $"{key} is empty.");
        Assert.True(bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= 24.5 && bounds.Bottom <= 24.5, $"{key} spills out of the 24 px grid: {bounds}.");
    });

    [Fact]
    public Task The_dictionary_holds_exactly_the_listed_icons() => Headless.RunAsync(() =>
    {
        var icons = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/Icons.axaml"));

        Assert.Equal(ReadIconList().Order(), icons.Keys.Cast<string>().Order());
    });

    [Fact]
    public Task An_icon_is_stroked_in_its_foreground() => Headless.RunAsync(() =>
    {
        var icons = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/Icons.axaml"));
        icons.TryGetResource("Icon.Square", null, out var square);
        var icon = new Icon { Data = (Geometry)square!, Foreground = Brushes.Red, Width = 48, Height = 48, StrokeThickness = 3 };
        var window = new Window { Width = 100, Height = 100, Background = Brushes.White, Content = icon };
        window.Show();
        window.UpdateLayout();

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        var origin = icon.TranslatePoint(new Point(0, 0), window)!.Value;

        // Lucide's square is a rect from 3 to 21: at 48 px its left edge is at x = 6, 3 px wide; its centre is empty.
        Assert.True(Pixels.IsNear(frame, origin.X + 6, origin.Y + 24, Colors.Red));
        Assert.False(Pixels.IsNear(frame, origin.X + 24, origin.Y + 24, Colors.Red));
        window.Close();
    });

    [Fact]
    public Task An_icon_has_a_16_px_default_size() => Headless.RunAsync(() =>
    {
        var icon = new Icon();
        Assert.Equal(16, icon.Width);
        Assert.Equal(16, icon.Height);
        Assert.Equal(1.5, icon.StrokeThickness);
    });

    private static IEnumerable<string> ReadIconList()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var list = Path.Combine(dir.FullName, "tools", "icons", "icons.txt");
            if (File.Exists(list))
            {
                return File.ReadAllLines(list)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith('#'))
                    .Select(n => "Icon." + string.Concat(n.Split('-').Select(p => char.ToUpperInvariant(p[0]) + p[1..])))
                    .ToList();
            }
        }

        throw new InvalidOperationException("tools/icons/icons.txt not found.");
    }
}
