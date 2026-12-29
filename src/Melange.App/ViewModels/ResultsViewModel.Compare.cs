using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Application;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>Comparing the shown results with other runs kept in the project (M10).</summary>
public sealed partial class ResultsViewModel
{
    private IReadOnlyList<RunRecord> _runs = [];
    private List<ProfileResults> _comparedResults = [];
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

    /// <summary>The runs drawn over the shown results.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ComparedRun), nameof(Measurements), nameof(IsComparing), nameof(IsComparingOne), nameof(IsComparingSeveral), nameof(ShownRunLabel), nameof(ComparedRunLabel), nameof(ComparedRunLabels))]
    public partial IReadOnlyList<RunRecord> ComparedRuns { get; private set; } = [];

    /// <summary>The run drawn over the shown results when it is just one; null for none or several.</summary>
    public RunRecord? ComparedRun => ComparedRuns is [var run] ? run : null;

    public bool IsComparing => ComparedRuns.Count > 0;

    public bool IsComparingOne => ComparedRuns.Count == 1;

    public bool IsComparingSeveral => ComparedRuns.Count > 1;

    /// <summary>What to call each of the compared runs, for the measurement table.</summary>
    public IReadOnlyList<string> ComparedRunLabels => [.. ComparedRuns.Select(LabelOf)];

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

    /// <summary>
    /// Shows runs in one plot. When one of them is shown already the others are drawn over it, else the newest is opened first.
    /// </summary>
    /// <returns>Why they cannot be compared; null when it can be tried.</returns>
    public async Task<string?> CompareTogetherAsync(IReadOnlyList<RunRecord> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var usable = runs.Where(HasResultFiles).OrderByDescending(r => r.Info.Started).ToList();
        if (usable.Count < 2)
        {
            return "Fewer than two of the selected runs have results.";
        }

        var shown = Current is { } results ? usable.FirstOrDefault(r => IsOf(r, results.Dataset)) : null;
        if (shown is null)
        {
            shown = usable[0];
            if (await OpenRunAsync(shown).ConfigureAwait(true) is { } why)
            {
                return why;
            }

            if (Current is not { } opened || !IsOf(shown, opened.Dataset))
            {
                return null; // Something else was opened meanwhile.
            }
        }

        usable.Remove(shown);
        if (usable is [var other])
        {
            return CompareWith(other);
        }

        var choice = ComparisonChoice.Of(usable, ShownProfile);
        Comparisons.Add(choice);
        Comparison = choice;
        foreach (var old in Comparisons.Where(c => c.Several.Count > 0 && !ReferenceEquals(c, choice)).ToList())
        {
            Comparisons.Remove(old);
        }

        return null;
    }

    /// <summary>Closes the files of a run that is about to be deleted.</summary>
    public void Release(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        ReleaseOpened(run);
        if (ComparedRuns.Any(r => r.Folder == run.Folder))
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

            if (picked.Several.Count > 0)
            {
                // Those that are still there and not shown now.
                var left = picked.Several.Select(p => others.FirstOrDefault(r => r.Folder == p.Folder)).OfType<RunRecord>().ToList();
                picked = left.Count == 0 ? ComparisonChoice.None : ComparisonChoice.Of(left, ShownProfile);
                if (left.Count > 0 && (left.Count > 1 || Comparisons.All(c => c.Folder != picked.Folder)))
                {
                    Comparisons.Add(picked);
                }
            }

            Comparison = Comparisons.FirstOrDefault(c => ReferenceEquals(c, picked)) ?? Comparisons.FirstOrDefault(c => c.Several.Count == 0 && c.IsRunBefore == picked.IsRunBefore && c.Folder == picked.Folder) ?? ComparisonChoice.None;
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
        var before = Comparison switch
        {
            { IsRunBefore: true } => shown is null
                ? results?.State == ResultsState.Running ? _runs.FirstOrDefault(r => HasResultFiles(r) && string.Equals(r.Profile, results.Profile, StringComparison.OrdinalIgnoreCase)) : null
                : RunHistory.Previous([.. _runs.Where(HasResultFiles)], shown),
            _ => null,
        };
        IReadOnlyList<RunRecord> targets = before is null ? Comparison?.Runs ?? [] : [before];
        if (results is null || targets.Count == 0 || OpenResults is not { } open)
        {
            CloseComparison();
            return;
        }

        var problems = new List<string>();
        if (!ComparedRuns.Select(r => r.Folder).SequenceEqual(targets.Select(r => r.Folder)))
        {
            CloseComparison();
            var opened = new List<(RunRecord Run, ProfileResults Results)>();
            foreach (var target in targets)
            {
                try
                {
                    opened.Add((target, new ProfileResults(target.Profile, await open(target.Info.Raw[0]).ConfigureAwait(true), target.Info.Started)));
                }
                catch (Exception e) when (e is IOException or RawFormatException or UnauthorizedAccessException)
                {
                    problems.Add($"The run of {LabelOf(target)} could not be opened: {e.Message}");
                }

                if (request != _comparing)
                {
                    opened.ForEach(o => o.Results.Dispose());
                    return;
                }
            }

            _comparedResults = [.. opened.Select(o => o.Results)];
            ComparedRuns = [.. opened.Select(o => o.Run)];
        }

        var matched = new HashSet<ProfileResults>();
        foreach (var plot in results.Plots)
        {
            var others = new List<ComparedPlot>();
            foreach (var (run, other) in ComparedRuns.Zip(_comparedResults))
            {
                if (other.Plots.FirstOrDefault(p => p.Plot.Kind == plot.Plot.Kind && p.HasScale == plot.HasScale) is { } same)
                {
                    matched.Add(other);
                    if (plot.HasScale)
                    {
                        others.Add(new ComparedPlot(same, LabelOf(run)));
                    }
                }
            }

            plot.CompareWith(others);
        }

        var lines = new List<string>();
        foreach (var (run, other) in ComparedRuns.Zip(_comparedResults))
        {
            if (!matched.Contains(other))
            {
                problems.Add($"The run of {LabelOf(run)} is another kind of analysis, so its traces cannot be drawn here.");
            }
            else if (shown is not null && ChangesBetween(run, shown) is { } changes)
            {
                lines.Add($"Since {LabelOf(run)}: {changes}");
            }
        }

        // The plot needs the room more than a long list does.
        const int most = 3;
        var text = problems.Concat(lines.Count > most ? [.. lines.Take(most), $"and {lines.Count - most} more"] : lines).ToList();
        ComparisonText = text.Count > 0 ? string.Join("\n", text) : null;
        OnPropertyChanged(nameof(Measurements));
    }

    private void CloseComparison()
    {
        foreach (var plot in Plots)
        {
            plot.CompareWith([]);
        }

        var closed = _comparedResults;
        _comparedResults = [];
        ComparedRuns = [];
        ComparisonText = null;
        closed.ForEach(r => r.Dispose());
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
