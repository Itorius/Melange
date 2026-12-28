using Avalonia.Data.Converters;
using Dock.Model.Core;

namespace Melange.App.Workbench;

/// <summary>Whether a dock shows tabs, from its id, how many panes it has and (for tools) the panes.</summary>
public static class TabVisibility
{
    /// <summary>The schematic's dock shows tabs once something else is docked with it.</summary>
    public static IMultiValueConverter Documents { get; } = new FuncMultiValueConverter<object?, bool>(values =>
    {
        var all = values.ToList();
        return all is not [WorkbenchIds.Documents, int and < 2];
    });

    /// <summary>One tool needs no tabs, and the activity rail picks those of the left dock unless others were moved there.</summary>
    public static IMultiValueConverter Tools { get; } = new FuncMultiValueConverter<object?, bool>(values =>
    {
        var all = values.ToList();
        return all is [var id, int and > 1, IEnumerable<IDockable> panes]
            && (id as string != WorkbenchIds.LeftDock || panes.Any(p => !WorkbenchIds.LeftTools.Contains(p.Id)));
    });
}
