using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Controls.Plotting;
using Melange.Results;
using Melange.Results.Expressions;

namespace Melange.App.ViewModels;

/// <summary>A plot of a run that is still going on: it gets more points until the run ends.</summary>
public sealed partial class PlotViewModel
{
    /// <summary>Whether more points are to come.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowSpectrum))]
    public partial bool IsLive { get; private set; }

    /// <summary>The x range of the complete run while it goes on, so that the axis stands still; null when complete or not known.</summary>
    [ObservableProperty]
    public partial AxisRange? ExpectedXRange { get; private set; }

    /// <summary>Whether <see cref="Grow"/> can be called: nothing is being read.</summary>
    public bool CanGrow => _loading == 0;

    /// <summary>Marks this as the plot of a run going on.</summary>
    /// <param name="range">Where its x axis starts and stops when complete, when known.</param>
    public void Follow((double From, double To)? range)
    {
        IsLive = true;
        ExpectedXRange = range is var (from, to) ? new AxisRange(Math.Min(from, to), Math.Max(from, to)) : null;
    }

    /// <summary>
    /// Goes on with the same analysis when it has more points; the newest ones may also have changed. What is plotted, typed and picked stays as it is.
    /// </summary>
    /// <param name="longer">The same vectors, starting with the same values up to <see cref="Plot.SettledCount"/>.</param>
    public void Grow(Plot longer)
    {
        ArgumentNullException.ThrowIfNull(longer);
        if (!CanGrow)
        {
            throw new InvalidOperationException("The traces are still being read.");
        }

        if (!longer.Vectors.Select(v => v.Name).SequenceEqual(_all.Select(v => v.Name)))
        {
            throw new ArgumentException("These are other vectors.", nameof(longer));
        }

        var (steps, tolerance) = (Steps.Count, IsToleranceRun);
        var grown = new Dictionary<ResultVector, ResultVector>(ReferenceEqualityComparer.Instance);
        var same = Plot.SettledCount;
        Plot = longer;
        foreach (var (item, vector) in _all.Zip(longer.Vectors))
        {
            Replace(item, vector);
        }

        foreach (var item in _expressions)
        {
            // Parsed again: an expression reads the vectors it was made with.
            Replace(item, !item.HasProblem && TraceExpression.TryParse(item.Name, longer, out var expression, out _, FindForUser) ? expression!.Vector : Missing(item.Name));
        }

        _pyramids.Grow(grown, same);
        UpdateSteps();
        if (Steps.Count != steps)
        {
            OnPropertyChanged(nameof(Steps));
            OnPropertyChanged(nameof(IsStepped));
            OnPropertyChanged(nameof(PickedRun));
            OnPropertyChanged(nameof(SpreadText));
        }

        if (IsToleranceRun != tolerance)
        {
            OnPropertyChanged(nameof(IsToleranceRun));
            OnPropertyChanged(nameof(StepsTitle));
        }

        OnPropertyChanged(nameof(CanUseLogX));
        if (Legend.Count > 0)
        {
            Loaded = RefreshAsync(growing: true);
        }

        void Replace(VectorItemViewModel item, ResultVector vector)
        {
            grown[item.Vector] = vector;
            item.Grow(vector);
        }
    }

    /// <summary>The run ended and these are all the points there are.</summary>
    public void EndLive()
    {
        if (IsLive)
        {
            _canShowSpectrum = null;
            IsLive = false;
            ExpectedXRange = null;
            Measured = MeasureAsync();
        }
    }

    /// <summary>Takes over how <paramref name="live"/>, the plot of the same run while it went on, was looked at.</summary>
    public void Continue(PlotViewModel live)
    {
        ArgumentNullException.ThrowIfNull(live);
        CopyTraces(live);
        ShowCursors = live.ShowCursors;
        ExpressionText = live.ExpressionText;
        EditedExpression = live.EditedExpression is { } edited ? _expressions.Find(e => e.Name == edited.Name) : null;
        ExpressionProblem = live.ExpressionProblem;
    }
}
