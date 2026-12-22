using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application;
using Melange.Core.Diagnostics;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>One line of the Log pane.</summary>
/// <param name="Text">What the simulator or Melange said.</param>
/// <param name="Level">How much it matters; warnings and errors are coloured.</param>
public sealed record LogEntry(string Text, LogLevel Level)
{
    public bool IsWarning => Level == LogLevel.Warning;

    public bool IsError => Level == LogLevel.Error;
}

/// <summary>A run in the history list: what ran, when, how it ended, its size, and what changed since the run before.</summary>
public sealed partial class RunItemViewModel(RunRecord record, string changes, RunComparison? comparison) : ObservableObject
{
    public RunRecord Record { get; } = record;

    public string Profile => Record.Profile;

    /// <summary>The simulator and its version, such as "ltspice 24.1.9".</summary>
    public string Simulator => Record.Info.SimulatorVersion is { } version ? $"{Record.Info.SimulatorId} {version}" : Record.Info.SimulatorId;

    public string Started => Record.Info.Started.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string Outcome => Record.Info.Status switch
    {
        RunStatus.Succeeded => $"Finished in {Record.Info.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s",
        RunStatus.Cancelled => "Cancelled",
        RunStatus.TimedOut => "Timed out",
        _ => Record.Info.Message is { } message ? $"Failed: {message}" : "Failed",
    };

    public bool Failed => Record.Info.Status is not (RunStatus.Succeeded or RunStatus.Cancelled);

    /// <summary>Size on disk, such as "1.2 MB".</summary>
    public string Size => LogPaneViewModel.FormatSize(Record.SizeInBytes);

    /// <summary>The exact size, such as "1,234,567 bytes".</summary>
    public string SizeInBytes => LogPaneViewModel.FormatBytes(Record.SizeInBytes);

    /// <summary>What changed since the previous run of the same profile, in one line.</summary>
    public string Changes { get; } = changes;

    /// <summary>The comparison with the previous run of the profile; null for its first run or when a netlist is missing.</summary>
    public RunComparison? Comparison { get; } = comparison;

    public bool HasResults => Record.Info.Raw.Count > 0 && Record.Info.Raw.All(File.Exists);

    public bool HasNetlist => Record.Info.Netlist is { } netlist && File.Exists(netlist);
}

/// <summary>
/// The Log pane (M4): what the simulator says during a run, coloured by level, and every run kept in the project with
/// its outcome, size on disk and what changed since the run before it. A past run's log, netlist diff, netlist and
/// results are one click away; deleting a run is the only way runs go.
/// </summary>
public sealed partial class LogPaneViewModel : ObservableObject
{
    public const int MaxLines = 10_000;

    private readonly SchematicEditorViewModel _editor;
    private int _refreshes;

