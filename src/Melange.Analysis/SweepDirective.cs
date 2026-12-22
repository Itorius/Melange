using System.Globalization;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>Reads a sweep typed as a SPICE directive (<c>.step</c>) into a <see cref="ParameterSweep"/>. Values use SPICE's notation.</summary>
public static class SweepDirective
{
    public static bool IsSweepCard(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.TrimStart().Split([' ', '\t'], 2)[0].Equals(".step", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The sweep the line describes, or null for a form profiles cannot hold: a temperature, a model parameter,
    /// or values that are not plain numbers.
    /// </summary>
    public static ParameterSweep? Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var tokens = line.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
        if (!IsSweepCard(line) || tokens.Count == 0)
        {
            return null;
        }

        SweepSpacing? spacing = tokens[0].ToLowerInvariant() switch
        {
            "dec" => SweepSpacing.Decade,
            "oct" => SweepSpacing.Octave,
            "lin" => SweepSpacing.Linear,
            _ => null,
        };
        if (spacing is not null)
        {
            tokens.RemoveAt(0);
        }

        var kind = SweepTargetKind.Source;
        if (tokens.Count > 0 && tokens[0].Equals("param", StringComparison.OrdinalIgnoreCase))
        {
            kind = SweepTargetKind.Parameter;
            tokens.RemoveAt(0);
        }

        if (tokens.Count < 2 || !ParameterSweep.IsIdentifier(tokens[0]) ||
            (kind == SweepTargetKind.Source && char.ToUpperInvariant(tokens[0][0]) is not ('V' or 'I')))
        {
            return null;
        }

        var target = tokens[0];
        var isList = tokens[1].Equals("list", StringComparison.OrdinalIgnoreCase);
        var values = new List<double>();
        foreach (var token in tokens.Skip(isList ? 2 : 1))
        {
            if (!EngineeringNotation.TryParseNumber(token, ScaleRules.Spice, out var value, out _))
            {
                return null;
            }

            values.Add(value);
        }

        if (isList)
        {
            return values.Count > 0 && spacing is null ? ParameterSweep.List(kind, target, values) : null;
        }

        if (values.Count != 3)
        {
            return null;
        }

        return spacing is SweepSpacing.Decade or SweepSpacing.Octave
            ? values[2] is >= 1 and <= int.MaxValue && values[2] == Math.Floor(values[2])
                ? ParameterSweep.Logarithmic(kind, target, spacing.Value, values[0], values[1], Convert.ToInt32(values[2], CultureInfo.InvariantCulture))
                : null
            : ParameterSweep.Linear(kind, target, values[0], values[1], values[2]);
    }
}
