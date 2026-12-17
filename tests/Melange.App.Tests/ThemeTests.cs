using Avalonia.Media;
using Avalonia.Styling;
using Melange.App.Views;

namespace Melange.App.Tests;

public sealed class ThemeTests
{
    [Fact]
    public Task The_app_follows_the_OS_theme_by_default() => Headless.RunAsync(() =>
        Assert.Equal(ThemeVariant.Default, Avalonia.Application.Current!.RequestedThemeVariant));

    [Fact]
    public Task The_window_switches_theme_live() => Headless.RunAsync(() =>
    {
        var app = Avalonia.Application.Current!;
        var window = new MainWindow();
        window.Show();
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
            var light = Background(window);
            app.RequestedThemeVariant = ThemeVariant.Dark;
            var dark = Background(window);

            Assert.Equal(Token("MelangeBackgroundColor", ThemeVariant.Light), light);
            Assert.Equal(Token("MelangeBackgroundColor", ThemeVariant.Dark), dark);
            Assert.NotEqual(light, dark);
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Default;
            window.Close();
        }
    });

    private static Color Background(MainWindow window) => Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color;

    private static Color Token(string key, ThemeVariant variant)
    {
        Assert.True(Avalonia.Application.Current!.TryGetResource(key, variant, out var value));
        return Assert.IsType<Color>(value);
    }
}
