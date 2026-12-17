using Avalonia.Data.Converters;

namespace Melange.App.ViewModels;

public static class PaletteConverters
{
    /// <summary>Full opacity for a line that can run, dimmed for one that cannot run now.</summary>
    public static IValueConverter EnabledOpacity { get; } = new FuncValueConverter<bool, double>(enabled => enabled ? 1.0 : 0.45);
}
