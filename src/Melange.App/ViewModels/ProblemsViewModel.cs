using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Core;
using Melange.Core.Diagnostics;

namespace Melange.App.ViewModels;

/// <summary>One line of the Problems pane.</summary>
public sealed record ProblemItem(Diagnostic Diagnostic)
{
    public string Message => Diagnostic.Message;

    public string Code => Diagnostic.Code;

    public bool IsError => Diagnostic.IsError;

    public string Severity => Diagnostic.Severity.ToString();

    public IReadOnlyList<ObjectId> Objects => Diagnostic.Objects;
}

/// <summary>The Problems pane: the live checks of the schematic, errors first. Choosing a line selects its objects.</summary>
public sealed partial class ProblemsViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;

    public ProblemsViewModel(SchematicEditorViewModel editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SchematicEditorViewModel.Checks))
            {
                Refresh();
            }
        };
        Refresh();
    }

    public ObservableCollection<ProblemItem> Items { get; } = [];

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    public bool IsEmpty => Items.Count == 0;

    /// <summary>Selects and reveals the objects of a problem.</summary>
    public void Show(ProblemItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _editor.Reveal(item.Objects);
    }

    private void Refresh()
    {
        var diagnostics = _editor.Checks?.Diagnostics ?? [];
        Items.Clear();
        foreach (var diagnostic in diagnostics.OrderByDescending(d => d.Severity == DiagnosticSeverity.Error).ThenBy(d => d.Message, StringComparer.Ordinal))
        {
            Items.Add(new ProblemItem(diagnostic));
        }

        var errors = diagnostics.Count(d => d.IsError);
        var warnings = diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
        Summary = Items.Count == 0 ? "No problems" : $"{Plural(errors, "error")}, {Plural(warnings, "warning")}";
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static string Plural(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";
}
