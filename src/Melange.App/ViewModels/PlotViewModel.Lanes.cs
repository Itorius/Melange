using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Controls.Plotting;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Results.Expressions;

namespace Melange.App.ViewModels;

/// <summary>
/// Digital signals in a plot: each has a lane of its own below the traces. A voltage taken as a signal and several signals read as a
/// number are expressions (<c>logic(V(out), 2.5)</c>, <c>hex(D(q1), D(q0))</c>), so they are saved, named and edited like others.
/// </summary>
public sealed partial class PlotViewModel
{
    /// <summary>What was read for the lanes of each vector, by step: reading a voltage goes through all of its points.</summary>
    private readonly ConditionalWeakTable<ResultVector, ConcurrentDictionary<int, BusWave>> _waves = [];

    /// <summary>The digital signals the plot control draws; a new list on every change.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlotLane> Lanes { get; private set; } = [];

    private bool IsLane(VectorItemViewModel item) => HasScale && LogicLane.Of(item.Vector) is not null;

    /// <summary>The lanes of a signal: one for each step that is drawn, and of a tolerance analysis for the nominal run and the picked one.</summary>
    private async Task<IReadOnlyList<PlotLane>> LanesOf(VectorItemViewModel item, bool bySteps)
    {
        var lanes = new List<PlotLane>();
        foreach (var run in IsStepped ? MeasuredSteps : [])
        {
            lanes.Add(await LaneOf(item, run.Step, bySteps ? run.Color : item.Color, item.DisplayName, run.Label).ConfigureAwait(true));
        }

        foreach (var range in IsStepped ? [] : Ranges)
        {
            lanes.Add(await LaneOf(item, range, item.Color, item.DisplayName, "").ConfigureAwait(true));
        }

        return lanes;
    }

    /// <summary>A signal during a run. While the run goes on the simulator has not written its digital signals, so every lane waits for the end.</summary>
    private async Task<PlotLane> LaneOf(VectorItemViewModel item, StepRange step, Color color, string label, string detail)
    {
        var (scale, vector) = (Plot.Scale!, item.Vector);
        var logic = LogicLane.Of(vector)!;
        var waves = _waves.GetOrCreateValue(vector);
        if (IsLive)
        {
            return Lane(logic.Read(scale, step with { Count = 0 }), 0);
        }

        if (!waves.TryGetValue(step.Index, out var wave))
        {
            wave = await Task.Run(() => logic.Read(scale, step)).ConfigureAwait(true);
            waves[step.Index] = wave;
        }

        return Lane(wave, step.Count == 0 ? 0 : Math.Max(scale[step.Start], scale[step.Start + step.Count - 1]));

        PlotLane Lane(BusWave values, double end) => new(item.Name, color, values, end) { Label = label, Detail = detail };
    }

    /// <summary>The signal in another run, for <see cref="CompareWith"/>.</summary>
    private async Task<IReadOnlyList<PlotLane>> ComparedLanesOf(VectorItemViewModel match, VectorItemViewModel item, IEnumerable<StepRange> steps, Color color, string run)
    {
        var lanes = new List<PlotLane>();
        foreach (var step in steps.Where(s => !IsToleranceRun || s.Index == 0))
        {
            lanes.Add(await LaneOf(match, step, color, item.DisplayName, IsStepped ? $"{Steps[step.Index].Label} ({run})" : run).ConfigureAwait(true));
        }

        return lanes;
    }

    /// <summary>Whether an item can be shown as a digital signal: it has real values over an axis.</summary>
    public bool CanShowAsLogic(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return HasScale && !IsLive && Spectrum is null && !item.HasProblem && !item.Vector.IsComplex && !IsLane(item);
    }

    /// <summary>
    /// Plots a voltage, or anything else with real values, as a digital signal. Its threshold is halfway between the lowest and the
    /// highest value; it is part of the expression this makes, where it can be changed.
    /// </summary>
    public async Task ShowAsLogicAsync(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!CanShowAsLogic(item))
        {
            return;
        }

        double threshold;
        try
        {
            var values = (await PyramidsOf(item).ConfigureAwait(true)).Values;
            var extent = values.Query(0, values.Source.Length);
            threshold = extent.IsEmpty ? 0 : (extent.Min + extent.Max) / 2;
        }
        catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
        {
            Message = $"Could not read {item.DisplayName}: {e.Message}";
            return;
        }

        AddAndPlot($"{LogicFunctions.Logic}({ReferenceTo(item)}, {EngineeringNotation.FormatDisplay(threshold, null, 3)})");
    }

    /// <summary>The plotted signals that can be read together as a number, as their lanes are from top to bottom.</summary>
    private List<VectorItemViewModel> ShownSignals => [.. Legend.Where(v => !v.IsHidden && LogicLane.Of(v.Vector) is { Format: null })];

    /// <summary>Whether <see cref="ShowBus"/> has signals to work with.</summary>
    public bool CanShowBus => HasScale && ShownSignals.Count > 1;

    /// <summary>Plots the signals that are shown as one number, the top one as its most significant digit.</summary>
    public void ShowBus()
    {
        if (CanShowBus)
        {
            AddAndPlot($"{LogicFunctions.Hexadecimal}({string.Join(", ", ShownSignals.Select(ReferenceTo))})");
        }
    }

    /// <summary>How the number of a bus is written; null for anything else, and for a bus that is another one under a new name.</summary>
    public static BusFormat? FormatOf(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Expression is { } text && LogicLane.Of(item.Evaluated ?? item.Vector)?.Format is { } format &&
            text.StartsWith(LogicFunctions.NameOf(format) + "(", StringComparison.OrdinalIgnoreCase) ? format : null;
    }

    /// <summary>Writes the number of a bus in another way.</summary>
    public void SetFormat(VectorItemViewModel item, BusFormat format)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (FormatOf(item) is not { } now || now == format)
        {
            return;
        }

        var formula = LogicFunctions.NameOf(format) + item.Expression![LogicFunctions.NameOf(now).Length..];
        if (item.IsNamed)
        {
            item.Expression = formula;
        }
        else if (Find(formula) is { } same)
        {
            // There already; two of the same could not be told apart.
            (same.IsPlotted, item.IsPlotted) = (true, false);
            return;
        }
        else
        {
            item = Rewrite(item, formula);
        }

        Evaluate([item]);
        OnExpressionsChanged();
    }

    private void AddAndPlot(string formula)
    {
        RestoreExpressions([formula]);
        if (Find(formula) is { } item)
        {
            item.IsPlotted = true;
        }
    }

    /// <summary>An item as it is written in an expression.</summary>
    private static string ReferenceTo(VectorItemViewModel item) => item.IsNamed ? item.Name : item.Expression ?? item.DisplayName;
}
