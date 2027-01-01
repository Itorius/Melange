using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>
/// Reads a measurement typed as a SPICE directive (<c>.meas</c>) into a <see cref="Measurement"/>. Only the forms a
/// profile can hold are read; anything else (expressions, <c>PARAM</c>, <c>DERIV</c>, <c>TD=</c>, ...) works as a directive on the sheet.
/// Values use SPICE's notation.
/// </summary>
public static partial class MeasurementDirective
{
    public static bool IsMeasurementCard(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.TrimStart().Split([' ', '\t'], 2)[0].ToLowerInvariant() is ".meas" or ".measure";
    }

    /// <summary>The analysis the line names (<c>tran</c>, <c>ac</c>, ...), in lower case; null when it names none or is not a measurement.</summary>
    public static string? AnalysisOf(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var words = Words(line);
        return IsMeasurementCard(line) && words.Count > 1 && IsAnalysis(words[1]) ? words[1].ToLowerInvariant() : null;
    }

    public static Measurement? Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!IsMeasurementCard(line))
        {
            return null;
        }

        var words = new Queue<string>(Words(line).Skip(1));
        if (words.TryPeek(out var analysis) && IsAnalysis(analysis))
        {
            words.Dequeue();
        }

        if (!words.TryDequeue(out var name) || !ParameterSweep.IsIdentifier(name) || !words.TryDequeue(out var what))
        {
            return null;
        }

        Measurement? result = what.ToUpperInvariant() switch
        {
            "AVG" => Range(name, RangeStatistic.Average, words),
            "RMS" => Range(name, RangeStatistic.Rms, words),
            "MIN" => Range(name, RangeStatistic.Min, words),
            "MAX" => Range(name, RangeStatistic.Max, words),
            "PP" => Range(name, RangeStatistic.PeakToPeak, words),
            "INTEG" => Range(name, RangeStatistic.Integral, words),
            "FIND" => Find(name, words),
            "TRIG" => Interval(name, words),
            _ => null,
        };

        // Something left over changes the meaning, so the line is not one a profile can hold.
        return words.Count == 0 ? result : null;
    }

    private static RangeMeasurement? Range(string name, RangeStatistic statistic, Queue<string> words)
    {
        if (Vector(words) is not { } vector)
        {
            return null;
        }

        double? from = null, to = null;
        while (words.TryPeek(out var word))
        {
            if (from is null && Setting(word, "FROM") is { } start)
            {
                from = start;
            }
            else if (to is null && Setting(word, "TO") is { } end)
            {
                to = end;
            }
            else
            {
                return null;
            }

            words.Dequeue();
        }

        return new RangeMeasurement(name, statistic, vector, from, to);
    }

    private static Measurement? Find(string name, Queue<string> words)
    {
        if (Vector(words) is not { } vector)
        {
            return null;
        }

        if (!words.TryDequeue(out var next))
        {
            return new ValueAtMeasurement(name, vector);
        }

        if (Setting(next, "AT") is { } at)
        {
            return new ValueAtMeasurement(name, vector, at);
        }

        return next.Equals("WHEN", StringComparison.OrdinalIgnoreCase) && Crossing(words, isWhen: true) is { } when
            ? new ValueWhenMeasurement(name, vector, when)
            : null;
    }

    private static IntervalMeasurement? Interval(string name, Queue<string> words) =>
        Crossing(words, isWhen: false) is { } trigger &&
        words.TryDequeue(out var next) && next.Equals("TARG", StringComparison.OrdinalIgnoreCase) &&
        Crossing(words, isWhen: false) is { } target
            ? new IntervalMeasurement(name, trigger, target)
            : null;

    /// <summary><c>V(out)=1</c>, or <c>V(out) VAL=1</c> after TRIG and TARG, then optionally <c>RISE=2</c>.</summary>
    private static Crossing? Crossing(Queue<string> words, bool isWhen)
    {
        if (!words.TryDequeue(out var word))
        {
            return null;
        }

        var equals = word.LastIndexOf('=');
        var vector = equals < 0 ? word : word[..equals];
        double? level = null;
        if (equals >= 0)
        {
            level = Number(word[(equals + 1)..]);
        }
        else if (!isWhen && words.TryDequeue(out var value))
        {
            level = Setting(value, "VAL");
        }

        if (level is null || !VectorPattern().IsMatch(vector))
        {
            return null;
        }

        var edge = CrossingEdge.Cross;
        int? occurrence = 1;
        if (words.TryPeek(out var next) && EdgePattern().Match(next) is { Success: true } match)
        {
            words.Dequeue();
            edge = match.Groups[1].Value.ToUpperInvariant() switch { "RISE" => CrossingEdge.Rise, "FALL" => CrossingEdge.Fall, _ => CrossingEdge.Cross };
            if (match.Groups[2].Value.Equals("LAST", StringComparison.OrdinalIgnoreCase))
            {
                occurrence = null;
            }
            else if (int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                occurrence = n;
            }
            else
            {
                return null;
            }
        }

        return new Crossing(vector, level.Value, edge, occurrence);
    }

    private static string? Vector(Queue<string> words) => words.TryDequeue(out var word) && VectorPattern().IsMatch(word) ? word : null;

    private static double? Setting(string word, string name) =>
        word.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase) ? Number(word[(name.Length + 1)..]) : null;

    private static double? Number(string text) => EngineeringNotation.TryParseNumber(text, ScaleRules.Spice, out var value, out _) ? value : null;

    private static bool IsAnalysis(string word) => word.ToLowerInvariant() is "ac" or "dc" or "op" or "tran" or "tf" or "noise" or "sp";

    /// <summary>Words, with the spaces around <c>=</c> left out so each setting is one word.</summary>
    private static List<string> Words(string line) =>
        [.. AroundEquals().Replace(line, "=").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)];

    [GeneratedRegex(@"\s*=\s*")]
    private static partial Regex AroundEquals();

    // One signal: V(out), V(a,b), I(R1), Ib(Q1), the digital D(clk); or an S-parameter S21, also dB(S21), and the noise figure.
    [GeneratedRegex(@"^((V|D|I\w*)\([^()\s=]+\)|[SYZ]\d+(_\d+)?|(dB|abs|mag|ph|re|im)\([SYZ]\d+(_\d+)?\)|NF|NFmin|Rn)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VectorPattern();

    [GeneratedRegex(@"^(RISE|FALL|CROSS)=(\w+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EdgePattern();
}
