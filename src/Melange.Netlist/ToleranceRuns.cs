using System.Collections.Immutable;
using System.Text;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;

namespace Melange.Netlist;

/// <summary>One part of a tolerance run and how far its value is off in every run.</summary>
/// <param name="Element">Its netlist name with the blocks it is in, as in the source map (<c>X1:R1</c>).</param>
/// <param name="DisplayName">The same in the user's names.</param>
/// <param name="Component">The part on its sheet.</param>
/// <param name="Nominal">Its value; null when it is an expression.</param>
/// <param name="Tolerance">The largest deviation, as a fraction (0.01 for 1%).</param>
/// <param name="Deviations">The deviation of each run as a fraction; the first is 0.</param>
public sealed record TolerancePart(string Element, string DisplayName, ObjectId Component, double? Nominal, double Tolerance, ImmutableArray<double> Deviations);

/// <summary>
/// The runs of a profile with <see cref="ToleranceSettings"/>: the nominal circuit first, then one per set of values. The values
/// are chosen here, not by the simulator, so that they are the same everywhere and can be shown.
/// </summary>
/// <param name="Count">The number of runs with the nominal one.</param>
/// <param name="Parts">The parts that vary; the same part of a block used twice is there twice and varies on its own.</param>
public sealed record ToleranceRuns(int Count, ImmutableArray<TolerancePart> Parts)
{
    /// <summary>The parameter that counts the runs, from 0 for the nominal one.</summary>
    public const string RunParameter = "melange_run";

    /// <summary>Deviations are rounded to this many decimals, so that what is shown is what was simulated.</summary>
    private const int Decimals = 7;

    internal static ToleranceRuns? Of(ToleranceSettings settings, NetlistDocument document, DiagnosticCollector diagnostics)
    {
        var steps = document.RawDirectives.FirstOrDefault(d => d.Text.ReplaceLineEndings("\n").Split('\n').Any(l => l.TrimStart().StartsWith(".step", StringComparison.OrdinalIgnoreCase)));
        if (steps is not null)
        {
            diagnostics.Add(Diagnostic.Error(NetlistCodes.Tolerance, "Tolerance runs cannot be combined with a .step directive; remove one of them.").For(steps.Origin.Object));
        }

        var found = Varying(document).ToList();
        if (found.Count == 0)
        {
            diagnostics.Add(Diagnostic.Error(NetlistCodes.Tolerance, "No part has a tolerance to vary. Set one in the profile, or on a part."));
            return null;
        }

        var worstCase = settings.Mode == ToleranceMode.WorstCase;
        if (worstCase && found.Count > ToleranceSettings.MaxWorstCaseParts)
        {
            diagnostics.Add(Diagnostic.Error(NetlistCodes.Tolerance,
                $"Worst case tries every combination of limits, which works for up to {ToleranceSettings.MaxWorstCaseParts} parts; {found.Count} have a tolerance here. Set the tolerance of those that matter little to 0, or use Monte Carlo."));
            return null;
        }

        var count = 1 + (worstCase ? 1 << found.Count : Math.Clamp(settings.Runs, 1, ToleranceSettings.MaxRuns));
        return new ToleranceRuns(count, [.. found.Select((part, index) => part with
        {
            Deviations = [0, .. Enumerable.Range(1, count - 1).Select(run => Math.Round(part.Tolerance * (worstCase
                ? ((run - 1) >> index & 1) == 0 ? -1 : 1
                : Random(settings, part.DisplayName, run)), Decimals))],
        })]);
    }

    /// <summary>The parts with a tolerance, with their path, in netlist order.</summary>
    private static IEnumerable<TolerancePart> Varying(NetlistDocument document)
    {
        var sheets = document.Subcircuits.ToDictionary(s => s.Sheet);
        return Of(document.Elements, "", "");

        IEnumerable<TolerancePart> Of(ImmutableArray<NetlistElement> elements, string prefix, string displayPrefix) => elements.SelectMany(e =>
            e.BlockSheet is { } sheet && sheets.TryGetValue(sheet, out var inside)
                ? Of(inside.Elements, prefix + e.Name + SourceMap.PathSeparator, displayPrefix + e.Designator + SourceMap.PathSeparator)
            : e.Tolerance is { } tolerance ? [new TolerancePart(prefix + e.Name, displayPrefix + e.Designator, e.Origin.Object, PartTolerance.NominalOf(e), tolerance, [])]
            : []);
    }

    /// <summary>
    /// The deviation of a part in a run, from -1 to 1. It depends on the seed, the part's name and the run alone, so adding a
    /// part or more runs leaves the others as they were. Not <see cref="System.Random"/>, whose numbers may change with
    /// the .NET version.
    /// </summary>
    private static double Random(ToleranceSettings settings, string part, int run)
    {
        var state = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(part.ToUpperInvariant()))
        {
            state = (state ^ b) * 1099511628211UL;
        }

        state = Mix(state ^ Mix((ulong)settings.Seed)) ^ Mix(~(ulong)run);
        if (settings.Distribution == ToleranceDistribution.Uniform)
        {
            return (2 * Next(ref state)) - 1;
        }

        while (true)
        {
            var radius = Math.Sqrt(-2 * Math.Log(1 - Next(ref state)));
            var value = radius * Math.Cos(2 * Math.PI * Next(ref state)) / 3;
            if (Math.Abs(value) <= 1)
            {
                return value;
            }
        }
    }

    /// <summary>The next number from 0 up to 1 (SplitMix64).</summary>
    private static double Next(ref ulong state) => (Mix(state += 0x9E3779B97F4A7C15UL) >> 11) * (1.0 / (1UL << 53));

    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
