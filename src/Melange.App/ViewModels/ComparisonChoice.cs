using System.Globalization;
using Melange.Application;

namespace Melange.App.ViewModels;

/// <summary>What the shown results can be compared with: nothing, always the run before, or one run.</summary>
/// <param name="Label">What the list says.</param>
/// <param name="Run">The run, for one that was picked.</param>
/// <param name="IsRunBefore">The run before the shown one, also after the next run.</param>
public sealed record ComparisonChoice(string Label, RunRecord? Run = null, bool IsRunBefore = false)
{
    public static ComparisonChoice None { get; } = new("Compare with nothing");

    public static ComparisonChoice RunBefore { get; } = new("The run before", IsRunBefore: true);

    /// <summary>Which run this is, whatever its size on disk is by now.</summary>
    public string? Folder => Run?.Folder;

    public bool IsNone => Run is null && !IsRunBefore;

    public static ComparisonChoice Of(RunRecord run, string? shownProfile) =>
        new(string.Equals(run.Profile, shownProfile, StringComparison.OrdinalIgnoreCase) ? When(run) : $"{run.Profile}, {When(run)}", run);

    /// <summary>When a run started: the time, with the date for one of another day.</summary>
    public static string When(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return When(run.Info.Started);
    }

    /// <summary>A time in words: the time of day, with the date for another day.</summary>
    public static string When(DateTimeOffset time)
    {
        var started = time.ToLocalTime();
        return started.ToString(started.Date == DateTimeOffset.Now.Date ? "T" : "g", CultureInfo.CurrentCulture);
    }
}
