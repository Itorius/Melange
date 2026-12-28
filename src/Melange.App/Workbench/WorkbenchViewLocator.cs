using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Dock.Model.Core;
using Melange.App.Views;

namespace Melange.App.Workbench;

/// <summary>
/// Builds the view for a workbench pane from its id. The view's data context is the pane's
/// context, kept in step when the context changes (a new window view model, say), so a view
/// never sees the Dock model itself.
/// </summary>
public sealed class WorkbenchViewLocator : IDataTemplate
{
    public bool Match(object? data) => data is IDockable { Id: { } id } && WorkbenchIds.Dockables.Contains(id);

    public Control? Build(object? param)
    {
        if (param is not IDockable dockable)
        {
            return null;
        }

        Control view = dockable.Id switch
        {
            WorkbenchIds.Settings => new SettingsView(),
            WorkbenchIds.SchematicDocument => new SchematicEditorView(),
            WorkbenchIds.Project => new ProjectPane(),
            WorkbenchIds.Library => new LibraryPane(),
            WorkbenchIds.Inspector => new InspectorPane(),
            WorkbenchIds.Simulation => new SimulationPane(),
            WorkbenchIds.Log => new LogPane(),
            WorkbenchIds.Results => new ResultsView(),
            WorkbenchIds.Problems => new ProblemsPane(),
            _ => throw new ArgumentException($"{dockable.Id} is not a workbench pane.", nameof(param)),
        };
        view.DataContext = dockable.Context;
        if (dockable is INotifyPropertyChanged notifying)
        {
            notifying.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(IDockable.Context))
                {
                    view.DataContext = dockable.Context;
                }
            };
        }

        // The content presenter makes the dockable the data context of what it shows; the
        // decorator takes that, and the view keeps its own.
        return new Decorator { Child = view };
    }
}
