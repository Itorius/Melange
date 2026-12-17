using Avalonia.Headless;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace Melange.Controls.Tests;

/// <summary>
/// Renders every Melange control style in light and dark and saves the frames as screenshots
/// (TestResults/screenshots/gallery-*.png).
/// </summary>
public class GalleryTests
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task The_gallery_renders_in_the_theme_colours(string variantName) => Headless.RunAsync(() =>
    {
        var variant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var theme = (Styles)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/MelangeTheme.axaml"));
        var window = new Window { Width = 960, Height = 640, RequestedThemeVariant = variant };
        window.Styles.Add(theme);
        window.Content = Gallery(window);
        window.Show();
        window.UpdateLayout();

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"gallery-{variantName.ToLowerInvariant()}");

        Assert.True(window.TryFindResource("MelangeBackgroundColor", variant, out var background));
        Assert.True(window.TryFindResource("MelangeAccentColor", variant, out var accent));
        Assert.Equal((Color)background!, Pixels.At(frame, 2, 638));

        // The checked icon toggle draws its icon in the accent.
        var toggle = window.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Name == "CheckedToggle");
        var centre = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value;
        Assert.True(AnyNear(frame, centre, 8, (Color)accent!), "The checked toggle's icon is not in the accent colour.");

        // The accent button is filled with the accent.
        var accentButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AccentButton");
        var corner = accentButton.TranslatePoint(new Point(4, accentButton.Bounds.Height / 2), window)!.Value;
        Assert.True(Pixels.IsNear(frame, corner.X, corner.Y, (Color)accent!, 12), "The accent button is not filled with the accent colour.");
        window.Close();
    });

    private static bool AnyNear(WriteableBitmap frame, Point centre, int radius, Color colour)
    {
        for (var dy = -radius; dy <= radius; dy += 2)
        {
            for (var dx = -radius; dx <= radius; dx += 2)
            {
                if (Pixels.IsNear(frame, centre.X + dx, centre.Y + dy, colour, 24))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static Control Gallery(Window window)
    {
        Geometry Icon(string name) => window.TryFindResource("Icon." + name, out var g) ? (Geometry)g! : throw new InvalidOperationException(name);
        Icon IconOf(string name) => new() { Data = Icon(name) };

        var text = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "Heading", Classes = { "heading" } },
                new TextBlock { Text = "Subheading", Classes = { "subheading" } },
                new TextBlock { Text = "Body text: the circuit and the waveforms are the content." },
                new TextBlock { Text = "Muted label", Classes = { "muted" } },
                new TextBlock { Text = "Caption", Classes = { "caption" } },
                new TextBlock { Text = "1.500 kΩ   12.345 ms", Classes = { "mono" } },
            },
        };

        var buttons = new WrapPanel
        {
            Children =
            {
                new Button { Content = "Button", Margin = new Thickness(0, 0, 8, 8) },
                new Button { Name = "AccentButton", Content = "Run", Classes = { "accent" }, Margin = new Thickness(0, 0, 8, 8) },
                new Button { Content = "Disabled", IsEnabled = false, Margin = new Thickness(0, 0, 8, 8) },
                new ToggleButton { Content = "Toggle", IsChecked = true, Margin = new Thickness(0, 0, 8, 8) },
                new Button { Content = IconOf("ZoomIn"), Classes = { "icon" } },
                new Button { Content = IconOf("ZoomOut"), Classes = { "icon" } },
                new ToggleButton { Name = "CheckedToggle", Content = IconOf("Crosshair"), Classes = { "icon" }, IsChecked = true },
                new ToggleButton { Content = IconOf("ChartLine"), Classes = { "icon" } },
            },
        };

        var inputs = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBox { Text = "1.5k", Width = 200, HorizontalAlignment = HorizontalAlignment.Left },
                new TextBox { PlaceholderText = "Filter vectors", Width = 200, HorizontalAlignment = HorizontalAlignment.Left },
                new ComboBox { ItemsSource = new[] { "Transient", "AC" }, SelectedIndex = 0, Width = 200 },
                new CheckBox { Content = "Show grid", IsChecked = true },
            },
        };

        var list = new ListBox { ItemsSource = new[] { "V(out)", "V(in)", "I(R1)", "I(C1)" }, SelectedIndex = 0, Width = 200, Height = 140 };

        var tabs = new TabControl
        {
            ItemsSource = new[] { "rc.msch", "tran.raw", "ac.raw" },
            SelectedIndex = 1,
            Height = 100,
        };

        var icons = new WrapPanel { Width = 420 };
        foreach (var key in window.FindAllIconKeys())
        {
            icons.Children.Add(new Icon { Data = Icon(key), Margin = new Thickness(6) });
        }

        var menu = new Menu
        {
            Items =
            {
                new MenuItem { Header = "_File" },
                new MenuItem { Header = "_Edit" },
                new MenuItem { Header = "_View" },
            },
        };

        var left = new StackPanel { Spacing = 16, Width = 440, Children = { text, buttons, inputs } };
        var right = new StackPanel { Spacing = 16, Children = { list, tabs, icons } };
        var columns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 32, Margin = new Thickness(16), Children = { left, right } };
        return new DockPanel { Children = { menu, columns } }.Also(_ => DockPanel.SetDock(menu, Dock.Top));
    }
}

internal static class GalleryExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }

    public static IEnumerable<string> FindAllIconKeys(this Window window)
    {
        var icons = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/Icons.axaml"));
        return icons.Keys.Cast<string>().Order().Select(k => k["Icon.".Length..]);
    }
}
