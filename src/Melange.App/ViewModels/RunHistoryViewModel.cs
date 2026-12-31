using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Services;
using Melange.Application;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>A run in the history list: what ran, when, how it ended, its size, and what changed since the run before.</summary>
public sealed partial class RunItemViewModel(RunRecord record, string changes, RunComparison? comparison) : ObservableObject
{
    public RunRecord Record { get; } = record;

    public string Profile => Record.Profile;

    /// <summary>The simulator and its version, such as "LTspice 24.1.9".</summary>
    public string Simulator => Record.Info.SimulatorVersion is { } version ? $"{SimulatorName} {version}" : SimulatorName;

    /// <summary>The simulator, such as "LTspice"; empty when the run does not say.</summary>
    public string SimulatorName => KnownSimulators.NameOf(Record.Info.SimulatorId);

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
    public string Size => RunHistoryViewModel.FormatSize(Record.SizeInBytes);

    /// <summary>The exact size, such as "1,234,567 bytes".</summary>
    public string SizeInBytes => RunHistoryViewModel.FormatBytes(Record.SizeInBytes);

    /// <summary>What changed since the previous run of the same profile, in one line.</summary>
    public string Changes { get; } = changes;

    /// <summary>The comparison with the previous run of the profile; null for its first run or when a netlist is missing.</summary>
    public RunComparison? Comparison { get; } = comparison;

    public bool HasResults => Record.Info.Raw.Count > 0 && Record.Info.Raw.All(File.Exists);

    public bool HasNetlist => Record.Info.Netlist is { } netlist && File.Exists(netlist);
}

/// <summary>
/// The runs kept in the project, with their outcome, size on disk and what changed since the run before, and what can be
/// done with the picked one. Deleting a run is the only way runs go.
/// </summary>
public sealed partial class RunHistoryViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;
    private int _refreshes;
    private string? _folder;

    public RunHistoryViewModel(SchematicEditorViewModel editor, RunViewModel run)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        ArgumentNullException.ThrowIfNull(run);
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

    /// <summary>The runs kept in the project, newest first.</summary>
    public ObservableCollection<RunItemViewModel> Runs { get; } = [];

    /// <summary>How many runs there are and what they take on disk together.</summary>
    [ObservableProperty]
    public partial string Total { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenNetlistCommand), nameof(OpenResultsCommand), nameof(CompareCommand), nameof(RevealFolderCommand), nameof(DeleteCommand))]
    public partial RunItemViewModel? Selected { get; set; }

    /// <summary>Opens a file with the program the system picks for it (the netlist); set by the window.</summary>
    public Func<string, Task>? OpenFile { get; set; }

    /// <summary>Shows a folder in the system's file manager; set by the window.</summary>
    public Func<string, Task>? RevealFolder { get; set; }

    /// <summary>Shows a run's results; set by the window.</summary>
    public Func<RunRecord, Task>? OpenRun { get; set; }

    /// <summary>Draws a run over the results shown beside the schematic; set by the window.</summary>
    public Action<RunRecord>? CompareWith { get; set; }

    /// <summary>Draws several runs in one plot; set by the window.</summary>
    public Func<IReadOnlyList<RunRecord>, Task>? CompareTogether { get; set; }

    /// <summary>Raised when the runs were listed again.</summary>
    public event EventHandler? RunsListed;

    /// <summary>Raised before a run is deleted, so that whoever reads its files closes them.</summary>
    public event EventHandler<RunRecord>? Deleting;

    /// <summary>Asks before runs are deleted; true to delete. Without it, runs are deleted without asking.</summary>
    public Func<IReadOnlyList<RunItemViewModel>, Task<bool>>? ConfirmDelete { get; set; }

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

        var selected = Selected?.Record.Folder;
        Runs.Clear();
        foreach (var item in items)
        {
            Runs.Add(item);
        }

        Total = items.Count == 0 ? "No runs kept" : $"{items.Count} run{(items.Count == 1 ? "" : "s")} · {FormatSize(total)}";
        Selected = Runs.FirstOrDefault(r => r.Record.Folder == selected);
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

    private bool CanUseSelection() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task OpenNetlistAsync()
    {
        if (Selected?.Record.Info.Netlist is { } netlist && OpenFile is { } open)
        {
            await open(netlist).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenSelection))]
    private async Task OpenResultsAsync()
    {
        if (Selected is { } run && OpenRun is { } open)
        {
            await open(run.Record).ConfigureAwait(true);
        }
    }

    private bool CanOpenSelection() => Selected is { HasResults: true };

    [RelayCommand(CanExecute = nameof(CanOpenSelection))]
    private void Compare() => CompareWith?.Invoke(Selected!.Record);

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task RevealFolderAsync()
    {
        if (Selected is { } run && RevealFolder is { } reveal)
        {
            await reveal(run.Record.Folder).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task DeleteAsync()
    {
        if (Selected is { } run)
        {
            await DeleteRunsAsync([run]).ConfigureAwait(true);
        }
    }

    /// <summary>Deletes runs after asking once. One that cannot be deleted does not keep the others.</summary>
    public async Task DeleteRunsAsync(IReadOnlyList<RunItemViewModel> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        if (runs.Count == 0 || _editor.Session.Folder is not { } folder)
        {
            return;
        }

        if (ConfirmDelete is { } confirm && !await confirm(runs).ConfigureAwait(true))
        {
            return;
        }

        var failures = new List<string>();
        foreach (var run in runs)
        {
            Deleting?.Invoke(this, run.Record);
            try
            {
                RunHistory.Delete(folder, run.Record);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add(e.Message);
            }
        }

        if (failures.Count > 0)
        {
            ReportError?.Invoke(failures.Count == 1 ? "Run not deleted" : $"{failures.Count} runs not deleted", string.Join("\n", failures.Distinct()));
        }

        Selected = null;
        await RefreshAsync().ConfigureAwait(true);
    }
}
