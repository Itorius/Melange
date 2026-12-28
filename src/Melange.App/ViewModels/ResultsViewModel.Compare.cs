using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Application;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>Comparing the shown results with another run kept in the project (M10).</summary>
public sealed partial class ResultsViewModel
{
    private IReadOnlyList<RunRecord> _runs = [];
    private ProfileResults? _comparedResults;
    private bool _listing;
    private int _comparing;

    /// <summary>Opens a result file; set by the window.</summary>
    public Func<string, Task<Dataset>>? OpenResults { get; set; }

    /// <summary>What the shown results can be compared with.</summary>
    public ObservableCollection<ComparisonChoice> Comparisons { get; } = [ComparisonChoice.None];

    /// <summary>Whether there is another run to compare with.</summary>
    public bool CanCompare => HasResults && Comparisons.Count > 1;

    [ObservableProperty]
    public partial ComparisonChoice? Comparison { get; set; } = ComparisonChoice.None;

    /// <summary>The run drawn over the shown results; null for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Measurements), nameof(IsComparing), nameof(ShownRunLabel), nameof(ComparedRunLabel))]
    public partial RunRecord? ComparedRun { get; private set; }

    public bool IsComparing => ComparedRun is not null;

    /// <summary>What changed in the circuit from the compared run to the shown one, or why it cannot be compared.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComparisonText))]
    public partial string? ComparisonText { get; private set; }

    public bool HasComparisonText => ComparisonText is not null;

    public string ShownRunLabel => ShownRun is { } run ? ComparisonChoice.When(run) : "This run";

    public string ComparedRunLabel => ComparedRun is { } run ? LabelOf(run) : "";

    /// <summary>Completes when the comparison asked for last is shown (for tests).</summary>
    public Task ComparisonLoaded { get; private set; } = Task.CompletedTask;

    private string? ShownProfile => Current?.Profile ?? Profile;

    private RunRecord? ShownRun => Current is { } results ? _runs.FirstOrDefault(r => IsOf(r, results.Dataset)) : null;

    /// <summary>The project's runs, newest first, whenever they were listed again.</summary>
    public void SetRuns(IReadOnlyList<RunRecord> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        _runs = runs;
        ListComparisons();
    }

    /// <summary>Compares with a run of any profile that ran the same kind of analysis.</summary>
    /// <returns>Why it cannot be compared with the shown results; null when it can be tried.</returns>
    public string? CompareWith(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (Current is not { } results)
        {
            return "Run a profile first (F5), then pick a run to compare it with.";
        }

        if (IsOf(run, results.Dataset))
        {
            return "That is the run the results show. Pick another one to compare it with.";
        }

        Comparison = Comparisons.FirstOrDefault(c => c.Folder == run.Folder) ?? Add(ComparisonChoice.Of(run, ShownProfile));
        return null;

        ComparisonChoice Add(ComparisonChoice choice)
        {
            Comparisons.Add(choice);
            return choice;
        }
    }

    /// <summary>Closes the files of a run that is about to be deleted.</summary>
    public void Release(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        ReleaseOpened(run);
        if (ComparedRun?.Folder == run.Folder)
        {
            CloseComparison();
        }
    }

    partial void OnComparisonChanged(ComparisonChoice? value)
    {
        if (!_listing)
        {
            ComparisonLoaded = UpdateComparisonAsync();
        }
    }

    private void ListComparisons()
    {
        var picked = Comparison ?? ComparisonChoice.None;
        _listing = true;
        try
        {
            Comparisons.Clear();
            Comparisons.Add(ComparisonChoice.None);
            var others = Current is { } results ? _runs.Where(r => HasResultFiles(r) && !IsOf(r, results.Dataset)).ToList() : [];
            var same = others.Where(r => string.Equals(r.Profile, ShownProfile, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count > 0 || picked.IsRunBefore)
            {
                Comparisons.Add(ComparisonChoice.RunBefore);
            }

            foreach (var run in same.Concat(others.Where(r => r.Folder == picked.Folder)).Distinct())
            {
                Comparisons.Add(ComparisonChoice.Of(run, ShownProfile));
            }

            Comparison = Comparisons.FirstOrDefault(c => c.IsRunBefore == picked.IsRunBefore && c.Folder == picked.Folder) ?? ComparisonChoice.None;
        }
        finally
        {
            _listing = false;
        }

        OnPropertyChanged(nameof(CanCompare));
        OnPropertyChanged(nameof(ShownRunLabel));
        ComparisonLoaded = UpdateComparisonAsync();
    }

    private async Task UpdateComparisonAsync()
    {
        var request = ++_comparing;
        var results = Current;
        var shown = ShownRun;
        var target = Comparison switch
        {
            null or { IsNone: true } => null,
            { IsRunBefore: true } => shown is null
                ? results?.State == ResultsState.Running ? _runs.FirstOrDefault(r => HasResultFiles(r) && string.Equals(r.Profile, results.Profile, StringComparison.OrdinalIgnoreCase)) : null
                : RunHistory.Previous([.. _runs.Where(HasResultFiles)], shown),
            var one => one.Run,
        };
        if (results is null || target is null || OpenResults is not { } open)
        {
            CloseComparison();
            return;
        }

        if (_comparedResults is null || ComparedRun?.Folder != target.Folder)
        {
            CloseComparison();
            Dataset dataset;
            try
            {
                dataset = await open(target.Info.Raw[0]).ConfigureAwait(true);
            }
            catch (Exception e) when (e is IOException or RawFormatException or UnauthorizedAccessException)
            {
                if (request == _comparing)
                {
                    ComparisonText = $"The run of {LabelOf(target)} could not be opened: {e.Message}";
                }

                return;
            }

            if (request != _comparing)
            {
                dataset.Dispose();
                return;
            }

            _comparedResults = new ProfileResults(target.Profile, dataset, target.Info.Started);
            ComparedRun = target;
        }

        var matched = false;
        foreach (var plot in results.Plots)
        {
            var other = _comparedResults.Plots.FirstOrDefault(p => p.Plot.Kind == plot.Plot.Kind && p.HasScale == plot.HasScale);
            matched |= other is not null;
            plot.CompareWith(plot.HasScale ? other : null, LabelOf(target));
        }

        ComparisonText = !matched ? $"The run of {LabelOf(target)} is another kind of analysis, so its traces cannot be drawn here."
            : shown is not null && ChangesBetween(target, shown) is { } changes ? $"Since {LabelOf(target)}: {changes}"
            : null;
        OnPropertyChanged(nameof(Measurements));
    }

    private void CloseComparison()
    {
        foreach (var plot in Plots)
        {
            plot.CompareWith(null);
        }

        var closed = _comparedResults;
        _comparedResults = null;
        ComparedRun = null;
        ComparisonText = null;
        closed?.Dispose();
    }

    private string LabelOf(RunRecord run) => ComparisonChoice.Of(run, ShownProfile).Label;

    private static string? ChangesBetween(RunRecord a, RunRecord b)
    {
        var (older, newer) = a.Info.Started <= b.Info.Started ? (a, b) : (b, a);
        return RunHistory.Compare(older, newer) switch
        {
            null => null,
            { IsUnchanged: true } => "no changes",
            var comparison => RunHistoryViewModel.Describe(comparison, first: false),
        };
    }

    private static bool HasResultFiles(RunRecord run) => run.Info.Raw.Count > 0 && File.Exists(run.Info.Raw[0]);

    private static bool IsOf(RunRecord run, Dataset dataset) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(dataset.Path)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(run.Folder)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
