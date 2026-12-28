using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Schematic;

namespace Melange.App.ViewModels;

/// <summary>One line of the Problems pane.</summary>
/// <param name="Diagnostic">The problem.</param>
/// <param name="Source">Where it comes from: "Check" (the live checks), "Simulator" or "Netlist" (the last run), or "Import".</param>
public sealed record ProblemItem(Diagnostic Diagnostic, string Source = "Check")
{
    public string Message => Diagnostic.Message;

    public string Code => Diagnostic.Code;

    public bool IsError => Diagnostic.IsError;

    public string Severity => Diagnostic.Severity.ToString();

    public IReadOnlyList<ObjectId> Objects => Diagnostic.Objects;

    /// <summary>What the fix does, such as "Move analysis to profile"; null when there is none.</summary>
    public string? FixLabel { get; init; }

    /// <summary>Makes the fix; null when there is none.</summary>
    public IRelayCommand? Fix { get; init; }

    public bool HasFix => Fix is not null;
}

/// <summary>
/// The Problems pane: the live checks of the schematic, what the simulator said in the last run (mapped to parts
/// through the netlist's source map) and analysis directives left on the sheet, errors first. Choosing a line
/// selects its objects; some lines offer a fix.
/// </summary>
public sealed partial class ProblemsViewModel : ObservableObject
{
    public const string AnalysisOnSheetCode = "sheet.analysis-directive";

    private readonly SchematicEditorViewModel _editor;

    public ProblemsViewModel(SchematicEditorViewModel editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SchematicEditorViewModel.Checks) or nameof(SchematicEditorViewModel.RunDiagnostics) or nameof(SchematicEditorViewModel.ImportReport))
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

    public bool HasErrors => Items.Any(i => i.IsError);

    public bool HasOnlyWarnings => !IsEmpty && !HasErrors;

    /// <summary>Selects and reveals the objects of a problem.</summary>
    public void Show(ProblemItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _editor.Reveal(item.Objects);
    }

    private void Refresh()
    {
        var items = new List<ProblemItem>();
        var seen = new HashSet<(string, string, string)>();
        void Add(ProblemItem item)
        {
            if (seen.Add((item.Code, item.Message, string.Join(',', item.Objects))))
            {
                items.Add(item);
            }
        }

        foreach (var diagnostic in _editor.Checks?.Diagnostics ?? [])
        {
            Add(new ProblemItem(diagnostic));
        }

        foreach (var diagnostic in _editor.RunDiagnostics)
        {
            Add(new ProblemItem(diagnostic, diagnostic.Location is { } at && !string.IsNullOrEmpty(at.File) ? "Simulator" : "Netlist"));
        }

        foreach (var diagnostic in _editor.ImportReport)
        {
            Add(new ProblemItem(diagnostic, diagnostic.Code.StartsWith("export.", StringComparison.Ordinal) ? "Export" : "Import"));
        }

        foreach (var directive in _editor.Session.Schematic.Sheets.SelectMany(s => s.Objects.Values.OfType<Directive>()))
        {
            if (AnalysisOnSheet(directive) is { } item)
            {
                Add(item);
            }
        }

        Items.Clear();
        foreach (var item in items.OrderByDescending(i => i.IsError).ThenBy(i => i.Diagnostic.Severity == DiagnosticSeverity.Info).ThenBy(i => i.Message, StringComparer.Ordinal))
        {
            Items.Add(item);
        }

        var errors = items.Count(i => i.IsError);
        var warnings = items.Count(i => i.Diagnostic.Severity == DiagnosticSeverity.Warning);
        Summary = Items.Count == 0 ? "No problems" : $"{Plural(errors, "error")}, {Plural(warnings, "warning")}";
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(HasOnlyWarnings));
    }

    /// <summary>
    /// A directive with an analysis line (.tran and the like) would be written beside the profile's analysis; the
    /// fix moves it into a profile, named after the analysis, in one undo step.
    /// </summary>
    private ProblemItem? AnalysisOnSheet(Directive directive)
    {
        var line = directive.Text.ReplaceLineEndings("\n").Split('\n').FirstOrDefault(AnalysisDirective.IsAnalysisCard);
        if (line is null)
        {
            return null;
        }

        var card = line.Trim().Split(' ', 2)[0];
        var diagnostic = Diagnostic.Warning(AnalysisOnSheetCode, $"The {card} line on the sheet runs beside the profile's analysis. Analyses belong in a simulation profile.").For(directive.Id);
        if (!DirectiveToProfile.CanConvert(directive))
        {
            return new ProblemItem(diagnostic);
        }

        return new ProblemItem(diagnostic)
        {
            FixLabel = "Move to profile",
            Fix = new RelayCommand(() => MoveToProfile(directive.Id)),
        };
    }

    private void MoveToProfile(ObjectId directiveId)
    {
        if (_editor.Session.Schematic.FindSheetOf(directiveId)?.Find(directiveId) is not Directive directive)
        {
            return;
        }

        var line = directive.Text.ReplaceLineEndings("\n").Split('\n').First(AnalysisDirective.IsAnalysisCard);
        if (AnalysisDirective.Parse(line, out _, out _) is not { } analysis)
        {
            return;
        }

        var name = DirectiveToProfile.DefaultName(analysis);
        try
        {
            _editor.Session.Execute(new DirectiveToProfile(directiveId, name));
            _editor.Session.SetActiveProfile(name);
        }
        catch (EditException e)
        {
            _editor.ShowError(e.Message);
        }
    }

    private static string Plural(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";
}
