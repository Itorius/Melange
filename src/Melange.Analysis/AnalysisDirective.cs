using System.Collections.Immutable;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>
/// Reads an analysis card typed as a SPICE directive (<c>.op</c>, <c>.dc</c>, <c>.ac</c>, <c>.tran</c>, <c>.noise</c>, <c>.tf</c>, <c>.sp</c>) into an
/// analysis, so a directive placed on the sheet can become a profile. Values use SPICE's notation, where
/// <c>M</c> is milli, because the directive was written for the simulator.
/// </summary>
public static class AnalysisDirective
{
    private static readonly string[] Cards = [".op", ".dc", ".ac", ".tran", ".noise", ".tf", ".sp"];

    /// <summary>Whether the line starts with one of the analysis cards this class reads.</summary>
    public static bool IsAnalysisCard(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Cards.Contains(Card(line));
    }

    /// <summary>
    /// The analysis the line describes, or null with the reason when it is not an analysis card or uses a form
    /// profiles cannot hold (<c>.tran</c> modifiers other than <c>uic</c> and <c>startup</c>).
    /// </summary>
    /// <param name="line">The line.</param>
    /// <param name="sweeps">
    /// The second and third source of a nested DC sweep. They are the same as a <c>.step</c> each, the second source varying
    /// faster, so they belong before the profile's other sweeps. LTspice gives identical results for both forms.
    /// </param>
    /// <param name="reason">Why the line cannot be an analysis.</param>
    public static SimulationAnalysis? Parse(string line, out ImmutableArray<ParameterSweep> sweeps, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(line);
        sweeps = [];
        var tokens = line.Trim().Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
        reason = null;
        switch (Card(line))
        {
            case ".op":
                if (tokens.Length == 1)
                {
                    return new OperatingPoint();
                }

                reason = ".op takes no settings in a profile.";
                return null;

            case ".dc":
                if (tokens.Length < 5)
                {
                    reason = ".dc needs a source, start, stop and increment.";
                    return null;
                }

                if (!Number(tokens[2], out var start, ref reason) || !Number(tokens[3], out var stop, ref reason) || !Number(tokens[4], out var increment, ref reason))
                {
                    return null;
                }

                if (OuterSweeps(tokens[5..]) is not { } outer)
                {
                    reason = "The second and third source of a DC sweep each need a start, stop and increment, or a list of values.";
                    return null;
                }

                sweeps = outer;
                return new DcSweep(tokens[1], start, stop, increment);

            case ".ac":
                if (tokens.Length > 1 && IsList(tokens[1]))
                {
                    return Frequencies(tokens[2..], ref reason) is { } listed ? Ac.List(listed) : null;
                }

                if (tokens.Length != 5)
                {
                    reason = ".ac needs a sweep type (dec, oct or lin), a number of points, and start and stop frequencies.";
                    return null;
                }

                return FrequencySweep(tokens[1..], ref reason) is var (sweep, points, from, to) ? new Ac(sweep, points, from, to) : null;

            case ".noise":
                // The output may have spaces after its comma: V(a, b).
                var close = line.IndexOf(')', StringComparison.Ordinal);
                var output = close < 0 ? "" : string.Concat(line[..(close + 1)].Trim()[".noise".Length..].Where(c => !char.IsWhiteSpace(c)));
                var settings = line[(close + 1)..].Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
                if (Noise.Nets(output) is not null && settings.Length > 1 && IsList(settings[1]))
                {
                    return Frequencies(settings[2..], ref reason) is { } listed ? Noise.List(output, settings[0], listed) : null;
                }

                if (Noise.Nets(output) is null || settings.Length != 5)
                {
                    reason = ".noise needs an output such as V(out), an input source, a sweep type (dec, oct or lin), a number of points, and start and stop frequencies.";
                    return null;
                }

                return FrequencySweep(settings[1..], ref reason) is var (type, count, first, last) ? new Noise(output, settings[0], type, count, first, last) : null;

            case ".tf":
                // As above, the output may have spaces.
                var end = line.IndexOf(')', StringComparison.Ordinal);
                var wanted = end < 0 ? "" : string.Concat(line[..(end + 1)].Trim()[".tf".Length..].Where(c => !char.IsWhiteSpace(c)));
                var input = line[(end + 1)..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (!TransferFunction.IsOutput(wanted) || input.Length != 1)
                {
                    reason = ".tf needs an output such as V(out) or I(V2), and an input source.";
                    return null;
                }

                return new TransferFunction(wanted, input[0]);

            case ".sp":
                // The 1 at the end asks for the noise figure.
                if (tokens.Length is not (5 or 6) || (tokens.Length == 6 && tokens[5] is not ("0" or "1")))
                {
                    reason = ".sp needs dec, oct or lin, a number of points, a start and a stop frequency, and a 1 at the end for the noise figure.";
                    return null;
                }

                return FrequencySweep(tokens[1..5], ref reason) is var (spacing, steps, lowest, highest) ? new SParameters(spacing, steps, lowest, highest, tokens.Length == 6 && tokens[5] == "1") : null;

            case ".tran":
                var uic = false;
                var startup = false;
                var values = new List<double>();
                foreach (var token in tokens.Skip(1))
                {
                    if (token.Equals("uic", StringComparison.OrdinalIgnoreCase))
                    {
                        uic = true;
                    }
                    else if (token.Equals("startup", StringComparison.OrdinalIgnoreCase))
                    {
                        startup = true;
                    }
                    else if (char.IsAsciiLetter(token[0]))
                    {
                        reason = $"The .tran option '{token}' cannot be set in a profile yet.";
                        return null;
                    }
                    else if (Number(token, out var value, ref reason))
                    {
                        values.Add(value);
                    }
                    else
                    {
                        return null;
                    }
                }

                // .tran Tstop, or .tran Tstep Tstop [Tstart [dTmax]]; a step of 0 lets the simulator choose.
                return values.Count switch
                {
                    1 => new Tran(new Time(values[0]), UseInitialConditions: uic, Startup: startup),
                    >= 2 and <= 4 => new Tran(
                        new Time(values[1]),
                        values[0] == 0 ? null : new Time(values[0]),
                        values.Count >= 3 && values[2] != 0 ? new Time(values[2]) : null,
                        values.Count == 4 ? new Time(values[3]) : null,
                        uic,
                        startup),
                    _ => Fail(".tran needs a stop time, or a step and a stop time with an optional start time and largest step.", out reason),
                };

            default:
                reason = "This is not an .op, .dc, .ac, .tran, .noise, .tf or .sp directive.";
                return null;
        }
    }

    /// <summary>As the other overload, for an analysis alone: a nested DC sweep, which needs sweeps too, gives null.</summary>
    public static SimulationAnalysis? Parse(string line, out string? reason)
    {
        var analysis = Parse(line, out var sweeps, out reason);
        if (analysis is not null && !sweeps.IsEmpty)
        {
            reason = "A nested DC sweep (two sources) is an analysis and a sweep.";
            return null;
        }

        return analysis;
    }

    /// <summary>A profile name for the analysis: "Transient", "AC", "Noise", "Transfer function", "S-parameters", "DC sweep" or "Operating point".</summary>
    public static string DefaultProfileName(SimulationAnalysis analysis) => analysis switch
    {
        Tran => "Transient",
        Ac => "AC",
        Noise => "Noise",
        TransferFunction => "Transfer function",
        SParameters => "S-parameters",
        DcSweep => "DC sweep",
        _ => "Operating point",
    };

    /// <summary>The sweeps that follow the first one of a <c>.dc</c> line; null when they do not read.</summary>
    private static ImmutableArray<ParameterSweep>? OuterSweeps(string[] tokens)
    {
        // Each starts with a word (the source, or how its values are spaced before that) and ends where the next one starts.
        var sweeps = ImmutableArray.CreateBuilder<ParameterSweep>();
        for (var i = 0; i < tokens.Length;)
        {
            var end = i + (tokens[i].ToLowerInvariant() is "dec" or "oct" or "lin" ? 2 : 1);
            while (end < tokens.Length && (IsList(tokens[end]) || EngineeringNotation.TryParseNumber(tokens[end], ScaleRules.Spice, out _, out _)))
            {
                end++;
            }

            if (end > tokens.Length || SweepDirective.Parse(tokens[i..end], temperature: true) is not { Kind: SweepTargetKind.Source } sweep)
            {
                return null;
            }

            sweeps.Add(sweep);
            i = end;
        }

        return sweeps.ToImmutable();
    }

    private static bool IsList(string word) => word.Equals("list", StringComparison.OrdinalIgnoreCase);

    /// <summary>The frequencies after <c>list</c>; null when there are none or one is not a number.</summary>
    private static List<Frequency>? Frequencies(string[] tokens, ref string? reason)
    {
        var frequencies = new List<Frequency>();
        foreach (var token in tokens)
        {
            if (!Number(token, out var value, ref reason))
            {
                return null;
            }

            frequencies.Add(new Frequency(value));
        }

        reason = frequencies.Count == 0 ? "A list of frequencies needs at least one." : null;
        return frequencies.Count == 0 ? null : frequencies;
    }

    /// <summary>The sweep type, points, start and stop that end an <c>.ac</c> and a <c>.noise</c> line.</summary>
    private static (AcSweepType Sweep, int Points, Frequency Start, Frequency Stop)? FrequencySweep(string[] tokens, ref string? reason)
    {
        AcSweepType? sweep = tokens[0].ToLowerInvariant() switch
        {
            "dec" => AcSweepType.Decade,
            "oct" => AcSweepType.Octave,
            "lin" => AcSweepType.Linear,
            _ => null,
        };
        if (sweep is null)
        {
            reason = $"'{tokens[0]}' is not an AC sweep type; use dec, oct or lin.";
            return null;
        }

        if (!Number(tokens[1], out var points, ref reason) || !Number(tokens[2], out var start, ref reason) || !Number(tokens[3], out var stop, ref reason))
        {
            return null;
        }

        if (points != Math.Floor(points) || points is < 1 or > int.MaxValue)
        {
            reason = $"'{tokens[1]}' is not a whole number of points.";
            return null;
        }

        return (sweep.Value, (int)points, new Frequency(start), new Frequency(stop));
    }

    private static SimulationAnalysis? Fail(string why, out string? reason)
    {
        reason = why;
        return null;
    }

    private static string Card(string line) => line.TrimStart().Split([' ', '\t'], 2)[0].ToLowerInvariant();

    private static bool Number(string text, out double value, ref string? reason)
    {
        if (EngineeringNotation.TryParseNumber(text, ScaleRules.Spice, out value, out var diagnostic))
        {
            return true;
        }

        reason = $"'{text}' is not a number: {diagnostic?.Message}";
        return false;
    }
}
