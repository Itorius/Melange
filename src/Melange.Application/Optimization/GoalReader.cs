using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Expressions;
using Melange.Results.Measurements;

namespace Melange.Application.Optimization;

/// <summary>Reads what goals are about from the results of a run with one step per set of values.</summary>
internal static partial class GoalReader
{
    /// <summary>The goals' results, by set and then by goal.</summary>
    /// <exception cref="FormatException">A goal names a signal the results do not have, or its expression cannot be read.</exception>
    public static IReadOnlyList<GoalValue[]> Read(Dataset dataset, IReadOnlyList<OptimizationGoal> goals, SourceMap names, int sets)
    {
        var results = Enumerable.Range(0, sets).Select(_ => new GoalValue[goals.Count]).ToArray();
        for (var g = 0; g < goals.Count; g++)
        {
            var goal = goals[g];
            if (goal.Quantity == GoalQuantity.Measurement)
            {
                foreach (var measured in dataset.Measurements.Where(m => string.Equals(m.Name, goal.Of, StringComparison.OrdinalIgnoreCase)))
                {
                    if ((measured.Step ?? 0) is var step && step < sets)
                    {
                        results[step][g] = new GoalValue(measured.Value is { } v && double.IsFinite(v) ? v : null, measured.IsComplex);
                    }
                }

                continue;
            }

            var plot = dataset.Plots.FirstOrDefault(p => p.Kind is AnalysisKind.Ac or AnalysisKind.SParameters && p.Scale is not null);
            if (plot is null)
            {
                continue;
            }

            if (!TraceExpression.TryParse(goal.Of, plot, out var expression, out var problem, name => Find(plot, names, name)))
            {
                throw new FormatException($"{goal.Of}: {problem!.Message}");
            }

            var response = expression!.Vector;
            for (var s = 0; s < Math.Min(sets, plot.Steps.Count); s++)
            {
                results[s][g] = new GoalValue(Of(goal, plot, response, plot.Steps[s]) is { } v && double.IsFinite(v) ? v : null, OptimizationGoal.IsDecibels(goal.Quantity));
            }
        }

        return results;
    }

    private static double? Of(OptimizationGoal goal, Plot plot, ResultVector response, StepRange step)
    {
        switch (goal.Quantity)
        {
            case GoalQuantity.PeakGain:
                return Enumerable.Range(step.Start, step.Count).Select(i => Decibels(response, i)).Where(double.IsFinite).Select(v => (double?)v).Max();
            case GoalQuantity.GainAt:
                return GainAt(plot.Scale!, response, step, goal.At ?? double.NaN);
            default:
                var measured = FrequencyResponse.Measure(plot.Scale!, response, [step])[0];
                return goal.Quantity switch
                {
                    GoalQuantity.UpperCutoff => measured.UpperCutoff,
                    GoalQuantity.LowerCutoff => measured.LowerCutoff,
                    GoalQuantity.UnityGain => measured.UnityGain,
                    GoalQuantity.PhaseMargin => measured.PhaseMargin,
                    _ => measured.GainMargin,
                };
        }
    }

    /// <summary>The gain between the simulated points, on a logarithmic frequency axis; null outside of them.</summary>
    private static double? GainAt(ResultVector frequency, ResultVector response, StepRange step, double at)
    {
        for (var i = step.Start; i < step.Start + step.Count; i++)
        {
            if (Math.Abs(frequency[i] - at) <= 1e-9 * at)
            {
                return Decibels(response, i);
            }

            if (i > step.Start && (frequency[i - 1] - at) * (frequency[i] - at) < 0 && frequency[i - 1] > 0 && frequency[i] > 0)
            {
                var part = Math.Log(at / frequency[i - 1]) / Math.Log(frequency[i] / frequency[i - 1]);
                return Decibels(response, i - 1) + (part * (Decibels(response, i) - Decibels(response, i - 1)));
            }
        }

        return null;
    }

    private static double Decibels(ResultVector response, int index) => 20 * Math.Log10(response.GetComplex(index).Magnitude);

    /// <summary>A vector by the name of its net or part in the schematic, or in the netlist.</summary>
    private static ResultVector? Find(Plot plot, SourceMap names, string name)
    {
        if (plot.Find(name) is { } same)
        {
            return same;
        }

        if (Vector().Match(name) is not { Success: true } match)
        {
            return null;
        }

        var (kind, inside) = (match.Groups["kind"].Value, match.Groups["name"].Value.Trim());
        var inNetlist = kind.Equals("V", StringComparison.OrdinalIgnoreCase)
            ? names.Nodes.Values.FirstOrDefault(n => Is(n.DisplayName))?.Node
            : names.Elements.Values.FirstOrDefault(e => Is(e.DisplayName))?.Element;
        return inNetlist is null ? null : plot.Find($"{kind}({inNetlist})");

        bool Is(string other) => string.Equals(other, inside, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^(?<kind>\w+)\((?<name>.*)\)$")]
    private static partial Regex Vector();
}
