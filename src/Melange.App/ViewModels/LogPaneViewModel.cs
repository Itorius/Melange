using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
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

/// <summary>
/// The Log pane (M4): what the simulator says during a run, coloured by level, or the log of the run picked in the
/// Project pane and what changed in its netlist since the run before.
/// </summary>
public sealed partial class LogPaneViewModel : ObservableObject
{
    public const int MaxLines = 10_000;

    private readonly RunHistoryViewModel _history;

    public LogPaneViewModel(RunHistoryViewModel history, RunViewModel run)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        ArgumentNullException.ThrowIfNull(run);
        run.RunStarted += (_, title) =>
        {
            // A new run: its output replaces whatever was shown.
            Interlocked.Increment(ref _liveRun);
            _history.Selected = null;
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
        history.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RunHistoryViewModel.Selected))
            {
                ShowRun(history.Selected);
            }
        };
        history.Deleting += (_, run) =>
        {
            if (history.Selected?.Record.Folder == run.Folder)
            {
                Lines.Clear();
                Title = "No run picked";
            }
        };
    }

    private bool _live;
    private int _liveRun;

    /// <summary>The lines shown: the run going on, the last run, or the picked past run's log file.</summary>
    public ObservableCollection<LogEntry> Lines { get; } = [];

    /// <summary>What the lines belong to, such as "Transient on LTspice".</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = "No run yet";

    /// <summary>Whether the output of a past run is shown.</summary>
    public bool HasSelection => _history.Selected is not null;

    /// <summary>What changed since the run before the picked one, in one line; empty for the run going on.</summary>
    public string Changes => _history.Selected?.Changes ?? "";

    /// <summary>Whether the netlist diff with the run before is shown instead of the log.</summary>
    [ObservableProperty]
    public partial bool ShowingDiff { get; set; }

    /// <summary>The picked run's netlist diff with the previous run of its profile.</summary>
    public ObservableCollection<DiffLine> Diff { get; } = [];

    private void ShowRun(RunItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(Changes));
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
        Title = value.SimulatorName.Length > 0 ? $"{value.Profile} on {value.SimulatorName}, {value.Started}" : $"{value.Profile}, {value.Started}";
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
}
