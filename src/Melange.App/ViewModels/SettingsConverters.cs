using Avalonia.Data.Converters;
using Melange.Application.Settings;

namespace Melange.App.ViewModels;

public static class SettingsConverters
{
    public static IValueConverter ThemeName { get; } = new FuncValueConverter<ThemePreference, string>(theme => theme switch
    {
        ThemePreference.Light => "Light",
        ThemePreference.Dark => "Dark",
        _ => "Follow the system",
    });
}
