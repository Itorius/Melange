using Avalonia.Data.Converters;

namespace Melange.App.ViewModels;

public static class PathConverters
{
    /// <summary>"/runs/tran.raw" is "tran.raw".</summary>
    public static IValueConverter FileName { get; } = new FuncValueConverter<string, string>(path => Path.GetFileName(path) ?? string.Empty);

    /// <summary>"/runs/tran.raw" is "/runs".</summary>
    public static IValueConverter Folder { get; } = new FuncValueConverter<string, string>(path => Path.GetDirectoryName(path) ?? string.Empty);
}
