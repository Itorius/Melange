using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.Schematic;
using Melange.Schematic.Hierarchy;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>
/// The Project pane: the project's sheets with the blocks on them, its simulation profiles with their runs, newest
/// first, and result files opened besides. Everything that is shown elsewhere in the window is opened here.
/// </summary>
public sealed partial class ProjectPaneViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;
    private readonly SimulationPaneViewModel _simulation;
    private readonly RunHistoryViewModel _history;
    private readonly ResultsViewModel _results;
    private readonly ProjectNode _schematics = new("schematics", ProjectNodeKind.Schematics) { Title = "Schematics" };
    private readonly ProjectNode _simulations = new("simulations", ProjectNodeKind.Simulations) { Title = "Simulations" };
    private readonly ProjectNode _files = new("files", ProjectNodeKind.Files) { Title = "Other files" };

    public ProjectPaneViewModel(SchematicEditorViewModel editor, SimulationPaneViewModel simulation, RunHistoryViewModel history, ResultsViewModel results)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _simulation = simulation ?? throw new ArgumentNullException(nameof(simulation));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _results = results ?? throw new ArgumentNullException(nameof(results));
        Groups = [_schematics, _simulations];
        editor.PropertyChanged += (_, e) =>
        {
            // The editor refreshes on every session change; DocumentTitle is the last thing it tells.
            if (e.PropertyName is nameof(SchematicEditorViewModel.Path))
            {
                UpdateSheets();
            }
            else if (e.PropertyName is nameof(SchematicEditorViewModel.DocumentTitle))
            {
                Update();
            }
        };
        history.RunsListed += (_, _) => UpdateSimulations();
        results.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ResultsViewModel.Current))
            {
                UpdateSimulations();
                UpdateFiles();
            }
        };
        ((INotifyCollectionChanged)results.Files).CollectionChanged += (_, _) => UpdateFiles();
        Update();
    }

    /// <summary>The top rows: schematics, simulations and, when there are any, other files.</summary>
    public System.Collections.ObjectModel.ObservableCollection<ProjectNode> Groups { get; }

    [ObservableProperty]
    public partial ProjectNode? Selected { get; set; }

    /// <summary>The runs' number and size, for the line below the tree.</summary>
    [ObservableProperty]
    public partial string Total { get; private set; } = "";

    /// <summary>Runs an app command (the shortcut registry's id); set by the window.</summary>
    public Action<string>? Execute { get; set; }

    /// <summary>Opens a result file; set by the window.</summary>
    public Func<string, Task>? OpenFile { get; set; }

    /// <summary>Raised to let the user type a new name for a row; the view shows a box there and calls <see cref="Rename"/>.</summary>
    public event EventHandler<ProjectNode>? RenameRequested;

    private IReadOnlyList<ProjectNode> _picked = [];

    /// <summary>The runs that are selected, newest first; other selected rows are left out.</summary>
    public IReadOnlyList<RunItemViewModel> PickedRuns =>
        [.. _picked.Select(n => n.Run).OfType<RunItemViewModel>().OrderByDescending(r => r.Record.Info.Started)];

    public bool HasSeveralRuns => PickedRuns.Count > 1;

    /// <summary>How many runs are selected, for the bar with what can be done with them.</summary>
    public string PickedText => $"{PickedRuns.Count} runs selected";

    /// <summary>Tells which rows are selected (Ctrl or Shift and a click selects several).</summary>
    public void Pick(IEnumerable<ProjectNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        _picked = [.. nodes.Where(n => n.IsRun)];
        NotifyPicked();
    }

    private void NotifyPicked()
    {
        OnPropertyChanged(nameof(PickedRuns));
        OnPropertyChanged(nameof(HasSeveralRuns));
        OnPropertyChanged(nameof(PickedText));
        ComparePickedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Draws the selected runs in one plot.</summary>
    [RelayCommand(CanExecute = nameof(CanComparePicked))]
    private Task ComparePickedAsync() => _history.CompareTogether?.Invoke([.. PickedRuns.Select(r => r.Record)]) ?? Task.CompletedTask;

    private bool CanComparePicked() => PickedRuns.Count(r => r.HasResults) > 1;

    /// <summary>Deletes the selected runs, after asking once.</summary>
    [RelayCommand]
    private Task DeletePickedAsync() => _history.DeleteRunsAsync(PickedRuns);

    /// <summary>Deletes all runs of the project, also those of simulations that are gone, after asking once.</summary>
    [RelayCommand]
    private Task DeleteAllAsync() => _history.DeleteRunsAsync([.. _history.Runs]);

    partial void OnSelectedChanged(ProjectNode? value)
    {
        // The Log pane shows the output of the run that is picked here.
        _history.Selected = value?.Run;
    }

    /// <summary>Opens what a row stands for (a double click, or Enter).</summary>
    public void Open(ProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        switch (node.Kind)
        {
            case ProjectNodeKind.Sheet:
                _editor.ShowSheet(node.Sheet, node.Path);
                Execute?.Invoke(AppCommands.ShowSchematic);
                break;
            case ProjectNodeKind.Profile when IsInProject(node):
                _simulation.ActiveProfile = node.Title;
                if (_results.ShowLast(node.Title))
                {
                    Execute?.Invoke(AppCommands.ShowResults);
                }
                else if (node.Children.FirstOrDefault(c => c.Run is { HasResults: true }) is { } newest)
                {
                    Open(newest);
                }

                break;
            case ProjectNodeKind.Run when node.Run is { HasResults: true } run:
                _history.OpenRun?.Invoke(run.Record);
                break;
            case ProjectNodeKind.File:
                if (OpenedFile(node) is { } file)
                {
                    _results.ShowFile(file);
                }
                else if (node.FilePath is { } path)
                {
                    OpenFile?.Invoke(path);
                }

                break;
        }
    }

    /// <summary>What can be done with a row, for its menu.</summary>
    public IReadOnlyList<ProjectAction> ActionsFor(ProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind switch
        {
            ProjectNodeKind.Schematics => [new("Add sheet", _editor.AddSheet)],
            ProjectNodeKind.Simulations => [.. AnalysisFormViewModel.Types.Select(type => new ProjectAction($"Add {type}", () => Add(type)))],
            ProjectNodeKind.Files => [new("Open…", () => Execute?.Invoke(AppCommands.Open))],
            ProjectNodeKind.Sheet => SheetActions(node),
            ProjectNodeKind.Profile => ProfileActions(node),
            ProjectNodeKind.Run => RunActions(node),
            _ => FileActions(node),
        };
    }

    private void Add(string type)
    {
        _simulation.AddProfileCommand.Execute(type);
        Execute?.Invoke(AppCommands.ShowSimulation);
    }

    private IReadOnlyList<ProjectAction> SheetActions(ProjectNode node)
    {
        var tab = _editor.Sheets.FirstOrDefault(s => s.Id == node.Sheet);
        return
        [
            new("Open", () => Open(node)),
            new("Place as block", tab?.CanPlace == true ? () => _editor.StartPlacing(node.Sheet) : null),
            new("Rename…", () => RenameRequested?.Invoke(this, node), StartsGroup: true),
            new("Delete sheet", _editor.Sheets.Count > 1 ? () => _editor.RemoveSheet(node.Sheet) : null),
        ];
    }

    private IReadOnlyList<ProjectAction> ProfileActions(ProjectNode node)
    {
        if (!IsInProject(node))
        {
            return [new("Not in the project any more", null)];
        }

        void Pick() => _simulation.ActiveProfile = node.Title;
        return
        [
            new("Show results", node.Children.Any(c => c.Run is { HasResults: true }) || _results.HasLast(node.Title) ? () => Open(node) : null),
            new("Run", () =>
            {
                Pick();
                Execute?.Invoke(AppCommands.Run);
            }),
            new("Set up…", () =>
            {
                Pick();
                Execute?.Invoke(AppCommands.ShowSimulation);
            }),
            new("Rename…", () => RenameRequested?.Invoke(this, node), StartsGroup: true),
            new("Duplicate", () =>
            {
                Pick();
                _simulation.DuplicateProfileCommand.Execute(null);
            }),
            new("Delete simulation", () =>
            {
                Pick();
                _simulation.DeleteProfileCommand.Execute(null);
            }),
        ];
    }

    private IReadOnlyList<ProjectAction> RunActions(ProjectNode node)
    {
        if (HasSeveralRuns && _picked.Contains(node))
        {
            var count = PickedRuns.Count;
            return
            [
                new($"Compare {count} runs", CanComparePicked() ? () => ComparePickedCommand.Execute(null) : null),
                new($"Delete {count} runs…", () => DeletePickedCommand.Execute(null), StartsGroup: true),
            ];
        }

        ProjectAction Of(string label, System.Windows.Input.ICommand command, bool startsGroup = false) =>
            new(label, node.Run is not null && Selects(node) && command.CanExecute(null) ? () => command.Execute(null) : null, startsGroup);

        return
        [
            Of("Show results", _history.OpenResultsCommand),
            Of("Compare with the shown results", _history.CompareCommand),
            Of("Open netlist", _history.OpenNetlistCommand, startsGroup: true),
            new("What changed in the netlist", node.Run?.Comparison is not null ? () => ChangesRequested?.Invoke(this, EventArgs.Empty) : null),
            Of("Show in folder", _history.RevealFolderCommand),
            Of("Delete run…", _history.DeleteCommand, startsGroup: true),
        ];
    }

    /// <summary>Raised to show what changed in the netlist of the picked run; the window shows it in the Log pane.</summary>
    public event EventHandler? ChangesRequested;

    private bool Selects(ProjectNode node)
    {
        // The commands of the history act on the picked run.
        Selected = node;
        return ReferenceEquals(_history.Selected, node.Run);
    }

    private IReadOnlyList<ProjectAction> FileActions(ProjectNode node)
    {
        var path = node.FilePath!;
        var opened = OpenedFile(node);
        return
        [
            new("Show results", node.HasProblem ? null : () => Open(node)),
            new("Show in folder", node.HasProblem || Path.GetDirectoryName(path) is not { } folder ? null : () => _history.RevealFolder?.Invoke(folder)),
            IsKept(path)
                ? new("Remove from project", () =>
                {
                    _editor.Session.ForgetResultFile(path);
                    UpdateFiles();
                }, StartsGroup: true)
                : new("Keep in project", () => _editor.Session.KeepResultFile(path), StartsGroup: true),
            new("Close", opened is null ? null : () => _results.CloseFile(opened)),
        ];
    }

    /// <summary>Whether a row can be renamed (F2).</summary>
    public bool CanRename(ProjectNode? node) => node is { Kind: ProjectNodeKind.Sheet } || (node is { Kind: ProjectNodeKind.Profile } && IsInProject(node));

    public void RequestRename(ProjectNode node)
    {
        if (CanRename(node))
        {
            RenameRequested?.Invoke(this, node);
        }
    }

    /// <summary>The name a row has, without what the tree adds to it.</summary>
    public string NameOf(ProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.IsSheet ? _editor.Session.Schematic.FindSheet(node.Sheet)?.Name ?? "" : node.Title;
    }

    public void Rename(ProjectNode node, string name)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(name);
        if (node.IsSheet)
        {
            _editor.RenameSheet(node.Sheet, name);
        }
        else if (node.IsProfile && IsInProject(node) && name.Trim().Length > 0)
        {
            _simulation.RenameProfile(node.Title, name.Trim());
        }

        if (node.IsProfile && _simulation.Error is { } why)
        {
            _editor.ShowError(why);
        }
    }

    private bool IsInProject(ProjectNode node) => _editor.Session.FindProfile(node.Title) is not null;

    private bool IsKept(string path) => _editor.Session.Project.ResultFiles.Contains(path);

    private ProfileResults? OpenedFile(ProjectNode node) => _results.Files.FirstOrDefault(f => Path.GetFullPath(f.Dataset.Path) == node.FilePath);

    private void Update()
    {
        UpdateSheets();
        UpdateSimulations();
        UpdateFiles();
    }

    private void UpdateSheets()
    {
        var document = _editor.Session.Schematic;
        var hierarchy = SheetHierarchy.Of(document);
        _schematics.Update(hierarchy.TopSheets, s => s.Id.ToString(), ProjectNodeKind.Sheet, (node, sheet) => Fill(node, sheet, BlockPath.Root, sheet.Name));

        void Fill(ProjectNode node, Sheet sheet, BlockPath path, string title)
        {
            node.Sheet = sheet.Id;
            node.Path = path;
            node.Title = title;
            node.IsCurrent = sheet.Id == _editor.Sheet?.Id && path.Equals(_editor.Path);
            var blocks = sheet.Components
                .Select(c => (Component: c, Sheet: c.Definition.SheetId is { } id ? document.FindSheet(id) : null))
                .Where(b => b.Sheet is not null && !path.Blocks.Contains(b.Component.Id))
                .OrderBy(b => b.Component.Designator, StringComparer.OrdinalIgnoreCase);
            node.Update(blocks, b => b.Component.Id.ToString(), ProjectNodeKind.Sheet, (child, b) =>
                Fill(child, b.Sheet!, path.Enter(b.Component.Id), $"{b.Component.Designator}: {b.Sheet!.Name}"));
        }
    }

    private void UpdateSimulations()
    {
        var profiles = _editor.Session.Project.Profiles.Select(p => p.Name).ToList();
        var active = _editor.Session.ActiveProfile?.Name;
        var runs = _history.Runs.ToLookup(r => r.Profile, StringComparer.OrdinalIgnoreCase);

        // Runs of a profile that was renamed or deleted are still there to look at and to delete.
        var gone = runs.Select(g => g.Key).Where(p => !profiles.Contains(p, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase);
        var shown = _results.ShownRunFolder;
        _simulations.Update(profiles.Concat(gone), p => p.ToUpperInvariant(), ProjectNodeKind.Profile, (node, profile) =>
        {
            var exists = profiles.Contains(profile);
            node.Title = profile;
            node.IsCurrent = string.Equals(profile, active, StringComparison.OrdinalIgnoreCase);
            node.Detail = exists ? "" : "no longer in the project";
            node.Tip = exists ? node.IsCurrent ? "Run (F5) runs this simulation" : null : "The simulation was renamed or deleted; its runs are kept until you delete them.";
            node.Update(runs[profile], r => r.Record.Folder, ProjectNodeKind.Run, (child, run) =>
            {
                child.Run = run;
                child.Title = ComparisonChoice.When(run.Record);
                var outcome = run.Record.Info.Status switch
                {
                    RunStatus.Succeeded => $"{run.Record.Info.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s · {run.Size}",
                    RunStatus.Cancelled => $"cancelled · {run.Size}",
                    _ => $"failed · {run.Size}",
                };
                child.Detail = run.SimulatorName.Length > 0 ? $"{run.SimulatorName} · {outcome}" : outcome;
                child.HasProblem = run.Failed;
                child.Tip = $"{run.Outcome} on {run.Simulator}, {run.SizeInBytes}\n{run.Changes}";
                child.IsCurrent = SameFolder(run.Record.Folder, shown);
            });
        });
        Total = _history.Runs.Count == 0 ? "" : _history.Total;
        // The rows stay while their runs are listed again; those of deleted runs are gone.
        _picked = [.. _picked.Where(n => Contains(_simulations, n))];
        NotifyPicked();
        if (Selected is { IsRun: true } picked)
        {
            _history.Selected = Contains(_simulations, picked) ? picked.Run : null;
        }
    }

    private void UpdateFiles()
    {
        var kept = _editor.Session.Project.ResultFiles;
        var opened = _results.Files.Select(f => Path.GetFullPath(f.Dataset.Path)).Where(f => !kept.Contains(f));
        _files.Update(kept.Concat(opened), f => f, ProjectNodeKind.File, (node, file) =>
        {
            node.FilePath = file;
            node.Title = Path.GetFileName(file);
            node.HasProblem = !File.Exists(file);
            node.Detail = node.HasProblem ? "not found" : kept.Contains(file) ? "" : "opened";
            node.Tip = kept.Contains(file) ? file : $"{file}\nListed until the project is closed. Right-click to keep it in the project.";
            node.IsCurrent = _results.Current is { Source: ResultsSource.File } current && Path.GetFullPath(current.Dataset.Path) == file;
        });
        if (_files.Children.Count > 0 != Groups.Contains(_files))
        {
            if (_files.Children.Count > 0)
            {
                Groups.Add(_files);
            }
            else
            {
                Groups.Remove(_files);
            }
        }
    }

    private static bool SameFolder(string a, string? b) =>
        b is not null && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool Contains(ProjectNode parent, ProjectNode node) => parent.Children.Any(c => ReferenceEquals(c, node) || Contains(c, node));
}