    public LogPaneViewModel(SchematicEditorViewModel editor, RunViewModel run)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        ArgumentNullException.ThrowIfNull(run);
        run.RunStarted += (_, title) =>
        {
            // A new run: its output replaces whatever was shown.
            Interlocked.Increment(ref _liveRun);
            SelectedRun = null;
            ShowingDiff = false;
            Lines.Clear();
            Title = title;
            _live = true;
        };
        run.Runs.EventRaised += (_, e) =>
        {
            // Raised on the simulator's thread; the run it belongs to is noted now, the line added on the UI thread.
            var id = Volatile.Read(ref _liveRun);
            Dispatcher.UIThread.Post(() =>
            {
                if (_live && id == _liveRun)
                {
                    OnEvent(e);
                }
            });
        };
        run.RunFinished += (_, _) => _ = RefreshAsync();
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SchematicEditorViewModel.Session) && !ReferenceEquals(_folder, editor.Session.Folder))
            {
                _ = RefreshAsync();
            }
        };
        _ = RefreshAsync();
    }

    private bool _live;
    private int _liveRun;
    private string? _folder;

    /// <summary>The lines shown: the run going on, the last run, or the picked past run's log file.</summary>
    public ObservableCollection<LogEntry> Lines { get; } = [];

    /// <summary>The runs kept in the project, newest first.</summary>
    public ObservableCollection<RunItemViewModel> Runs { get; } = [];

    /// <summary>What the lines belong to, such as "Transient on LTspice".</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = "No run yet";

    /// <summary>How many runs there are and what they take on disk together.</summary>
    [ObservableProperty]
    public partial string Total { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(OpenNetlistCommand), nameof(OpenResultsCommand), nameof(CompareRunOfListCommand), nameof(RevealFolderCommand), nameof(DeleteRunCommand))]
    public partial RunItemViewModel? SelectedRun { get; set; }

    public bool HasSelection => SelectedRun is not null;

    /// <summary>Whether the netlist diff with the run before is shown instead of the log.</summary>
    [ObservableProperty]
    public partial bool ShowingDiff { get; set; }

    /// <summary>The picked run's netlist diff with the previous run of its profile.</summary>
    public ObservableCollection<DiffLine> Diff { get; } = [];

    /// <summary>Opens a file with the program the system picks for it (the netlist); set by the window.</summary>
    public Func<string, Task>? OpenFile { get; set; }

    /// <summary>Shows a folder in the system's file manager; set by the window.</summary>
    public Func<string, Task>? RevealFolder { get; set; }

    /// <summary>Opens result files in the Results view; set by the window.</summary>
    public Func<string, Task>? OpenResults { get; set; }

    /// <summary>Draws a run over the results shown beside the schematic; set by the window.</summary>
    public Action<RunRecord>? CompareRun { get; set; }

    /// <summary>Raised when the runs were listed again.</summary>
    public event EventHandler? RunsListed;

    /// <summary>Raised before a run is deleted, so that whoever reads its files closes them.</summary>
    public event EventHandler<RunRecord>? Deleting;

    /// <summary>Asks before a run is deleted; true to delete. Without it, runs are deleted without asking.</summary>
    public Func<RunItemViewModel, Task<bool>>? ConfirmDelete { get; set; }

    /// <summary>Reports a run that could not be deleted or opened; set by the window.</summary>
    public Action<string, string>? ReportError { get; set; }

    public static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? FormatBytes(bytes) : $"{size.ToString(size < 10 ? "0.0" : "0", CultureInfo.CurrentCulture)} {units[unit]}";
    }

    public static string FormatBytes(long bytes) => bytes == 1 ? "1 byte" : $"{bytes.ToString("N0", CultureInfo.CurrentCulture)} bytes";

    /// <summary>The changes since the previous run in one line, such as "R1 changed, C2 added; 1 setting changed".</summary>
    public static string Describe(RunComparison? comparison, bool first)
    {
        if (first)
        {
            return "First run of this profile";
        }

        if (comparison is null)
        {
            return "Cannot compare: a netlist is missing";
        }

        if (comparison.IsUnchanged)
        {
            return "No changes since the run before";
        }

        var parts = new List<string>();
        foreach (var group in comparison.Elements.GroupBy(e => e.Change))
        {
            var names = group.Select(e => e.Name).ToList();
            var shown = names.Count > 4 ? $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more" : string.Join(", ", names);
            parts.Add($"{shown} {group.Key.ToString().ToLowerInvariant()}");
        }

        var text = string.Join(", ", parts);
        var settings = comparison.Settings.Select(l => Card(l.Text)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (settings > 0)
        {
            text += $"{(text.Length > 0 ? "; " : "")}{settings} setting{(settings == 1 ? "" : "s")} changed";
        }

        return text;
    }

    // A changed setting shows as a removed and an added line of the same card (.tran, .step param R, .meas TRAN m1).
    private static string Card(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var take = line.StartsWith(".step", StringComparison.OrdinalIgnoreCase) || line.StartsWith(".meas", StringComparison.OrdinalIgnoreCase) ? 3 : 1;
        return string.Join(' ', words.Take(take));
    }

    /// <summary>Reads the project's runs again (after a run, a delete, or opening another project).</summary>
    public async Task RefreshAsync()
    {
        var refresh = ++_refreshes;
        var folder = _editor.Session.Folder;
        _folder = folder;
        var (items, total) = folder is null
            ? ([], 0)
            : await Task.Run(() => Read(folder)).ConfigureAwait(true);
        if (refresh != _refreshes)
        {
            return;
        }

        var selected = SelectedRun?.Record.Folder;
        Runs.Clear();
        foreach (var item in items)
        {
            Runs.Add(item);
        }

        Total = items.Count == 0 ? "No runs kept" : $"{items.Count} run{(items.Count == 1 ? "" : "s")} · {FormatSize(total)}";
        SelectedRun = Runs.FirstOrDefault(r => r.Record.Folder == selected);
        RunsListed?.Invoke(this, EventArgs.Empty);
    }

    private static (List<RunItemViewModel> Items, long Total) Read(string folder)
    {
        var history = RunHistory.List(folder);
        var items = new List<RunItemViewModel>(history.Count);
        foreach (var record in history)
        {
            var previous = RunHistory.Previous(history, record);
            var comparison = previous is null ? null : RunHistory.Compare(previous, record);
            items.Add(new RunItemViewModel(record, Describe(comparison, previous is null), comparison));
        }

        return (items, RunHistory.TotalSizeInBytes(folder));
    }

    partial void OnSelectedRunChanged(RunItemViewModel? value)
    {
        Diff.Clear();
        if (value is null)
        {
            return;
        }

        foreach (var line in value.Comparison?.Diff ?? [])
        {
            Diff.Add(line);
        }

        _live = false;
        Title = $"{value.Profile}, {value.Started}";
        Lines.Clear();
        foreach (var line in ReadLog(value.Record))
        {
            Lines.Add(line);
        }
    }

    /// <summary>A past run's log file, coloured by what its lines say; its message when there is no log.</summary>
    private static List<LogEntry> ReadLog(RunRecord record)
    {
        var lines = new List<LogEntry>();
        try
        {
            if (record.Info.Log is { } log && File.Exists(log))
            {
                lines.AddRange(File.ReadLines(log).Take(MaxLines).Select(l => new LogEntry(l, LevelOf(l))));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lines.Add(new LogEntry($"The log could not be read: {e.Message}", LogLevel.Error));
        }

        if (lines.Count == 0)
        {
            lines.Add(new LogEntry("The simulator left no log for this run.", LogLevel.Info));
        }

        if (record.Info.Message is { } message && record.Info.Status != RunStatus.Succeeded)
        {
            lines.Add(new LogEntry(message, LogLevel.Error));
        }

        return lines;
    }

    private static LogLevel LevelOf(string line) =>
        line.Contains("error", StringComparison.OrdinalIgnoreCase) ? LogLevel.Error
        : line.Contains("warning", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warning
        : LogLevel.Info;

    private void OnEvent(SimulationEvent item)
    {
        switch (item)
        {
            case SimulationEvent.Started started:
                Add($"Started (process {started.ProcessId})", LogLevel.Info);
                break;
            case SimulationEvent.LogLine line:
                Add(line.Text, line.Level);
                break;
            case SimulationEvent.DiagnosticRaised raised:
                var d = raised.Diagnostic;
                Add(d.Location is { } at ? $"{d.Message} (netlist line {at.Line})" : d.Message, d.Severity switch
                {
                    DiagnosticSeverity.Error => LogLevel.Error,
                    DiagnosticSeverity.Warning => LogLevel.Warning,
                    _ => LogLevel.Info,
                });
                break;
            case SimulationEvent.Completed completed:
                var outcome = completed.Outcome;
                Add(
                    outcome.Status switch
                    {
                        RunStatus.Succeeded => $"Finished in {outcome.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s",
                        RunStatus.Cancelled => "Cancelled",
                        _ => $"{outcome.Status}{(outcome.Message is { } m ? $": {m}" : "")}",
                    },
                    outcome.Status is RunStatus.Succeeded or RunStatus.Cancelled ? LogLevel.Info : LogLevel.Error);
                break;
        }
    }

    private void Add(string text, LogLevel level)
    {
        if (Lines.Count >= MaxLines)
        {
            Lines.RemoveAt(0);
        }

        Lines.Add(new LogEntry(text, level));
    }

    private bool CanUseSelection() => SelectedRun is not null;

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task OpenNetlistAsync()
    {
        if (SelectedRun?.Record.Info.Netlist is { } netlist && OpenFile is { } open)
        {
            await open(netlist).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task OpenResultsAsync()
    {
        if (SelectedRun?.Record.Info.Raw is [var raw, ..] && OpenResults is { } open)
        {
            await open(raw).ConfigureAwait(true);
        }
    }

    private bool CanCompareSelection() => SelectedRun is { HasResults: true };

    [RelayCommand(CanExecute = nameof(CanCompareSelection))]
    private void CompareRunOfList() => CompareRun?.Invoke(SelectedRun!.Record);

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task RevealFolderAsync()
    {
        if (SelectedRun is { } run && RevealFolder is { } reveal)
        {
            await reveal(run.Record.Folder).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task DeleteRunAsync()
    {
        if (SelectedRun is not { } run || _editor.Session.Folder is not { } folder)
        {
            return;
        }

        if (ConfirmDelete is { } confirm && !await confirm(run).ConfigureAwait(true))
        {
            return;
        }

        Deleting?.Invoke(this, run.Record);
        try
        {
            RunHistory.Delete(folder, run.Record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ReportError?.Invoke("Run not deleted", e.Message);
        }

        SelectedRun = null;
        Lines.Clear();
        Title = "No run picked";
        await RefreshAsync().ConfigureAwait(true);
    }
}
