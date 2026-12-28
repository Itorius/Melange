namespace Melange.Results.Measurements;

/// <summary>What one part adds to the noise at the output.</summary>
/// <param name="Vector">Its vector, such as <c>V(r1)</c>.</param>
/// <param name="Total">Its noise over the whole band, in V RMS.</param>
/// <param name="Share">Its share of the output's noise power (0.8 is 80%); the shares of all parts add up to 1.</param>
public sealed record NoiseShare(ResultVector Vector, double Total, double Share);

/// <summary>The totals of one step of a noise analysis: its densities summed over the band that was simulated.</summary>
/// <param name="Step">The step.</param>
/// <param name="Start">The lowest frequency.</param>
/// <param name="Stop">The highest frequency.</param>
/// <param name="Output">The noise at the output, in V RMS.</param>
/// <param name="Input">The noise at the input that would give it, in <paramref name="InputUnit"/> RMS; null when the results have none.</param>
/// <param name="InputUnit">V or A, after the input source.</param>
/// <param name="Shares">What the parts add, the largest first.</param>
public sealed record NoiseSummary(StepRange Step, double Start, double Stop, double Output, double? Input, string InputUnit, IReadOnlyList<NoiseShare> Shares)
{
    /// <summary>Whether <paramref name="name"/> is a vector of the circuit as a whole rather than of a part.</summary>
    public static bool IsTotal(string name) => IsOutput(name) || IsInput(name) || name.Equals("gain", StringComparison.OrdinalIgnoreCase);

    private static bool IsOutput(string name) => name.ToUpperInvariant() is "V(ONOISE)" or "ONOISE";

    private static bool IsInput(string name) => name.ToUpperInvariant() is "V(INOISE)" or "I(INOISE)" or "INOISE";

    /// <summary>The density at the output; null when these are not the results of a noise analysis.</summary>
    public static ResultVector? OutputOf(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        return plot is { Kind: AnalysisKind.Noise, Scale: not null } ? plot.Vectors.FirstOrDefault(v => IsOutput(v.Name)) : null;
    }

    /// <summary>
    /// The totals per step; empty when <paramref name="plot"/> is not a noise analysis. One frequency is not a band to sum
    /// over; LTspice draws its results in a stepped run over the stepped value instead.
    /// </summary>
    public static IReadOnlyList<NoiseSummary> Measure(Plot plot)
    {
        if (OutputOf(plot) is not { } output || plot.Scale!.Kind != VectorKind.Frequency)
        {
            return [];
        }

        var input = plot.Vectors.FirstOrDefault(v => IsInput(v.Name));
        var parts = PartsOf(plot);
        var results = new List<NoiseSummary>();
        foreach (var step in plot.Steps.Where(s => s.Count > 1))
        {
            var frequency = plot.Scale!.ToArray(step.Start, step.Count);
            double Total(ResultVector vector) => Power(frequency, vector.ToArray(step.Start, step.Count));

            var power = Total(output);
            var shares = parts
                .Select(v => (Vector: v, Power: Total(v)))
                .OrderByDescending(p => p.Power)
                .Select(p => new NoiseShare(p.Vector, Math.Sqrt(p.Power), power > 0 ? p.Power / power : 0))
                .ToList();
            results.Add(new NoiseSummary(step, frequency[0], frequency[^1], Math.Sqrt(power), input is null ? null : Math.Sqrt(Total(input)),
                input?.Unit.StartsWith('A') == true ? "A" : "V", shares));
        }

        return results;
    }

    /// <summary>
    /// What a vector such as <c>V(q1.rb)</c> is a detail of: the noise of one source inside a part, here <c>q1</c> and
    /// <c>rb</c>. Null for the noise of a whole part. A part's name can have a dot of its own, so look for the part first.
    /// </summary>
    public static (string Part, string Source)? DetailOf(string element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var dot = element.LastIndexOf('.');
        return dot > element.LastIndexOf(':') + 1 && dot < element.Length - 1 ? (element[..dot], element[(dot + 1)..]) : null;
    }

    /// <summary>
    /// The vectors that add up to the output's noise. LTspice writes a semiconductor's noise as a total, <c>V(q1)</c>, and also
    /// by source, <c>V(q1.rb)</c>; the sources count only when their total is missing.
    /// </summary>
    private static List<ResultVector> PartsOf(Plot plot)
    {
        var parts = plot.Vectors.Where(v => !IsTotal(v.Name) && v.Name.StartsWith("V(", StringComparison.OrdinalIgnoreCase) && v.Name.EndsWith(')')).ToList();
        var names = parts.Select(v => v.Name[2..^1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. parts.Where(v => DetailOf(v.Name[2..^1]) is not { } detail || !names.Contains(detail.Part))];
    }

    /// <summary>
    /// The area under the square of a density. Between two points the square is taken as a power of the frequency, a
    /// straight line on a log-log plot: exact for white and 1/f noise however far apart the points are.
    /// </summary>
    public static double Power(ReadOnlySpan<double> frequency, ReadOnlySpan<double> density)
    {
        double sum = 0;
        for (var i = 1; i < frequency.Length; i++)
        {
            double f0 = frequency[i - 1], f1 = frequency[i], p0 = density[i - 1] * density[i - 1], p1 = density[i] * density[i];
            if (!(f1 > f0))
            {
                continue;
            }

            if (!(f0 > 0 && p0 > 0 && p1 > 0))
            {
                sum += (p0 + p1) / 2 * (f1 - f0);
                continue;
            }

            // p = p0 (f/f0)^a, so the area is p0 f0 ((f1/f0)^(a+1) - 1) / (a+1), and p0 f0 ln(f1/f0) at a = -1.
            var span = Math.Log(f1 / f0);
            var grow = Math.Log(p1 / p0) + span;
            sum += p0 * f0 * span * (Math.Abs(grow) < 1e-9 ? 1 : (Math.Exp(grow) - 1) / grow);
        }

        return sum;
    }
}
