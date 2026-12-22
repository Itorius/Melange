using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>
/// Reads an analysis card typed as a SPICE directive (<c>.op</c>, <c>.dc</c>, <c>.ac</c>, <c>.tran</c>) into an
/// analysis, so a directive placed on the sheet can become a profile. Values use SPICE's notation, where
/// <c>M</c> is milli, because the directive was written for the simulator.
/// </summary>
public static class AnalysisDirective
{
    private static readonly string[] Cards = [".op", ".dc", ".ac", ".tran"];

    /// <summary>Whether the line starts with one of the analysis cards this class reads.</summary>
    public static bool IsAnalysisCard(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Cards.Contains(Card(line));
    }

    /// <summary>
    /// The analysis the line describes, or null with the reason when it is not an analysis card or uses a form
    /// profiles cannot hold (a nested DC sweep, <c>.tran</c> modifiers other than <c>uic</c>).
    /// </summary>
    public static SimulationAnalysis? Parse(string line, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(line);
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
                if (tokens.Length != 5)
                {
                    reason = tokens.Length > 5 ? "A nested DC sweep (two sources) cannot be a profile yet." : ".dc needs a source, start, stop and increment.";
                    return null;
                }

                return Number(tokens[2], out var start, ref reason) && Number(tokens[3], out var stop, ref reason) && Number(tokens[4], out var increment, ref reason)
                    ? new DcSweep(tokens[1], start, stop, increment)
                    : null;

            case ".ac":
                if (tokens.Length != 5)
                {
                    reason = ".ac needs a sweep type (dec, oct or lin), a number of points, and start and stop frequencies.";
                    return null;
                }

                AcSweepType? sweep = tokens[1].ToLowerInvariant() switch
                {
                    "dec" => AcSweepType.Decade,
                    "oct" => AcSweepType.Octave,
                    "lin" => AcSweepType.Linear,
                    _ => null,
                };
                if (sweep is null)
                {
                    reason = $"'{tokens[1]}' is not an AC sweep type; use dec, oct or lin.";
                    return null;
                }

                if (!Number(tokens[2], out var points, ref reason) || !Number(tokens[3], out var fStart, ref reason) || !Number(tokens[4], out var fStop, ref reason))
                {
                    return null;
                }

                if (points != Math.Floor(points) || points is < 1 or > int.MaxValue)
                {
                    reason = $"'{tokens[2]}' is not a whole number of points.";
                    return null;
                }

                return new Ac(sweep.Value, (int)points, new Frequency(fStart), new Frequency(fStop));

            case ".tran":
                var uic = false;
                var values = new List<double>();
                foreach (var token in tokens.Skip(1))
                {
                    if (token.Equals("uic", StringComparison.OrdinalIgnoreCase))
                    {
                        uic = true;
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
                    1 => new Tran(new Time(values[0]), UseInitialConditions: uic),
                    >= 2 and <= 4 => new Tran(
                        new Time(values[1]),
                        values[0] == 0 ? null : new Time(values[0]),
                        values.Count >= 3 && values[2] != 0 ? new Time(values[2]) : null,
                        values.Count == 4 ? new Time(values[3]) : null,
                        uic),
                    _ => Fail(".tran needs a stop time, or a step and a stop time with an optional start time and largest step.", out reason),
                };

            default:
                reason = "This is not an .op, .dc, .ac or .tran directive.";
                return null;
        }
    }

    /// <summary>A profile name for the analysis: "Transient", "AC", "DC sweep" or "Operating point".</summary>
    public static string DefaultProfileName(SimulationAnalysis analysis) => analysis switch
    {
        Tran => "Transient",
        Ac => "AC",
        DcSweep => "DC sweep",
        _ => "Operating point",
    };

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
