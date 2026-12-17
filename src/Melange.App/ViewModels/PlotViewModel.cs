using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Controls.Plotting;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>
/// One analysis of the open result: which of its vectors are plotted, or for results without an
/// x axis (operating point, transfer function) the table of values.
/// </summary>
public sealed partial class PlotViewModel : ObservableObject
{
    private readonly PyramidCache _pyramids;
    private readonly List<VectorItemViewModel> _all;
    private int _loading;

    public PlotViewModel(Plot plot, PyramidCache pyramids)
    {
        ArgumentNullException.ThrowIfNull(plot);
        ArgumentNullException.ThrowIfNull(pyramids);
        Plot = plot;
        _pyramids = pyramids;
        _all = [.. plot.Vectors.Select(v => new VectorItemViewModel(v, OnVectorChanged))];
        Vectors = [.. _all];
        if (plot.IsStepped && plot.Scale is not null)
        {
            Steps = [.. plot.Steps.Select(s => new StepItemViewModel(s, TracePalette.Colors[s.Index % TracePalette.Colors.Count], OnStepsChanged))];
        }
        if (plot.Scale is null)
        {
            Rows = [.. plot.Vectors.Select(v => new ValueRow(v.Name, Format(v)))];
        }
    }

    public Plot Plot { get; }

    public string Name => Plot.Name;

    /// <summary>False for results that are a list of values rather than curves.</summary>
    public bool HasScale => Plot.Scale is not null;

    public string XUnit => Plot.Scale?.Unit ?? "";

    /// <summary>The unit of the plotted traces when they share one, else empty.</summary>
    [ObservableProperty]
    public partial string YUnit { get; private set; } = "";

    /// <summary>The vectors whose name contains <see cref="Filter"/>.</summary>
    public ObservableCollection<VectorItemViewModel> Vectors { get; }

    /// <summary>The plotted vectors, in the order they were added.</summary>
    public ObservableCollection<VectorItemViewModel> Legend { get; } = [];

    public IReadOnlyList<ValueRow> Rows { get; } = [];

    /// <summary>The runs of a stepped analysis, to choose which are drawn; empty when not stepped.</summary>
    public IReadOnlyList<StepItemViewModel> Steps { get; } = [];

    public bool IsStepped => Steps.Count > 0;

    /// <summary>
    /// With one vector plotted, each step gets its own colour and the legend lists the steps; with
    /// several, the colours tell the vectors apart instead.
    /// </summary>
    [ObservableProperty]
    public partial bool ColoursBySteps { get; private set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    /// <summary>Whether the two measurement cursors are shown.</summary>
    [ObservableProperty]
    public partial bool ShowCursors { get; set; }

    /// <summary>What the plot control draws; a new list on every change.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlotTrace> Traces { get; private set; } = [];

    /// <summary>Shown over the plot while traces load or when nothing is plotted.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; } = "Check a vector on the left to plot it.";

    /// <summary>Completes when every trace that was asked for is plotted (for tests).</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    public VectorItemViewModel? Find(string name) =>
        _all.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Plots the output node when the result has one: <c>V(out)</c>.</summary>
    public void PlotDefault()
    {
        if (HasScale && Find("V(out)") is { } output)
        {
            output.IsPlotted = true;
        }
    }

    [RelayCommand]
    private void SelectAllSteps(bool selected)
    {
        foreach (var step in Steps)
        {
            step.IsSelected = selected;
        }
    }

    private void OnStepsChanged()
    {
        if (Legend.Count > 0)
        {
            Loaded = RefreshAsync();
        }
    }

    partial void OnFilterChanged(string value)
    {
        Vectors.Clear();
        foreach (var item in _all.Where(v => v.Name.Contains(value.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            Vectors.Add(item);
        }
    }

    private void OnVectorChanged(VectorItemViewModel item)
    {
        if (!HasScale)
        {
            return;
        }

        if (item.IsPlotted && !Legend.Contains(item))
        {
            item.Color = TracePalette.Next(Legend.Select(v => v.Color));
            Legend.Add(item);
        }
        else if (!item.IsPlotted)
        {
            Legend.Remove(item);
        }

        Loaded = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var shown = Legend.Where(v => !v.IsHidden).ToList();
        _loading++;
        Message = shown.Count == 0 ? null : "Loading...";
        string? failure = null;
        try
        {
            var bySteps = IsStepped && Legend.Count == 1;
            var steps = IsStepped ? Steps.Where(s => s.IsSelected).ToList() : null;
            var traces = new List<PlotTrace>();
            foreach (var item in shown)
            {
                MinMaxPyramid pyramid;
                try
                {
                    pyramid = await _pyramids.GetAsync(new TraceSource(Plot.Scale!, item.Vector, QuantityOf(item.Vector))).ConfigureAwait(true);
                }
                catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
                {
                    // Plot the others, and say which one is missing.
                    failure = $"Could not read {item.Name}: {e.Message}";
                    continue;
                }

                // Steps are drawn separately so the end of one run is not joined to the start of the next.
                traces.AddRange(steps is null
                    ? Plot.Steps.Select(step => new PlotTrace(item.Name, item.Color, pyramid, step.Start, step.Count))
                    : steps.Select(step => new PlotTrace(item.Name, bySteps ? step.Color : item.Color, pyramid, step.Step.Start, step.Step.Count)
                    {
                        Label = $"{item.Name} {step.Label}",
                    }));
            }

            // A later change may have finished first; only the newest list counts.
            if (shown.SequenceEqual(Legend.Where(v => !v.IsHidden)) && (steps is null || steps.SequenceEqual(Steps.Where(s => s.IsSelected))))
            {
                Traces = traces;
                ColoursBySteps = bySteps;
                var units = shown.Select(v => UnitOf(v.Vector)).Distinct().ToList();
                YUnit = units.Count == 1 ? units[0] : "";
            }
        }
        finally
        {
            if (--_loading == 0)
            {
                Message = failure ?? (Legend.Count == 0 ? "Check a vector on the left to plot it." : null);
            }
        }
    }

    /// <summary>Complex (AC) vectors are plotted as magnitude in dB.</summary>
    private static TraceQuantity QuantityOf(ResultVector vector) => vector.IsComplex ? TraceQuantity.MagnitudeDb : TraceQuantity.Real;

    private static string UnitOf(ResultVector vector) => vector.IsComplex ? "dB" : vector.Unit;

    private static string Format(ResultVector vector)
    {
        if (vector.Length == 0)
        {
            return "";
        }

        var value = vector.IsComplex ? vector.GetComplex(0).Magnitude : vector[0];
        return EngineeringNotation.FormatDisplay(value, null, 6) + vector.Unit;
    }
}
