using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Controls.Plotting;
using Melange.Core;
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

        PlotLane Lane(BusWave values, double end) => new(item.Name, color, values, end) { Label = BusLane().Match(label) is { Success: true } bus ? bus.Groups["bus"].Value : label, Detail = detail };
    }

    /// <summary>A lane with one whole bus, <c>hex(logic(V(D[7:0]), 2.5))</c>: beside it there is only room for the name of the bus.</summary>
    [GeneratedRegex(@"^(hex|dec|bin)\((D\((?<bus>[^(),]+:[^(),]+)\)|logic\(V\((?<bus>[^(),]+:[^(),]+)\), *[^(),]+\))\)$", RegexOptions.IgnoreCase)]
    private static partial Regex BusLane();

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

        if (await ThresholdOfAsync([item]).ConfigureAwait(true) is { } threshold)
        {
            AddAndPlot($"{LogicFunctions.Logic}({ReferenceTo(item)}, {threshold})");
        }
    }

    /// <summary>Halfway between the lowest and the highest value of some vectors, as it is written in an expression; null when they could not be read.</summary>
    private async Task<string?> ThresholdOfAsync(IReadOnlyList<VectorItemViewModel> items)
    {
        var (min, max) = (double.PositiveInfinity, double.NegativeInfinity);
        foreach (var item in items)
        {
            try
            {
                var values = (await PyramidsOf(item).ConfigureAwait(true)).Values;
                var extent = values.Query(0, values.Source.Length);
                (min, max) = extent.IsEmpty ? (min, max) : (Math.Min(min, extent.Min), Math.Max(max, extent.Max));
            }
            catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
            {
                Message = $"Could not read {item.DisplayName}: {e.Message}";
                return null;
            }
        }

        // What stays at 0 V is low.
        return EngineeringNotation.FormatDisplay(min < max ? (min + max) / 2 : double.IsFinite(max) && max > 0 ? max / 2 : 0.5, null, 3);
    }

    /// <summary>
    /// Plots the nets of a bus as one number: digital signals as they are, voltages with one threshold for all. Null stands for ground.
    /// </summary>
    /// <param name="signals">The nets, the most significant first.</param>
    /// <returns>Why it cannot be plotted; null when it is.</returns>
    public string? ShowBusOf(IReadOnlyList<VectorItemViewModel?> signals)
    {
        ArgumentNullException.ThrowIfNull(signals);
        var voltages = signals.OfType<VectorItemViewModel>().Where(s => !IsLane(s)).ToList();
        if (!voltages.TrueForAll(CanShowAsLogic))
        {
            return IsLive ? "A bus can be plotted when the run is over." : "A bus is plotted as a number, which takes a transient or a DC sweep. Probe one of its nets.";
        }

        Loaded = ShowAsync();
        return null;

        async Task ShowAsync()
        {
            if (await ThresholdOfAsync(voltages).ConfigureAwait(true) is { } threshold)
            {
                var before = Loaded;
                AddAndPlot($"{LogicFunctions.Hexadecimal}({Signals(threshold)})");
                if (!ReferenceEquals(Loaded, before))
                {
                    await Loaded.ConfigureAwait(true);
                }
            }
        }

        string Signals(string threshold)
        {
            // D(D[7:0]) in place of eight signals.
            if (signals.All(s => s?.DisplayName.EndsWith(')') == true) && signals.Select(s => s!.DisplayName[..1]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
                && BusName.Of([.. signals.Select(s => s!.DisplayName[2..^1])]) is { Width: > 1 } bus)
            {
                return voltages.Count == 0 ? $"D({bus})" : $"{LogicFunctions.Logic}(V({bus}), {threshold})";
            }

            return string.Join(", ", signals.Select(s => s is null ? $"{LogicFunctions.Logic}(0, 1)" : IsLane(s) ? ReferenceTo(s) : $"{LogicFunctions.Logic}({ReferenceTo(s)}, {threshold})"));
        }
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
