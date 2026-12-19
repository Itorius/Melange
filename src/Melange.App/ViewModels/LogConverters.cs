using Avalonia.Data.Converters;
using Melange.Application;

namespace Melange.App.ViewModels;

/// <summary>Converters for the Log pane's netlist diff.</summary>
public static class LogConverters
{
    /// <summary>A diff line as shown: its mark, then the line.</summary>
    public static IValueConverter DiffText { get; } = new FuncValueConverter<DiffLine, string>(line => $"{line.Kind} {line.Text}");

    public static IValueConverter IsAdded { get; } = new FuncValueConverter<DiffLine, bool>(line => line.Kind == '+');

    public static IValueConverter IsRemoved { get; } = new FuncValueConverter<DiffLine, bool>(line => line.Kind == '-');
}
